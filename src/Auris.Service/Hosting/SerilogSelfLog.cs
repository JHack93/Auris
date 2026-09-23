using Serilog.Debugging;

namespace Auris.Service.Hosting;

/// <summary>
/// Routes Serilog's own diagnostics — a sink that failed to open or write its file — to <c>serilog-selflog.txt</c> in
/// the logs directory (src/Auris.Service/CLAUDE.md §11). Nothing else ever reports such a failure.
/// </summary>
internal static class SerilogSelfLog
{
    public const string FileName = "serilog-selflog.txt";

    private static StreamWriter? _writer;

    public static void EnableTo(string logsDirectory)
    {
        try
        {
            Directory.CreateDirectory(logsDirectory);
            var stream = new FileStream(Path.Combine(logsDirectory, FileName), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _writer = new StreamWriter(stream) { AutoFlush = true };
            SelfLog.Enable(TextWriter.Synchronized(_writer));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The logs directory is not writable at all; the file sink will fail the same way, and stderr is the only
            // channel left.
            SelfLog.Enable(Console.Error);
        }
    }
}
