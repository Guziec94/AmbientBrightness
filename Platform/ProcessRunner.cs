using System.Diagnostics;

namespace AmbientBrightness.Platform;

/// <summary>Bezpieczne uruchamianie krótkich narzędzi CLI z twardym timeoutem (bez deadlocku na pipe stdout/stderr).</summary>
internal static class ProcessRunner
{
    public static string? Run(string fileName, IEnumerable<string> arguments, int timeoutMs = 5000)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = false,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string arg in arguments)
                psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi);
            if (proc == null) return null;

            Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(500);
                }
                catch { }
                return null;
            }

            if (proc.ExitCode != 0) return null;
            return outTask.Wait(1000) ? outTask.Result : null;
        }
        catch { return null; }
    }
}
