using System.Runtime.InteropServices;
using System.Text;

namespace ApiPin.Storage.Logging;

/// <summary>Writes a crash report straight to disk (not through the queued logger, which may never get to run).</summary>
public static class CrashLog
{
    /// <summary>Writes <c>crash-yyyyMMdd-HHmmss.log</c> in the logs folder and returns its path, or null if even that failed.</summary>
    public static string? Write(Exception exception, string context, string? directory = null, string? version = null)
    {
        try
        {
            directory ??= FileLoggerProvider.DefaultDirectory;
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            var text = new StringBuilder()
                .AppendLine($"ApiPin {version ?? "?"} crash report, {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}")
                .AppendLine($"Where: {context}")
                .AppendLine($"OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})")
                .AppendLine($".NET: {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})")
                .AppendLine()
                .AppendLine(exception.ToString())
                .ToString();
            File.AppendAllText(path, text);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
