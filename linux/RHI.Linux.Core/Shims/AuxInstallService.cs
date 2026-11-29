// AuxInstallService.cs (Linux shim) -- the few static members of RHI's AuxInstallService that the linked
// services use: ReShade staging paths, the inis folder, version reading and the .original sentinel restore.
// SentinelRestore and IsReShadeFile(Strict) are copied from RenoDXCommander/Services/AuxInstallService*.cs;
// keep them in step with upstream.

using RhiLinux.Install;

namespace RenoDXCommander.Services;

public static class AuxInstallService
{
    public const string RsNormalName = "dxgi.dll";
    public const string RsStaged64   = "ReShade64.dll";
    public const string RsStaged32   = "ReShade32.dll";

    // ~/.local/share/RHI/reshade/ (same layout as %LocalAppData%\RHI\reshade\ on Windows)
    public static readonly string RsStagingDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RHI", "reshade");
    public static string RsStagedPath64 => Path.Combine(RsStagingDir, RsStaged64);
    public static string RsStagedPath32 => Path.Combine(RsStagingDir, RsStaged32);

    public static readonly string RsNightlyStagingDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RHI", "reshade-nightly");
    public static string RsNightlyStagedPath64 => Path.Combine(RsNightlyStagingDir, RsStaged64);
    public static string RsNightlyStagedPath32 => Path.Combine(RsNightlyStagingDir, RsStaged32);

    public static readonly string InisDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RHI", "inis");
    public static string RsIniPath => Path.Combine(InisDir, "reshade.ini");

    /// <summary>
    /// Product version of an installed file, formatted like RHI does ("26.0325.2215" for RenoDX addons,
    /// "6.7.3" for ReShade). Windows' FileVersionInfo can't read native PE resources on Linux, so the
    /// version resource is parsed directly (PeVersionReader).
    /// </summary>
    public static string? ReadInstalledVersion(string installPath, string fileName)
    {
        var filePath = Path.Combine(installPath, fileName);
        if (!File.Exists(filePath))
        {
            CrashReporter.Log($"[AuxInstallService.ReadInstalledVersion] File not found: '{filePath}'");
            return null;
        }
        try
        {
            var raw = PeVersionReader.ReadProductVersion(filePath);
            if (string.IsNullOrEmpty(raw))
            {
                var lastWrite = File.GetLastWriteTimeUtc(filePath);
                var dated = $"{lastWrite:yy}.{lastWrite:MMdd}.{lastWrite:HHmm}";
                CrashReporter.Log($"[AuxInstallService.ReadInstalledVersion] No PE version in '{filePath}', using file date: {dated}");
                return dated;
            }
            return FormatVersion(raw, fileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashReporter.Log($"[AuxInstallService.ReadInstalledVersion] Failed to read version from '{filePath}' — {ex.Message}");
            return null;
        }
    }

    /// <summary>RHI's display format for a raw PE version string (see AuxInstallService.ReadInstalledVersion upstream).</summary>
    internal static string FormatVersion(string raw, string fileName)
    {
        var ver = raw.Trim();
        var parts = ver.Split('.');
        var ext = Path.GetExtension(fileName);
        var isAddon = ext.Equals(".addon64", StringComparison.OrdinalIgnoreCase)
                   || ext.Equals(".addon32", StringComparison.OrdinalIgnoreCase);
        if (isAddon)
        {
            // "0.2026.0325.2215" → "26.0325.2215"
            if (parts.Length >= 2 && parts[0] == "0")
            {
                var remaining = parts.Skip(1).ToArray();
                if (remaining.Length > 0 && remaining[0].Length == 4)
                    remaining[0] = remaining[0].Substring(2);
                ver = string.Join(".", remaining);
            }
        }
        else
        {
            if (parts.Length > 3)
                ver = string.Join(".", parts[0], parts[1], parts[2]);
            if (ver.Contains("UNOFFICIAL", StringComparison.OrdinalIgnoreCase))
                ver = ver.Replace("UNOFFICIAL", "Nightly", StringComparison.OrdinalIgnoreCase).Trim();
        }
        return ver;
    }

    /// <summary>
    /// Restores a file using the sentinel pattern after the deploy file has been deleted.
    ///   No .original           → not ours; leave dest untouched
    ///   .original is 0-byte    → sentinel; delete both dest (if present) and sentinel
    ///   .original is non-zero  → real backup; delete dest (if present) and restore backup
    /// </summary>
    public static void SentinelRestore(string filePath)
    {
        var backup = filePath + ".original";
        if (!File.Exists(backup)) return;

        try
        {
            if (new FileInfo(backup).Length == 0)
            {
                try { if (File.Exists(filePath)) File.Delete(filePath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    CrashReporter.Log($"[AuxInstallService.SentinelRestore] Failed to delete '{Path.GetFileName(filePath)}' (is the game running?) — sentinel kept — {ex.Message}");
                    return;
                }
                File.Delete(backup);
                CrashReporter.Log($"[SentinelRestore] Cleaned up sentinel-placed file: {Path.GetFileName(filePath)}");
            }
            else
            {
                try { if (File.Exists(filePath)) File.Delete(filePath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { CrashReporter.Log($"[AuxInstallService.SentinelRestore] Failed to delete '{Path.GetFileName(filePath)}' before restore — {ex.Message}"); }
                File.Move(backup, filePath);
                CrashReporter.Log($"[SentinelRestore] Restored original: {Path.GetFileName(filePath)}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashReporter.Log($"[SentinelRestore] Failed for '{Path.GetFileName(filePath)}' — {ex.Message}");
        }
    }

    /// <summary>Strict ReShade check: exact size match against staged DLLs, or ReShade-only strings in the binary.</summary>
    public static bool IsReShadeFileStrict(string filePath)
    {
        if (!File.Exists(filePath)) return false;
        var fileSize = new FileInfo(filePath).Length;
        if (fileSize > 15 * 1024 * 1024) return false;

        foreach (var staged in new[] { RsStagedPath64, RsStagedPath32, RsNightlyStagedPath64, RsNightlyStagedPath32 })
            if (File.Exists(staged) && fileSize == new FileInfo(staged).Length)
                return true;

        try
        {
            var text = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(filePath));
            if (text.Contains("ReShade", StringComparison.Ordinal) &&
                (text.Contains("reshade.me", StringComparison.OrdinalIgnoreCase) ||
                 text.Contains("crosire", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { CrashReporter.Log($"[AuxInstallService.IsReShadeFileStrict] Binary scan failed for '{filePath}' — {ex.Message}"); }

        return false;
    }

    public static bool IsReShadeFile(string filePath)
    {
        if (!File.Exists(filePath)) return false;
        if (IsReShadeFileStrict(filePath)) return true;
        var fileSize = new FileInfo(filePath).Length;
        bool hasStagedCopies = File.Exists(RsStagedPath64) || File.Exists(RsStagedPath32)
            || File.Exists(RsNightlyStagedPath64) || File.Exists(RsNightlyStagedPath32);
        return !hasStagedCopies && fileSize > 2 * 1024 * 1024;
    }

    /// <summary>Component records (aux_installed.json) aren't used on Linux; StaleRecords.CleanAll calls this.</summary>
    public static void RemoveStaleDuplicateRecords() { }
}
