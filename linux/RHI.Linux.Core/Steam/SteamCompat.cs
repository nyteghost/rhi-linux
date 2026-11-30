// SteamCompat.cs -- which Proton (compatibility tool) Steam runs a game with, read from Steam's
// config/config.vdf (InstallConfigStore › Software › Valve › Steam › CompatToolMapping).
// Per-game entries are keyed by app id; key "0" is the "Steam Play for all other titles" default.
// Steam saves this file when it exits or after a settings change, so a change made seconds ago may not
// be there yet.

using RenoDXCommander.Services;

namespace RhiLinux.Steam;

public enum ProtonHdrSupport
{
    /// <summary>No entry: Steam's built-in default (Proton Experimental at the time of writing).</summary>
    SteamDefault,
    /// <summary>Valve's own builds (proton_experimental, proton_10, proton_hotfix...).</summary>
    ValveBuild,
    /// <summary>GE-Proton, Proton-CachyOS: builds where the game's HDR option shows up.</summary>
    HdrBuild,
    /// <summary>Some other custom tool.</summary>
    Unknown,
}

public sealed record CompatTool(string? Name, bool IsGameSetting, ProtonHdrSupport Hdr)
{
    public string Label => Name == null ? "Steam default (Proton Experimental)" : DisplayName(Name);

    /// <summary>
    /// Valve's internal tool names in a readable form: proton_experimental → "Proton Experimental",
    /// proton_10 → "Proton 10", proton_hotfix → "Proton Hotfix". Other tools (GE-Proton10-12, proton-cachyos-…)
    /// keep their own names.
    /// </summary>
    public static string DisplayName(string name)
    {
        if (!name.StartsWith("proton_", StringComparison.OrdinalIgnoreCase)) return name;
        var rest = name["proton_".Length..];
        var words = rest.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Length > 0 && char.IsLetter(w[0]) ? char.ToUpperInvariant(w[0]) + w[1..] : w);
        return "Proton " + string.Join(' ', words);
    }

    /// <summary>Label plus where the setting comes from, e.g. "proton_10 (Steam's default for all games)".</summary>
    public string Describe => Name == null || IsGameSetting ? Label : $"{Label} (Steam's default for all games)";

    /// <summary>True when the game's HDR option is likely missing with this tool.</summary>
    public bool NeedsHdrWarning => Hdr is ProtonHdrSupport.SteamDefault or ProtonHdrSupport.ValveBuild;
}

public static class SteamCompat
{
    /// <summary>The compatibility tool Steam uses for <paramref name="appId"/>, or null when no config.vdf was found.</summary>
    public static CompatTool? ForApp(IEnumerable<string> steamRoots, int appId) => ForKey(steamRoots, appId.ToString());

    /// <summary>Same, by CompatToolMapping key (a Steam app id, or a shortcut's unsigned id).</summary>
    public static CompatTool? ForKey(IEnumerable<string> steamRoots, string key)
    {
        foreach (var root in steamRoots)
        {
            var path = System.IO.Path.Combine(root, "config", "config.vdf");
            if (!File.Exists(path)) continue;
            try { return ForKey(File.ReadAllText(path), key); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CrashReporter.Log($"[SteamCompat.ForApp] Couldn't read '{path}' — {ex.Message}");
            }
        }
        return null;
    }

    public static CompatTool ForApp(string configVdfText, int appId) => ForKey(configVdfText, appId.ToString());

    public static CompatTool ForKey(string configVdfText, string key)
    {
        var mapping = Vdf.Parse(configVdfText).At("InstallConfigStore", "Software", "Valve", "Steam", "CompatToolMapping");
        var game = ToolName(mapping, key);
        if (game != null) return new CompatTool(game, IsGameSetting: true, Classify(game));
        var global = ToolName(mapping, "0");
        if (global != null) return new CompatTool(global, IsGameSetting: false, Classify(global));
        return new CompatTool(null, IsGameSetting: false, ProtonHdrSupport.SteamDefault);
    }

    private static string? ToolName(VdfNode? mapping, string key)
    {
        var name = mapping?[key]?.GetString("name");
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    public static ProtonHdrSupport Classify(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return ProtonHdrSupport.SteamDefault;
        var n = name.ToLowerInvariant();
        if (n.Contains("ge-proton") || n.Contains("proton-ge") || n.Contains("cachyos")) return ProtonHdrSupport.HdrBuild;
        if (n.StartsWith("proton_", StringComparison.Ordinal)) return ProtonHdrSupport.ValveBuild;
        return ProtonHdrSupport.Unknown;
    }
}
