// LinuxUpdateLogService.cs -- IUpdateLogService for ReShadeUpdateService. One JSON object per line in
// ~/.local/share/RHI/update_log_linux.jsonl.

using System.Text.Json;
using RenoDXCommander.Models;

namespace RenoDXCommander.Services;

public sealed class LinuxUpdateLogService : IUpdateLogService
{
    private static readonly object _lock = new();

    public static string LogPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RHI", "update_log_linux.jsonl");

    public void Record(UpdateLogEntry entry)
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                File.AppendAllText(LogPath, JsonSerializer.Serialize(entry) + Environment.NewLine);
            }
            catch (IOException ex) { CrashReporter.Log($"[LinuxUpdateLogService.Record] {ex.Message}"); }
        }
    }

    public IReadOnlyList<UpdateLogEntry> GetAll()
    {
        lock (_lock)
        {
            var list = new List<UpdateLogEntry>();
            if (!File.Exists(LogPath)) return list;
            foreach (var line in File.ReadLines(LogPath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var e = JsonSerializer.Deserialize<UpdateLogEntry>(line);
                    if (e != null) list.Add(e);
                }
                catch (JsonException) { }
            }
            return list;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            try { if (File.Exists(LogPath)) File.Delete(LogPath); }
            catch (IOException ex) { CrashReporter.Log($"[LinuxUpdateLogService.Clear] {ex.Message}"); }
        }
    }
}
