// LinuxAuxFileService.cs (Linux shim) -- LumaService only needs two IAuxFileService members:
// EnsureInisDir (seed the reshade.ini template) and MergeRsIni (deploy it into the game folder).
// RHI's full IAuxFileService (DXGI identification, Vulkan inis, legacy channels) isn't ported.

using RhiLinux.Install;

namespace RenoDXCommander.Services;

public interface IAuxFileService
{
    void EnsureInisDir();
    void MergeRsIni(string gameDir, string? screenshotSavePath = null, string? overlayHotkey = null,
        string? screenshotHotkey = null, string? gameName = null, int peakNits = 0);
}

public sealed class LinuxAuxFileService : IAuxFileService
{
    public void EnsureInisDir() => ReShadeIni.EnsureTemplate();

    public void MergeRsIni(string gameDir, string? screenshotSavePath = null, string? overlayHotkey = null,
        string? screenshotHotkey = null, string? gameName = null, int peakNits = 0)
        => ReShadeIni.DeployIfMissing(gameDir);
}
