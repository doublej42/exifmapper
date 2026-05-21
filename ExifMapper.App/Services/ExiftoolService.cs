using System.Diagnostics;
using System.IO;
using System.Text;

namespace ExifMapper.App.Services;

public sealed class ExiftoolService
{
    private const string ExiftoolPath = @"D:\tools\exiftool-13.58_64\exiftool(-k).exe";

    public async Task<string> ExtractGpsMetadataAsync(string videoPath, CancellationToken cancellationToken)
    {
        var executablePath = ResolveExecutablePath();
        if (!File.Exists(executablePath))
        {
            throw new FileNotFoundException($"Exiftool executable was not found at {ExiftoolPath}");
        }

        var processStartInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            Arguments = $"-ee -G1 -a -s -gps* \"{videoPath}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        using var process = new Process { StartInfo = processStartInfo };
        process.Start();

        // The (-k) variant can pause for Enter after output; a pre-sent newline keeps it non-interactive.
        await process.StandardInput.WriteLineAsync();
        await process.StandardInput.FlushAsync();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var waitTask = process.WaitForExitAsync(cancellationToken);
        var timeoutTask = Task.Delay(TimeSpan.FromMinutes(2), cancellationToken);

        var completed = await Task.WhenAny(waitTask, timeoutTask);
        if (completed == timeoutTask)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignore process termination failures.
            }

            throw new TimeoutException("Exiftool timed out while extracting GPS metadata.");
        }

        await waitTask;
        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Exiftool failed with exit code {process.ExitCode}: {stderr}");
        }

        if (string.IsNullOrWhiteSpace(stdout))
        {
            throw new InvalidOperationException("Exiftool returned no GPS metadata.");
        }

        return stdout;
    }

    private static string ResolveExecutablePath()
    {
        if (!ExiftoolPath.Contains("(-k)", StringComparison.OrdinalIgnoreCase))
        {
            return ExiftoolPath;
        }

        var nonInteractivePath = ExiftoolPath.Replace("(-k)", string.Empty, StringComparison.OrdinalIgnoreCase);
        if (File.Exists(nonInteractivePath))
        {
            return nonInteractivePath;
        }

        return ExiftoolPath;
    }
}
