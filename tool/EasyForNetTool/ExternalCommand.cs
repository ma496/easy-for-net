using System.Diagnostics;

namespace EasyForNetTool;

/// <summary>
/// Runs the external commands the tool depends on.
/// </summary>
static class ExternalCommand
{
    /// <summary>
    /// Executes an external command and waits for completion, throwing on failure or timeout.
    /// </summary>
    /// <param name="command">The command name (e.g., "git", "dotnet").</param>
    /// <param name="arguments">The command arguments.</param>
    internal static async Task RunAsync(string command, string arguments)
    {
        try
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = command,
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            if (command == "git" && !IsGitInstalled())
            {
                throw new Exception("Git is not installed or not accessible in the system PATH.");
            }

            process.Start();

            // Both pipes are drained at once, and the timeout covers the reading too: read one to its end
            // before the other and a command that fills the second (git add's per-file line-ending
            // warnings on stderr) blocks writing it, never closes the first, and waits for ever.
            var timeoutTask = Task.Delay(TimeSpan.FromMinutes(5));
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            var processTask = Task.WhenAll(process.WaitForExitAsync(), outputTask, errorTask);

            var completedTask = await Task.WhenAny(processTask, timeoutTask);
            if (completedTask == timeoutTask)
            {
                process.Kill(entireProcessTree: true);
                throw new Exception($"Command timed out after 5 minutes: {command} {arguments}");
            }

            var output = await outputTask;
            var error = await errorTask;

            if (process.ExitCode != 0)
                throw new Exception($"Command failed with exit code {process.ExitCode}:\nCommand: {command} {arguments}\nError: {error}\nOutput: {output}");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new Exception($"Failed to execute command: {command} {arguments}\nError: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Checks whether Git is installed and accessible in the system PATH.
    /// </summary>
    internal static bool IsGitInstalled()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "git",
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            return process?.WaitForExit(5000) == true && process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
