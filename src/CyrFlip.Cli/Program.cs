using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip.Cli
{
    /// <summary>
    /// Thin console-subsystem companion entrypoint (<c>cyrflip.com</c>, CYRFLP-0235): forwards arguments to the
    /// sibling GUI-subsystem <c>CyrFlip.exe</c> (or <c>CyrFlip_x86.exe</c>), streams raw stdout/stderr bytes
    /// synchronously, and exits with CyrFlip's exact exit code.
    /// </summary>
    internal static class Program
    {
        private const int PostExitDrainMs = 500;

        private static int Main(string[] args)
        {
            string? selfPath = ResolveSelfPath();
            string? targetExe = CliLauncher.ResolveTargetExe(selfPath);
            if (targetExe == null)
            {
                Console.Error.WriteLine("cyrflip: CyrFlip.exe was not found beside cyrflip.com.");
                return CliLauncher.ExitNotFound;
            }

            string arguments = CliLauncher.BuildArguments(args);
            if (CliLauncher.ShouldLaunchDetached(args))
            {
                if (!CliLauncher.TryStartDetached(targetExe, arguments))
                {
                    Console.Error.WriteLine("cyrflip: CyrFlip.exe could not be started.");
                    return CliLauncher.ExitLaunchFailed;
                }
                return 0;
            }

            return RunSynchronously(targetExe, arguments);
        }

        private static string? ResolveSelfPath()
        {
            try
            {
                using Process current = Process.GetCurrentProcess();
                string? mainModule = current.MainModule?.FileName;
                if (!string.IsNullOrEmpty(mainModule))
                    return mainModule;
            }
            catch (Exception) { }

            string location = typeof(Program).Assembly.Location;
            return string.IsNullOrEmpty(location) ? null : location;
        }

        private static int RunSynchronously(string targetExe, string arguments)
        {
            var psi = new ProcessStartInfo
            {
                FileName = targetExe,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = false,
            };

            Process? child;
            try
            {
                child = Process.Start(psi);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("cyrflip: failed to start CyrFlip.exe: " + ex.Message);
                return CliLauncher.ExitLaunchFailed;
            }

            if (child == null)
            {
                Console.Error.WriteLine("cyrflip: CyrFlip.exe could not be started.");
                return CliLauncher.ExitLaunchFailed;
            }

            using (child)
            {
                int cancelled = 0;
                ConsoleCancelEventHandler cancelHandler = (_, e) =>
                {
                    e.Cancel = true;
                    Interlocked.Exchange(ref cancelled, 1);
                    try
                    {
                        if (!child.HasExited)
                            child.Kill();
                    }
                    catch (Exception) { }
                };

                Console.CancelKeyPress += cancelHandler;
                try
                {
                    Task outTask = Task.Run(() => PumpStream(child.StandardOutput.BaseStream, Console.OpenStandardOutput()));
                    Task errTask = Task.Run(() => PumpStream(child.StandardError.BaseStream, Console.OpenStandardError()));

                    child.WaitForExit();
                    // Wait briefly for buffered stdout/stderr to finish flushing; bounded so a grandchild that
                    // inherited pipe handles (such as a launched scenario app) can never wedge the launcher.
                    Task.WhenAll(outTask, errTask).Wait(PostExitDrainMs);

                    if (Volatile.Read(ref cancelled) != 0)
                        return CliLauncher.ExitStopped;

                    return child.ExitCode;
                }
                finally
                {
                    Console.CancelKeyPress -= cancelHandler;
                }
            }
        }

        private static void PumpStream(Stream source, Stream destination)
        {
            try
            {
                using (destination)
                {
                    byte[] buffer = new byte[4096];
                    int read;
                    while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        destination.Write(buffer, 0, read);
                        destination.Flush();
                    }
                }
            }
            catch (Exception) { }
        }
    }
}
