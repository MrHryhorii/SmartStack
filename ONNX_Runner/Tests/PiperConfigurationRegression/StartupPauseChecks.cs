using System.Diagnostics;

internal static class StartupPauseChecks
{
    private const string Prompt = "Press any key to exit...";

    internal static void Run(string serverPath, string dotnetHost, string fixtureRoot, Action<string, Action> check)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/script"))
        {
            Console.WriteLine("SKIP Interactive startup checks require the Linux script utility.");
            return;
        }

        string command = Quote(dotnetHost) + " " + Quote(serverPath) + " --contentRoot " + Quote(fixtureRoot);
        check("Interactive startup failure waits for a key and preserves exit code 1", () =>
        {
            string log = Path.Combine(fixtureRoot, "interactive-pause.log");
            using var process = Start(command, log, fixtureRoot);
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            try
            {
                var deadline = Stopwatch.StartNew();
                while (!ReadLog(log).Contains(Prompt, StringComparison.Ordinal))
                {
                    Require(!process.HasExited && deadline.Elapsed < TimeSpan.FromSeconds(10),
                        "Interactive startup did not show its exit prompt. " + ReadLog(log));
                    Thread.Sleep(20);
                }
                Require(!process.WaitForExit(250), "The process exited before a key was pressed.");
                process.StandardInput.Write('x');
                process.StandardInput.Flush();
                Finish(process, stdout, stderr);
                string output = ReadLog(log);
                int warning = output.IndexOf("Unsupported phoneme_type:", StringComparison.Ordinal);
                Require(warning >= 0 && warning < output.IndexOf(Prompt, StringComparison.Ordinal),
                    "The exit prompt hid the startup warning.");
            }
            finally
            {
                Stop(process);
            }
        });

        check("Redirected input skips the pause even when output is a terminal", () =>
        {
            string log = Path.Combine(fixtureRoot, "redirected-input.log");
            using var process = Start(command + " < /dev/null", log, fixtureRoot);
            VerifyImmediateExit(process, log);
        });

        check("Redirected output skips the pause even when input is a terminal", () =>
        {
            string log = Path.Combine(fixtureRoot, "redirected-output-session.log");
            string output = Path.Combine(fixtureRoot, "redirected-output.txt");
            using var process = Start(command + " > " + Quote(output), log, fixtureRoot);
            VerifyImmediateExit(process, output);
        });
    }

    private static Process Start(string command, string log, string directory)
    {
        var start = new ProcessStartInfo("/usr/bin/script")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in new[] { "--quiet", "--return", "--flush", "--command", command, "--log-out", log })
            start.ArgumentList.Add(argument);
        start.Environment["TERM"] = "xterm-256color";
        return Process.Start(start) ?? throw new InvalidOperationException("The terminal process did not start.");
    }

    private static void VerifyImmediateExit(Process process, string outputPath)
    {
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        try
        {
            Finish(process, stdout, stderr);
            string output = ReadLog(outputPath);
            Require(output.Contains("Unsupported phoneme_type:", StringComparison.Ordinal) &&
                !output.Contains(Prompt, StringComparison.Ordinal), "Redirected startup paused or lost its warning. " + output);
        }
        finally
        {
            Stop(process);
        }
    }

    private static void Finish(Process process, Task<string> stdout, Task<string> stderr)
    {
        Require(process.WaitForExit(10000), "Startup did not exit within the test deadline.");
        string output = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
        Require(process.ExitCode == 1, "Startup did not preserve its original failure exit code. " + output);
    }

    private static void Stop(Process process)
    {
        if (process.HasExited) return;
        process.Kill(entireProcessTree: true);
        process.WaitForExit();
    }

    private static string ReadLog(string path) => File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    private static string Quote(string value) => "'" + value.Replace("'", "'\"'\"'") + "'";
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
