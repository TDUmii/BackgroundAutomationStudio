using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using Microsoft.NET.HostModel.AppHost;

namespace Studio.ShellChecks;

internal sealed record Options(string Exe, string Hash, string Language, bool InspectOnly, bool Curve, bool Find, bool Chooser)
{
    internal const string Usage =
        "Studio.ShellChecks [--self-test | --headless]  OR  (--inspect | --live [--curve] [--find] [--chooser]) --exe <absolute exe path> --sha256 <trusted digest> [--language both|vi|en]";
    internal const string AppName = "BackgroundAutomationStudio";
    internal IEnumerable<string> Languages => Language == "both" ? ["en", "vi"] : [Language];

    internal static Options? Parse(string[] args)
    {
        if (args is [] or ["--headless"] or ["--self-test"]) return null;
        if (args[0] is not ("--live" or "--inspect")) throw new ArgumentException(Usage);
        var curve = false;
        var find = false;
        var chooser = false;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--chooser" && args[0] == "--live" && !chooser) { chooser = true; continue; }
            if (args[i] == "--curve" && args[0] == "--live" && !curve) { curve = true; continue; }
            if (args[i] == "--find" && args[0] == "--live" && !find) { find = true; continue; }
            if (i + 1 >= args.Length || args[i] is not ("--exe" or "--sha256" or "--language") ||
                !values.TryAdd(args[i], args[i + 1]))
                throw new ArgumentException(Usage);
            i++;
        }

        var language = values.GetValueOrDefault("--language", "both");
        if (!values.TryGetValue("--exe", out var exe) || !values.TryGetValue("--sha256", out var hash) ||
            hash.Length != 64 || !hash.All(char.IsAsciiHexDigit) || language is not ("en" or "vi" or "both"))
            throw new ArgumentException(Usage);

        exe = Paths.LocalPath(exe);
        if (!Path.GetFileName(exe).Equals(AppName + ".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected the packaged BackgroundAutomationStudio.exe.");
        return new(exe, hash.ToUpperInvariant(), language, args[0] == "--inspect", curve, find, chooser);
    }

    internal static bool IsStudio(string? product, string? original, int major) =>
        major >= 3 && product == AppName && original is AppName + ".dll" or AppName + ".exe";
}

internal static class Paths
{
    // Reject UNC/device paths and alternate data streams before querying the file system.
    internal static string LocalPath(string path)
    {
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/') ||
            path.AsSpan(2).Contains(':') || path.Contains('\0'))
            throw new ArgumentException("Only an absolute local drive path is allowed.");
        return Path.GetFullPath(path);
    }

    internal static void CheckLocal(string path, bool directory)
    {
        path = LocalPath(path);
        var drive = new DriveInfo(Path.GetPathRoot(path)!);
        if (drive.DriveType != DriveType.Fixed) throw new IOException("Use a local fixed drive for the package and temporary files.");
        // Inspect from the root down. Never traverse an existing junction to test its child.
        var current = drive.RootDirectory.FullName;
        foreach (var part in path[current.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Links or junctions in the package or temporary path are not supported.");
        }
        if (((File.GetAttributes(path) & FileAttributes.Directory) != 0) != directory)
            throw new IOException("Unexpected file type in package or temporary path.");
    }
}

/// <summary>Keep a read-only handle on the verified package for the lifetime of both previews.</summary>
internal sealed class Package : IDisposable
{
    private readonly FileStream _exe;
    private readonly FileStream? _assembly;

    internal Package(Options options)
    {
        Paths.CheckLocal(options.Exe, false);
        _exe = File.Open(options.Exe, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (!MatchesHash(_exe, options.Hash)) throw new InvalidDataException("The executable SHA-256 differs from the supplied digest.");
            var info = FileVersionInfo.GetVersionInfo(options.Exe);
            if (!Options.IsStudio(info.ProductName, info.OriginalFilename, info.ProductMajorPart))
                throw new InvalidDataException("Expected the Windows Studio product, version 3 or later.");

            if (HostWriter.IsBundle(options.Exe, out long offset))
            {
                using var managed = ReadBundleAssembly(_exe, offset, Options.AppName + ".dll");
                ConfirmPreview(managed);
                ConfirmShell(managed);
            }
            else
            {
                var dll = Path.ChangeExtension(options.Exe, ".dll");
                Paths.CheckLocal(dll, false);
                _assembly = File.Open(dll, FileMode.Open, FileAccess.Read, FileShare.Read);
                ConfirmPreview(_assembly);
                ConfirmShell(_assembly);
            }
        }
        catch { Dispose(); throw; }
    }

    internal static bool MatchesHash(Stream stream, string expected) =>
        string.Equals(Convert.ToHexString(SHA256.HashData(stream)), expected, StringComparison.OrdinalIgnoreCase);

    // Each named WPF element used below must exist on the actual MainWindow. Read metadata only.
    internal static void ConfirmShell(Stream stream)
    {
        stream.Position = 0;
        using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
        var metadata = pe.GetMetadataReader();
        if (metadata.GetString(metadata.GetAssemblyDefinition().Name) != Options.AppName)
            throw new InvalidDataException("Unexpected Studio assembly identity.");
        string[] required =
        [
            "HotkeyButton", "ProjectTitleText", "TargetNameText", "SteamButton", "SelectWindowButton",
            "RunButton", "RecordButton", "CheckButton", "AddActionButton", "UndoButton", "RedoButton",
            "BlocksButton", "VisualTab", "ScriptTab", "LogTab", "ScriptBox", "WorkflowList",
            "ScheduleField", "RunSummaryText", "RestoreScriptButton", "CloseButton"
        ];
        foreach (var handle in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(handle);
            if (!metadata.StringComparer.Equals(type.Name, "MainWindow") ||
                !metadata.StringComparer.Equals(type.Namespace, Options.AppName)) continue;
            var fields = type.GetFields().Select(field => metadata.GetString(metadata.GetFieldDefinition(field).Name));
            var missing = required.Except(fields, StringComparer.Ordinal).ToArray();
            if (missing.Length != 0)
                throw new InvalidDataException("Studio lacks required UI elements: " + string.Join(", ", missing));
            return;
        }
        throw new InvalidDataException("The expected Studio window type was not found.");
    }

    // .NET 8 uses bundle header v6. No extraction or execution of the inspected assembly.
    internal static MemoryStream ReadBundleAssembly(Stream stream, long header, string assembly)
    {
        const long maxAssembly = 64L * 1024 * 1024;
        if (header <= 0 || header >= stream.Length) throw InvalidBundle();
        stream.Position = header;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != 6 || reader.ReadUInt32() != 0) throw InvalidBundle();
        var count = reader.ReadInt32();
        if (count is < 1 or > 8192) throw InvalidBundle();
        _ = Name(); // Bundle ID, then deps.json and runtimeconfig offsets/lengths and flags.
        for (var i = 0; i < 5; i++) _ = reader.ReadInt64();
        (long Offset, int Size, int Compressed)? selected = null;
        for (var i = 0; i < count; i++)
        {
            var offset = reader.ReadInt64();
            var size = reader.ReadInt64();
            var compressed = reader.ReadInt64();
            var type = reader.ReadByte();
            if (Name() != assembly) continue;
            if (selected != null || type != 1 || size is <= 0 or > maxAssembly || compressed is < 0 or > maxAssembly ||
                offset < 0 || offset > header - (compressed == 0 ? size : compressed)) throw InvalidBundle();
            selected = (offset, (int)size, (int)compressed);
        }
        var entry = selected ?? throw InvalidBundle();
        stream.Position = entry.Offset;
        var data = new byte[entry.Size];
        if (entry.Compressed == 0) stream.ReadExactly(data);
        else
        {
            var packed = new byte[entry.Compressed];
            stream.ReadExactly(packed);
            using var input = new MemoryStream(packed, false);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            deflate.ReadExactly(data);
            if (deflate.ReadByte() != -1) throw InvalidBundle();
        }
        return new MemoryStream(data, writable: false);

        string Name()
        {
            var length = reader.Read7BitEncodedInt();
            if (length is < 1 or > 4096) throw InvalidBundle();
            var bytes = reader.ReadBytes(length);
            if (bytes.Length != length) throw InvalidBundle();
            return Encoding.UTF8.GetString(bytes);
        }
        static InvalidDataException InvalidBundle() => new("Invalid or unsupported .NET single-file bundle.");
    }

    // The managed parser and the preview window have distinct string literals in the #US heap.
    // This is a compatibility check. The trusted release digest is the executable identity check.
    internal static void ConfirmPreview(Stream stream)
    {
        stream.Position = 0;
        byte[][] markers = [Encoding.Unicode.GetBytes("--preview"), Encoding.Unicode.GetBytes("StudioPreview")];
        var both = 0;
        var overlap = markers.Max(x => x.Length) - 1;
        var buffer = new byte[65536 + overlap];
        var previous = 0;
        int read;
        while ((read = stream.Read(buffer, previous, buffer.Length - previous)) > 0)
        {
            var chunk = buffer.AsSpan(0, previous + read);
            if (chunk.IndexOf(markers[0]) >= 0) both |= 1;
            if (chunk.IndexOf(markers[1]) >= 0) both |= 2;
            if (both == 3) return;
            previous = Math.Min(overlap, chunk.Length);
            chunk[^previous..].CopyTo(buffer);
        }
        throw new InvalidDataException("Preview support could not be identified before launch. Use a compatible Studio build.");
    }

    public void Dispose()
    {
        _assembly?.Dispose();
        _exe.Dispose();
    }
}

internal static class Fixture
{
    internal const string Title = "Orbital Racers";
    internal const string Original = "WAIT 137\nWAIT 283";
    internal const string Added = Original + "\nWAIT 421";
    internal const string BadScript = "WAIT 137\nWAIT wrong";
    internal const string BadPoint = "WAIT 137\nWAIT 444\nCLICK 800 449";
    internal const string FixedPoint = "WAIT 137\nWAIT 444\nCLICK 799 449";

    internal static byte[] Create(string project) => Encoding.UTF8.GetBytes($$"""
        {
          "version": 1, "name": "{{project}}", "repeatMode": "Count", "repeatCount": 3,
          "target": {
            "steamAppId": 48321, "steamTitle": "{{Title}}", "launchOnRun": true,
            "referenceClientWidth": 800, "referenceClientHeight": 450, "scaleToClient": true
          },
          "actions": [
            {"$type":"wait","milliseconds":137},
            {"$type":"wait","milliseconds":283}
          ]
        }
        """);

    internal static ProcessStartInfo StartInfo(string exe, string language, string directory) => new(exe)
    {
        UseShellExecute = false,
        WorkingDirectory = directory,
        ArgumentList = { "--preview", "--language", language, Path.Combine(directory, "fixture.json") }
    };
}
