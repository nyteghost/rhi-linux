// CrashReporter.cs (Linux shim) -- stands in for RHI's Windows CrashReporter.
// The linked RHI services only call Log() and read VerboseLogging. Here they go to a daily log file in
// ~/.local/share/RHI/Logs/, and to stderr when the CLI runs with --verbose.

namespace RenoDXCommander.Services;

public static class CrashReporter
{
    private static readonly object _lock = new();

    public static string LogDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RHI", "Logs");

    public static string LogPath { get; } = Path.Combine(LogDir, $"rhi-linux_{DateTime.Now:yyyy-MM-dd}.txt");

    /// <summary>Extra-detail logging inside the linked services.</summary>
    public static bool VerboseLogging { get; set; }

    /// <summary>Also write every log line to stderr (CLI --verbose).</summary>
    public static bool EchoToConsole { get; set; }

    /// <summary>Tests turn file logging off.</summary>
    public static bool WriteToFile { get; set; } = true;

    public static void Log(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
        lock (_lock)
        {
            if (EchoToConsole)
                Console.Error.WriteLine(line);
            if (!WriteToFile) return;
            try
            {
                Directory.CreateDirectory(LogDir);
                File.AppendAllText(LogPath, line + Environment.NewLine);
            }
            catch (IOException) { /* logging must never break an install */ }
            catch (UnauthorizedAccessException) { }
        }
    }
}
