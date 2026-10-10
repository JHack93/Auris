namespace Auris.PodTestBench;

/// <summary>
/// A request the bench cannot carry out, with a message meant to be read as the answer: what was asked, and what the
/// bench actually found. Every error the SDK reports to a caller is one of these, never a raw Win32 code.
/// </summary>
public class BenchException(string message, Exception? inner = null) : Exception(message, inner);
