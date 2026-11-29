// ShaderPackService.cs (Linux shim) -- LumaService creates a ShaderPackService to deploy ReShade shader
// packs (Lilium etc.) next to the mod. Shader pack management isn't ported yet: RenoDX and Luma don't need
// .fx shaders, so this deploys nothing and never claims a game's reshade-shaders folder.

namespace RenoDXCommander.Services;

public class ShaderPackService
{
    public const string GameReShadeShaders = "reshade-shaders";
    internal const string ManagedMarkerFileName = "Managed by RDXC.txt";

    public ShaderPackService(HttpClient http, GitHubETagCache etagCache) { }

    public HashSet<string> GetExcludedFiles(string packId) => new(StringComparer.OrdinalIgnoreCase);

    // Never RHI-managed on Linux, so LumaService doesn't track (and later delete) a user's own shaders.
    public bool IsManagedByRdxc(string gameDir) => false;

    public void RestoreOriginalIfPresent(string gameDir) { }

    public void RemoveFromGameFolder(string gameDir) { }

    public void SyncGameFolder(string gameDir, IEnumerable<string>? selectedPackIds = null,
        Dictionary<string, HashSet<string>>? fileExclusions = null)
    {
        CrashReporter.Log($"[ShaderPackService.SyncGameFolder] Shader packs aren't deployed by RHI for Linux — skipped for '{gameDir}'");
    }
}
