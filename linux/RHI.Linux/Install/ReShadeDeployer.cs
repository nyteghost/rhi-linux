// ReShadeDeployer.cs -- puts RHI's staged ReShade (add-on build) into a game folder under the DLL name
// its graphics API needs, following RHI's .original sentinel rules:
//   game had no such file  → 0-byte <name>.original (RHI owns the file; uninstall deletes it)
//   game had its own file  → moved to <name>.original (restored on uninstall); only with --force
//   file is already ReShade → overwritten, existing .original kept
// Records live in ~/.local/share/RHI/linux_reshade.json.

using System.Text.Json;
using RenoDXCommander.Services;

namespace RhiLinux.Install;

public sealed class ReShadeRecord
{
    public string GameName { get; set; } = "";
    public int SteamAppId { get; set; }
    public string InstallPath { get; set; } = "";
    public string DllName { get; set; } = "dxgi.dll";
    public bool Is32Bit { get; set; }
    public string? Version { get; set; }
    public bool CreatedIni { get; set; }
    public DateTime InstalledAt { get; set; }
}

public sealed class ForeignDllException : Exception
{
    public string FilePath { get; }
    public ForeignDllException(string filePath)
        : base($"'{Path.GetFileName(filePath)}' in the game folder isn't ReShade (another mod, DXVK, Special K, ENB, or the game's own file). " +
               "Re-run with --force to back it up as .original and install ReShade over it.")
        => FilePath = filePath;
}

public static class ReShadeDeployer
{
    private static readonly object _lock = new();

    public static string DbPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RHI", "linux_reshade.json");

    public static string StagedPath(bool is32Bit) =>
        is32Bit ? AuxInstallService.RsStagedPath32 : AuxInstallService.RsStagedPath64;

    public static bool IsStaged(bool is32Bit) =>
        File.Exists(StagedPath(is32Bit)) && new FileInfo(StagedPath(is32Bit)).Length > 1_000_000;

    /// <summary>Copies staged ReShade into <paramref name="installPath"/> as <paramref name="dllName"/>.</summary>
    public static ReShadeRecord Deploy(string gameName, int appId, string installPath, string dllName, bool is32Bit, bool force)
    {
        var staged = StagedPath(is32Bit);
        if (!File.Exists(staged))
            throw new FileNotFoundException($"ReShade isn't staged yet ({staged}). Run 'rhi update' first.", staged);
        if (!Directory.Exists(installPath))
            throw new DirectoryNotFoundException($"Game folder not found: {installPath}");

        var dest = Path.Combine(installPath, dllName);
        var backup = dest + ".original";

        if (File.Exists(dest) && !AuxInstallService.IsReShadeFile(dest))
        {
            if (!force) throw new ForeignDllException(dest);
            if (File.Exists(backup))
                throw new IOException($"Both '{dllName}' and '{dllName}.original' exist and '{dllName}' isn't ReShade. Sort them out by hand first.");
            File.Move(dest, backup);
            CrashReporter.Log($"[ReShadeDeployer.Deploy] Backed up foreign '{dest}' to .original");
        }
        else if (!File.Exists(dest) && !File.Exists(backup))
        {
            File.WriteAllBytes(backup, Array.Empty<byte>()); // sentinel: RHI placed this file
        }

        var tmp = dest + ".rhi-tmp";
        File.Copy(staged, tmp, overwrite: true);
        File.Move(tmp, dest, overwrite: true);

        bool createdIni = ReShadeIni.DeployIfMissing(installPath);
        var previous = FindRecord(installPath);

        var record = new ReShadeRecord
        {
            GameName = gameName,
            SteamAppId = appId,
            InstallPath = installPath,
            DllName = dllName,
            Is32Bit = is32Bit,
            Version = ReShadeUpdateService.GetStagedVersion(),
            CreatedIni = createdIni || (previous?.CreatedIni ?? false),
            InstalledAt = DateTime.UtcNow,
        };

        // A different DLL name than last time (API override changed): take the old file out
        if (previous != null && !previous.DllName.Equals(dllName, StringComparison.OrdinalIgnoreCase))
            RemoveDll(installPath, previous.DllName);

        SaveRecord(record);
        CrashReporter.Log($"[ReShadeDeployer.Deploy] ReShade {(is32Bit ? "32" : "64")}-bit as '{dllName}' in '{installPath}'");
        return record;
    }

    /// <summary>Removes ReShade from the game folder (sentinel restore). purgeIni also deletes a ReShade.ini RHI created.</summary>
    public static bool Remove(ReShadeRecord record, bool purgeIni)
    {
        RemoveDll(record.InstallPath, record.DllName);
        if (purgeIni && record.CreatedIni)
        {
            var ini = ReShadeIni.FindGameIni(record.InstallPath);
            if (ini != null)
            {
                try { File.Delete(ini); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { CrashReporter.Log($"[ReShadeDeployer.Remove] Couldn't delete '{ini}' — {ex.Message}"); }
            }
        }
        RemoveRecord(record.InstallPath);
        return true;
    }

    private static void RemoveDll(string installPath, string dllName)
    {
        var dest = Path.Combine(installPath, dllName);
        if (File.Exists(dest + ".original"))
        {
            AuxInstallService.SentinelRestore(dest);
        }
        else if (File.Exists(dest) && AuxInstallService.IsReShadeFile(dest))
        {
            // No sentinel (installed by an older build or by hand) but it is ReShade: remove it
            File.Delete(dest);
        }
    }

    /// <summary>Copies the newly staged ReShade over every recorded install whose file is still ReShade.</summary>
    public static List<(ReShadeRecord record, string? error)> RedeployAll()
    {
        var results = new List<(ReShadeRecord, string?)>();
        foreach (var r in LoadAll())
        {
            try
            {
                var dest = Path.Combine(r.InstallPath, r.DllName);
                if (!File.Exists(dest)) { results.Add((r, "file missing (removed by hand?) — skipped")); continue; }
                if (!AuxInstallService.IsReShadeFile(dest)) { results.Add((r, "file is no longer ReShade — skipped")); continue; }
                var tmp = dest + ".rhi-tmp";
                File.Copy(StagedPath(r.Is32Bit), tmp, overwrite: true);
                File.Move(tmp, dest, overwrite: true);
                r.Version = ReShadeUpdateService.GetStagedVersion();
                SaveRecord(r);
                results.Add((r, null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                results.Add((r, ex.Message));
            }
        }
        return results;
    }

    // ── Records ────────────────────────────────────────────────────────────────

    public static List<ReShadeRecord> LoadAll()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(DbPath)) return new();
                return JsonSerializer.Deserialize<List<ReShadeRecord>>(File.ReadAllText(DbPath)) ?? new();
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                CrashReporter.Log($"[ReShadeDeployer.LoadAll] {ex.Message}");
                return new();
            }
        }
    }

    public static ReShadeRecord? FindRecord(string installPath) =>
        LoadAll().FirstOrDefault(r => r.InstallPath.Equals(installPath, StringComparison.Ordinal));

    private static void SaveRecord(ReShadeRecord record)
    {
        lock (_lock)
        {
            var all = LoadAll().Where(r => !r.InstallPath.Equals(record.InstallPath, StringComparison.Ordinal)).ToList();
            all.Add(record);
            WriteAll(all);
        }
    }

    private static void RemoveRecord(string installPath)
    {
        lock (_lock)
        {
            WriteAll(LoadAll().Where(r => !r.InstallPath.Equals(installPath, StringComparison.Ordinal)).ToList());
        }
    }

    private static void WriteAll(List<ReShadeRecord> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
        var tmp = DbPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, DbPath, overwrite: true);
    }
}
