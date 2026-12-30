using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.IO;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

public sealed class ProjectService
{
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        // Keep the original wire format for ordinary single-observation projects.
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                static info =>
                {
                    if (!typeof(VisualScanAction).IsAssignableFrom(info.Type)) return;
                    foreach (var property in info.Properties)
                        if (property.Name == "confirmations")
                            property.ShouldSerialize = static (_, count) => count is not 1;
                }
            }
        },
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        MaxDepth = 32,
        IgnoreReadOnlyProperties = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public Task SaveAsync(AutomationProject project, string path, CancellationToken cancellationToken = default) =>
        SaveTrackedAsync(project, path, expectedRevision: null, cancellationToken);

    // Only the editor supplies a revision. Save As uses the user's explicit file picker
    // and its overwrite prompt. Ordinary Save compares the last bytes we read or wrote.
    internal async Task<string> SaveTrackedAsync(AutomationProject project, string path, string? expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ProjectIntegrity.Validate(project, cancellationToken, forSaving: true);
        // Freeze the observable collections before the first await. A later edit must never
        // leak into this save, invalidate an active enumerator, or mix two workflow versions.
        using var snapshot = new ProjectBuffer(cancellationToken);
        JsonSerializer.Serialize(snapshot, project.ForStorage(), JsonOptions);
        cancellationToken.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(path)!;
        if (expectedRevision == null) Directory.CreateDirectory(directory);
        else if (!Directory.Exists(directory)) throw SourceChanged();
        var temp = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             64 * 1024, FileOptions.Asynchronous))
            {
                created = true;
                await stream.WriteAsync(snapshot.GetBuffer().AsMemory(0, (int)snapshot.Length), cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var revision = Convert.ToHexString(SHA256.HashData(snapshot.GetBuffer().AsSpan(0, (int)snapshot.Length)));
            await Task.Run(() => CommitSnapshot(temp, path, expectedRevision, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            created = false;
            return revision;
        }
        finally
        {
            if (created && File.Exists(temp)) File.Delete(temp);
        }
    }

    // MoveFileEx on Windows can deny replacement even with a delete-sharing handle.
    // Keep comparison and replacement on the same worker under a per-path, per-session
    // mutex. Close the old file immediately before the rename. Other applications do
    // not share this mutex, so this detects previous edits, not arbitrary concurrent IO.
    private static void CommitSnapshot(string temporary, string path, string? expectedRevision, CancellationToken token)
    {
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        using var publishing = new Mutex(false, @"Local\BackgroundAutomationStudio.Save." + name);
        var acquired = false;
        try
        {
            token.ThrowIfCancellationRequested();
            try { acquired = publishing.WaitOne(0); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired)
                throw new IOException(LocalizationService.Language == "vi"
                    ? "Một cửa sổ Studio khác đang lưu tệp này. Vui lòng thử lại."
                    : "Another Studio window is saving this file. Please try again.");
            if (expectedRevision != null)
            {
                try
                {
                    using var current = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                        64 * 1024, FileOptions.SequentialScan);
                    if (current.Length > ProjectIntegrity.MaximumFileBytes ||
                        Convert.ToHexString(SHA256.HashData(current)) != expectedRevision)
                        throw SourceChanged();
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    throw SourceChanged();
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { if (acquired) publishing.ReleaseMutex(); }
    }

    private static IOException SourceChanged() => new(LocalizationService.Language == "vi"
        ? "Tệp gốc đã thay đổi hoặc được chuyển đi. Dùng Lưu thành để giữ bản đang sửa, hoặc mở lại tệp để xem thay đổi."
        : "The original file changed or was moved. Use Save as to keep your edits separately, or reopen the file to see its changes.");

    public async Task<AutomationProject> LoadAsync(string path, CancellationToken cancellationToken = default) =>
        (await LoadTrackedAsync(path, cancellationToken).ConfigureAwait(false)).Project;

    internal async Task<(AutomationProject Project, string Revision)> LoadTrackedAsync(string path,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > ProjectIntegrity.MaximumFileBytes) throw ProjectIntegrity.TooLarge();
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var project = ProjectIntegrity.Read(bytes, cancellationToken);
            return (project, Convert.ToHexString(SHA256.HashData(bytes)));
        }, cancellationToken).ConfigureAwait(false);
    }

    private sealed class ProjectBuffer(CancellationToken token) : MemoryStream
    {
        private void CheckSize(int count)
        {
            token.ThrowIfCancellationRequested();
            if (Length + count > ProjectIntegrity.MaximumFileBytes) throw ProjectIntegrity.TooLarge();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            CheckSize(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            CheckSize(buffer.Length);
            base.Write(buffer);
        }
    }
}
