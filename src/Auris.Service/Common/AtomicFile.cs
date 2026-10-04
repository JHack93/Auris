using System.Text;

namespace Auris.Service.Common;

/// <summary>Temp-file-plus-rename writes (docs/service/03-macro-architecture.md §3.7), shared by Persistence Manager and Settings Manager.</summary>
public static class AtomicFile
{
    public static async Task WriteAllTextAsync(string path, string content, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);

        var tempPath = path + ".tmp";
        await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            await stream.WriteAsync(bytes, cancellationToken);
            stream.Flush(flushToDisk: true);
        }

        File.Move(tempPath, path, overwrite: true);
    }

    /// <summary>Moves an unreadable file aside so it is never silently overwritten.</summary>
    public static string Quarantine(string path, TimeProvider timeProvider)
    {
        var target = $"{path}.corrupt-{timeProvider.GetUtcNow():yyyyMMddHHmmss}";
        File.Move(path, target, overwrite: true);
        return target;
    }
}
