using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Auris.PodTestBench.Tracing;

namespace Auris.PodTestBench.Loader;

/// <summary>What picotool printed, and how it ended.</summary>
public sealed record PicotoolResult(int ExitCode, IReadOnlyList<string> Output)
{
    public JsonArray Lines => new(Output.Select(l => (JsonNode?)l).ToArray());
}

/// <summary>
/// The boot ROM's loader, through picotool — an implementation independent of Auris Service's own PICOBOOT client
/// (docs/service/23-pod-firmware-update.md §23.2), so the bench checks Service's writer rather than repeating it. Every
/// device is selected by its serial, which the loader shares with the Pod (docs/pod/10-firmware-update.md §10.2). Each
/// command and its exit are traced.
/// </summary>
/// <remarks>
/// picotool writes whatever it is told to; the one rule kept here is Service's first: never load into the slot that
/// booted last, which would remove the fallback (docs/service/23-pod-firmware-update.md §23.3), unless forced.
/// </remarks>
public sealed partial class LoaderClient(BenchTrace trace)
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromMinutes(2);

    /// <summary>picotool on <c>PATH</c>, or in the folder <c>picotool_DIR</c> names (the variable picotool's own install sets).</summary>
    public static string FindPicotool()
    {
        var candidates = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(Environment.GetEnvironmentVariable("picotool_DIR") ?? "")
            .Append(Environment.GetEnvironmentVariable("picotool_DIR", EnvironmentVariableTarget.User) ?? "")
            .Where(d => d.Length > 0)
            .Select(d => Path.Combine(d.Trim('"'), "picotool.exe"));
        return candidates.FirstOrDefault(File.Exists)
            ?? throw new BenchException("picotool.exe is not on PATH and picotool_DIR does not name its folder; install picotool 2.x");
    }

    public async Task<PicotoolResult> RunAsync(IReadOnlyList<string> args, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var start = new ProcessStartInfo(FindPicotool())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        trace.Write(TraceLayer.Loader, "picotool", string.Join(' ', args));
        using var process = Process.Start(start) ?? throw new BenchException("picotool did not start");
        var output = new List<string>();
        var stdout = PumpAsync(process.StandardOutput, output);
        var stderr = PumpAsync(process.StandardError, output);
        using var expired = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        expired.CancelAfter(timeout ?? CommandTimeout);
        try
        {
            await process.WaitForExitAsync(expired.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new BenchException($"picotool {args.FirstOrDefault()} did not finish in {(timeout ?? CommandTimeout).TotalSeconds:F0} s and was stopped");
        }

        await Task.WhenAll(stdout, stderr);
        var result = new PicotoolResult(process.ExitCode, output);
        trace.Write(TraceLayer.Loader, "picotool", $"exit {process.ExitCode}" + (process.ExitCode == 0 ? "" : $": {string.Join(" | ", output.TakeLast(3))}"));
        return result;
    }

    /// <summary><c>picotool info -a</c>: each partition's image, and the device's boot information, as a document.</summary>
    public async Task<JsonObject> InfoAsync(string serial, CancellationToken cancellationToken = default)
    {
        var result = Require(await RunAsync(["info", "-a", "--ser", serial], cancellationToken: cancellationToken), "info");
        var sections = ParseSections(result.Output);
        var partitions = new JsonArray();
        foreach (var (name, node) in sections)
        {
            if (PartitionHeader().Match(name) is { Success: true } m && node is JsonObject section)
            {
                var program = section["Program Information"] as JsonObject;
                partitions.Add(new JsonObject
                {
                    ["index"] = int.Parse(m.Groups[1].Value),
                    ["name"] = program?["name"]?.DeepClone(),
                    ["version"] = program?["version"]?.DeepClone(),
                    ["buildDate"] = (section["Build Information"] as JsonObject)?["build date"]?.DeepClone(),
                });
            }
        }

        var device = sections["Device Information"] as JsonObject;
        return new JsonObject
        {
            ["serial"] = serial,
            ["lastBootedPartition"] = LastBooted(device),
            ["bootType"] = device?["boot type"]?.DeepClone(),
            ["partitions"] = partitions,
            ["sections"] = sections,
        };
    }

    /// <summary><c>picotool partition info</c>: the partition table.</summary>
    public async Task<JsonObject> PartitionsAsync(string serial, CancellationToken cancellationToken = default)
    {
        var result = Require(await RunAsync(["partition", "info", "--ser", serial], cancellationToken: cancellationToken), "partition info");
        var partitions = new JsonArray();
        foreach (var line in result.Output)
        {
            if (PartitionLine().Match(line) is { Success: true } m)
            {
                partitions.Add(new JsonObject
                {
                    ["index"] = int.Parse(m.Groups[1].Value),
                    ["label"] = m.Groups[2].Value,
                    ["start"] = "0x" + m.Groups[3].Value,
                    ["end"] = "0x" + m.Groups[4].Value,
                });
            }
        }

        return new JsonObject { ["serial"] = serial, ["partitions"] = partitions, ["lines"] = result.Lines };
    }

    /// <summary>
    /// Writes a UF2 into one partition, verifies it, and — unless <paramref name="execute"/> is false — reboots into it
    /// with a flash-update boot: the trial boot of a try-before-you-buy image (docs/pod/10-firmware-update.md §10.5).
    /// Refuses the partition that booted last unless <paramref name="force"/>.
    /// </summary>
    public async Task<JsonObject> LoadAsync(string serial, string file, int partition, bool execute, bool force, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(file) || !file.EndsWith(".uf2", StringComparison.OrdinalIgnoreCase))
        {
            throw new BenchException($"'{file}' is not a .uf2 file that exists");
        }

        var info = await InfoAsync(serial, cancellationToken);
        var lastBooted = info["lastBootedPartition"]?.GetValue<int>();
        if (lastBooted == partition && !force)
        {
            throw new BenchException($"partition {partition} booted last: writing it would remove the fallback (docs/service/23-pod-firmware-update.md §23.3); pass force to do it anyway");
        }

        List<string> args = ["load", Path.GetFullPath(file), "-p", partition.ToString(), "-v"];
        if (execute)
        {
            args.Add("-x");
        }

        args.AddRange(["--ser", serial]);
        var result = Require(await RunAsync(args, LoadTimeout, cancellationToken), "load");
        return new JsonObject
        {
            ["serial"] = serial,
            ["file"] = Path.GetFullPath(file),
            ["partition"] = partition,
            ["previousLastBooted"] = lastBooted,
            ["trialBoot"] = execute,
            ["lines"] = result.Lines,
        };
    }

    /// <summary>Back to the application (a normal boot: the boot ROM picks the slot), or into the loader again.</summary>
    public async Task<JsonObject> RebootAsync(string serial, bool toLoader, CancellationToken cancellationToken = default)
    {
        List<string> args = toLoader ? ["reboot", "-u", "--ser", serial] : ["reboot", "-a", "--ser", serial];
        var result = Require(await RunAsync(args, cancellationToken: cancellationToken), "reboot");
        return new JsonObject { ["serial"] = serial, ["to"] = toLoader ? "loader" : "application", ["lines"] = result.Lines };
    }

    private static PicotoolResult Require(PicotoolResult result, string what) =>
        result.ExitCode == 0
            ? result
            : throw new BenchException($"picotool {what} failed (exit {result.ExitCode}): {string.Join(" | ", result.Output.Where(l => l.Trim().Length > 0).TakeLast(4))}");

    private static int? LastBooted(JsonObject? device) =>
        device?["last booted partition"]?.GetValue<string>() is { } text && Regex.Match(text, @"(\d+)") is { Success: true } m
            ? int.Parse(m.Groups[1].Value)
            : null;

    /// <summary>
    /// picotool's indented report as nested objects: a line without a value opens a section at its indent, a
    /// <c>key: value</c> line belongs to the innermost open section.
    /// </summary>
    internal static JsonObject ParseSections(IEnumerable<string> lines)
    {
        var root = new JsonObject();
        var stack = new Stack<(int Indent, JsonObject Node)>();
        stack.Push((-1, root));
        foreach (var raw in lines)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var indent = raw.Length - raw.TrimStart().Length;
            var text = raw.Trim();
            while (stack.Peek().Indent >= indent)
            {
                stack.Pop();
            }

            var colon = text.IndexOf(':');
            var value = colon < 0 ? "" : text[(colon + 1)..].Trim();
            var key = colon < 0 ? text : text[..colon].Trim();
            if (value.Length > 0)
            {
                stack.Peek().Node[key] = value;
                continue;
            }

            var section = new JsonObject();
            stack.Peek().Node[key] = section;
            stack.Push((indent, section));
        }

        return root;
    }

    [GeneratedRegex(@"^Partition (\d+)$")]
    private static partial Regex PartitionHeader();

    [GeneratedRegex(@"^\s+(\d+)\((.*?)\)\s+([0-9a-fA-F]{8})->([0-9a-fA-F]{8})")]
    private static partial Regex PartitionLine();

    private static async Task PumpAsync(StreamReader reader, List<string> output)
    {
        while (await reader.ReadLineAsync() is { } line)
        {
            lock (output)
            {
                output.Add(line);
            }
        }
    }
}
