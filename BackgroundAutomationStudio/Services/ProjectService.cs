using System.Text.Json;
using System.Text.Json.Serialization;
using System.IO;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

public sealed class ProjectService
{
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        MaxDepth = 32,
        IgnoreReadOnlyProperties = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public async Task SaveAsync(AutomationProject project, string path, CancellationToken cancellationToken = default)
    {
        ProjectIntegrity.Validate(project, cancellationToken, forSaving: true);
        // Freeze the observable collections before the first await. A later edit must never
        // leak into this save, invalidate an active enumerator, or mix two workflow versions.
        using var snapshot = new ProjectBuffer(cancellationToken);
        JsonSerializer.Serialize(snapshot, project.ForStorage(), JsonOptions);
        cancellationToken.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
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
            File.Move(temp, path, true);
        }
        finally
        {
            if (created && File.Exists(temp)) File.Delete(temp);
        }
    }

    public async Task<AutomationProject> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > ProjectIntegrity.MaximumFileBytes) throw ProjectIntegrity.TooLarge();
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return await Task.Run(() => ProjectIntegrity.Read(bytes, cancellationToken), cancellationToken).ConfigureAwait(false);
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
