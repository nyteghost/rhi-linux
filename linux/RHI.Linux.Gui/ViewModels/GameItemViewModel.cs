// GameItemViewModel.cs -- one Steam game: what was detected, which mods match, what RHI has installed.

using CommunityToolkit.Mvvm.ComponentModel;
using RenoDXCommander.Models;
using RhiLinux.Core;
using RhiLinux.Install;
using RhiLinux.Steam;

namespace RhiLinux.Gui.ViewModels;

public sealed partial class GameItemViewModel : ObservableObject
{
    private readonly GameActions _actions;

    public GameInfo Info { get; }
    public GameMod? Mod { get; }
    public LumaMod? LumaMod { get; }
    public CompatTool? Proton { get; }

    public GameItemViewModel(RhiContext ctx, GameActions actions, GameInfo info)
    {
        _actions = actions;
        Info = info;
        if (info.HasWindowsExe)
        {
            Mod = ctx.MatchRenoDx(info);
            LumaMod = ctx.MatchLuma(info);
        }
        Proton = ctx.CompatToolFor(info.Game);
        _installed = actions.Installed(info);
        _renoDxVersion = _installed.RenoDx != null ? GameActions.RenoDxVersion(info, _installed.RenoDx) : null;
    }

    // ── Detected ───────────────────────────────────────────────────────────────

    public string Name => Info.Game.Name;
    public int AppId => Info.Game.AppId;
    public bool HasWindowsExe => Info.HasWindowsExe;
    public string EngineLabel => Info.Engine == RenoDXCommander.Models.EngineType.Unknown ? "Unknown engine" : Info.EngineLabel;
    public string ApiLabel => HasWindowsExe ? Info.ApiLabel : "No Windows exe";
    public string BitLabel => Info.Is32Bit ? "32-bit" : "64-bit";
    public string ProtonLabel => Proton?.Label ?? "Proton unknown";
    public bool ProtonWarning => HasWindowsExe && Proton?.NeedsHdrWarning == true;
    public string ProtonWarningText => Proton == null ? "" :
        $"This game runs with {Proton.Describe}. With Valve's Proton builds games often say \"hardware does not support HDR\". " +
        "Pick GE-Proton or Proton-CachyOS under the game's Properties > Compatibility in Steam.";
    public string ExeFolder => Info.InstallPath;

    // ── Matches ────────────────────────────────────────────────────────────────

    public string ModLabel => Mod == null ? "No RenoDX mod" : GameActions.DescribeMod(Mod);
    public string LumaLabel => LumaMod == null ? "No Luma mod" : $"{LumaMod.Name} by {LumaMod.Author}";
    public bool CanInstallRenoDx => HasWindowsExe && Mod?.SnapshotUrl != null;
    public bool CanInstallLuma => HasWindowsExe && LumaMod?.DownloadUrl != null;
    public bool CanInstallReShade => HasWindowsExe;
    public string? ModPageUrl => Mod?.NexusUrl ?? Mod?.NameUrl;

    public string InstallRenoDxLabel => _installed.RenoDx != null ? "Reinstall ReShade + RenoDX" : "Install ReShade + RenoDX";
    public string InstallLumaLabel => _installed.Luma != null ? "Reinstall ReShade + Luma" : "Install ReShade + Luma";

    // ── Installed ──────────────────────────────────────────────────────────────

    private InstalledState _installed;
    private string? _renoDxVersion;

    public bool IsInstalled => _installed.Any;

    public string ReShadeStatus => _installed.ReShade == null
        ? "Not installed"
        : $"{_installed.ReShade.Version} as {_installed.ReShade.DllName}";

    public string RenoDxStatus => _installed.RenoDx == null
        ? (Mod == null ? "No mod for this game" : $"Not installed · {ModLabel}")
        : $"{_installed.RenoDx.AddonFileName}{(_renoDxVersion != null ? $" · {_renoDxVersion}" : "")}";

    public string LumaStatus => _installed.Luma == null
        ? (LumaMod == null ? "No mod for this game" : $"Not installed · {LumaLabel}")
        : $"Installed · build {_installed.Luma.InstalledBuildNumber}";

    /// <summary>Right-hand label in the game list.</summary>
    public string ListStatus
    {
        get
        {
            if (!HasWindowsExe) return "Native";
            if (_installed.RenoDx != null) return "RenoDX";
            if (_installed.Luma != null) return "Luma";
            if (_installed.ReShade != null) return "ReShade";
            if (Mod != null)
            {
                if (Mod.SnapshotUrl == null) return Mod.NexusUrl != null ? "Nexus" : "Manual";
                return Mod.IsGenericUnreal || Mod.IsGenericUnity ? "Generic" : "Mod available";
            }
            return LumaMod != null ? "Luma available" : "";
        }
    }

    public string LaunchOption =>
        ProtonLaunch.HdrLaunchOption(new[] { _installed.ReShade?.DllName ?? Info.ReShadeDll });

    /// <summary>Re-reads RHI's install records after an install, uninstall or update.</summary>
    public void RefreshInstalled()
    {
        _installed = _actions.Installed(Info);
        _renoDxVersion = _installed.RenoDx != null ? GameActions.RenoDxVersion(Info, _installed.RenoDx) : null;
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(ReShadeStatus));
        OnPropertyChanged(nameof(RenoDxStatus));
        OnPropertyChanged(nameof(LumaStatus));
        OnPropertyChanged(nameof(ListStatus));
        OnPropertyChanged(nameof(LaunchOption));
        OnPropertyChanged(nameof(InstallRenoDxLabel));
        OnPropertyChanged(nameof(InstallLumaLabel));
    }
}
