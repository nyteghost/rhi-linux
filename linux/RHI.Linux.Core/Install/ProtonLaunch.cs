// ProtonLaunch.cs -- which DLL name ReShade gets per graphics API, and the Steam launch option that makes
// Proton/Wine load it from the game folder (native) before its own builtin (WINEDLLOVERRIDES ...=n,b).

using RenoDXCommander.Models;

namespace RhiLinux.Install;

public static class ProtonLaunch
{
    /// <summary>
    /// ReShade's file name for the game's APIs. Same order as RHI's ResolveAutoReShadeFilename:
    /// DX11/12 → dxgi.dll (many games import d3d9 for legacy reasons), DX9 → d3d9.dll, DX8 → d3d8.dll,
    /// OpenGL only → opengl32.dll, everything else → dxgi.dll.
    /// </summary>
    public static string ReShadeDllName(IReadOnlyCollection<GraphicsApiType> apis)
    {
        if (apis.Contains(GraphicsApiType.DirectX11) || apis.Contains(GraphicsApiType.DirectX12)) return "dxgi.dll";
        if (apis.Contains(GraphicsApiType.DirectX9)) return "d3d9.dll";
        if (apis.Contains(GraphicsApiType.DirectX8)) return "d3d8.dll";
        if (apis.Count == 1 && apis.Contains(GraphicsApiType.OpenGL)) return "opengl32.dll";
        return "dxgi.dll";
    }

    /// <summary>True when ReShade can't be loaded by a DLL override (Vulkan-only games need ReShade's Vulkan layer).</summary>
    /// <summary>
    /// DLLs that Proton already loads from the game folder without a launch option: its own DXVK / vkd3d builds
    /// are set to "native", and Wine looks in the exe's folder first. ReShade under these names loads whenever the
    /// file is there; the override only matters for the others (opengl32) and for plain Wine.
    /// </summary>
    public static bool LoadsWithoutOverride(string dllName) =>
        OverrideKey(dllName) is "dxgi" or "d3d9" or "d3d8" or "d3d11" or "d3d10core";

    public static bool IsVulkanOnly(IReadOnlyCollection<GraphicsApiType> apis) =>
        apis.Contains(GraphicsApiType.Vulkan)
        && !apis.Any(a => a is GraphicsApiType.DirectX8 or GraphicsApiType.DirectX9 or GraphicsApiType.DirectX10
                              or GraphicsApiType.DirectX11 or GraphicsApiType.DirectX12 or GraphicsApiType.OpenGL);

    /// <summary>"dxgi.dll" → "dxgi" (the name Wine's override list uses).</summary>
    public static string OverrideKey(string dllName) =>
        Path.GetFileNameWithoutExtension(dllName).ToLowerInvariant();

    /// <summary>WINEDLLOVERRIDES value for the given DLLs: "dxgi=n,b" or "d3d9=n,b;dxgi=n,b".</summary>
    public static string DllOverrides(IEnumerable<string> dllNames) =>
        string.Join(';', dllNames.Select(OverrideKey).Distinct().OrderBy(k => k, StringComparer.Ordinal).Select(k => $"{k}=n,b"));

    /// <summary>The DLL override alone, e.g. WINEDLLOVERRIDES="dxgi=n,b" %command%</summary>
    public static string LaunchOption(IEnumerable<string> dllNames) =>
        $"WINEDLLOVERRIDES=\"{DllOverrides(dllNames)}\" %command%";

    /// <summary>
    /// The launch option rhi prints: Wayland + HDR for Proton, then the DLL override. Always spelled out,
    /// because variables set in a shell config usually don't reach a Steam started from the desktop.
    /// </summary>
    public static string HdrLaunchOption(IEnumerable<string> dllNames) =>
        $"PROTON_ENABLE_WAYLAND=1 PROTON_ENABLE_HDR=1 {LaunchOption(dllNames)}";
}
