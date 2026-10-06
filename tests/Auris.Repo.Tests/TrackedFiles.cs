using System.Diagnostics;

namespace Auris.Repo.Tests;

/// <summary>The repository's tracked files, as git lists them: build output and ignored local files never count.</summary>
internal static class TrackedFiles
{
    public static string Root { get; } = FindRoot();

    public static IReadOnlyList<string> All { get; } = ListTracked();

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Auris.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException($"No Auris.slnx above {AppContext.BaseDirectory}");
    }

    private static List<string> ListTracked()
    {
        var start = new ProcessStartInfo("git", "ls-files -z")
        {
            WorkingDirectory = Root,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        using var git = Process.Start(start) ?? throw new InvalidOperationException("git could not be started");
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        if (git.ExitCode != 0)
        {
            throw new InvalidOperationException($"git ls-files exited with {git.ExitCode}");
        }

        // A tracked file deleted in the working tree is not there to check.
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(path => File.Exists(Path.Combine(Root, path)))
            .ToList();
    }
}
