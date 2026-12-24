using System.Diagnostics;

namespace InstallChangeTracker.App.Windows;

/// <summary>Runs a Windows tool hidden and captures its output.</summary>
internal static class ProcessRunner
{
    public sealed record Result(int ExitCode, string StdOut, string StdErr)
    {
        /// <summary>stdout and stderr together, trimmed, for error messages.</summary>
        public string Output => $"{StdOut.Trim()}\n{StdErr.Trim()}".Trim();
    }

    /// <summary>Full path of a tool in System32, so a same-named program on PATH or in the working folder can't be picked up.</summary>
    public static string SystemTool(string relativePath) => Path.Combine(Environment.SystemDirectory, relativePath);

    public static string PowerShellPath => SystemTool(@"WindowsPowerShell\v1.0\powershell.exe");

    public static Result Run(string fileName, IEnumerable<string> arguments, TimeSpan? timeout = null)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Couldn't start {Path.GetFileName(fileName)}.");
        // Nothing reads stdin; closing it stops tools like PowerShell from ever waiting on it.
        process.StandardInput.Close();

        // Read both streams at once so a full pipe buffer on one can't deadlock the other.
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(timeout ?? TimeSpan.FromMinutes(5)))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // It exited just now.
            }

            throw new TimeoutException($"{Path.GetFileName(fileName)} didn't finish in time.");
        }

        process.WaitForExit();
        return new Result(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    public static Result RunPowerShell(string command, TimeSpan? timeout = null) =>
        Run(PowerShellPath,
            // Progress bars would otherwise be written to stderr as CLIXML noise.
            ["-NoProfile", "-NonInteractive", "-Command", "$ProgressPreference = 'SilentlyContinue'; " + command],
            timeout);

    /// <summary>
    /// Quotes text as a PowerShell single-quoted string literal. PowerShell also treats the typographic quotes
    /// U+2018..U+201B as single quotes, so those are doubled too.
    /// </summary>
    public static string PsQuote(string text)
    {
        var builder = new System.Text.StringBuilder("'", text.Length + 2);
        foreach (var c in text)
        {
            builder.Append(c);
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')
            {
                builder.Append(c);
            }
        }

        return builder.Append('\'').ToString();
    }
}
