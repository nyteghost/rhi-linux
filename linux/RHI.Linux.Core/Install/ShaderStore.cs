// ShaderStore.cs -- ReShade's standard shaders (crosire/reshade-shaders, "slim" branch) for the games RHI puts
// ReShade into. Downloaded once to ~/.local/share/RHI/shaders/reshade-shaders and copied into
// <game>/reshade-shaders, which is where RHI's ReShade.ini looks (EffectSearchPaths=.\reshade-shaders\Shaders\**).
//
// A reshade-shaders folder RHI didn't make (one you cloned or filled yourself) is left alone. In a folder RHI made,
// .rhi-shaders lists every file RHI copied; uninstall deletes only those, so shaders you add there stay.

using System.IO.Compression;
using RenoDXCommander.Services;

namespace RhiLinux.Install;

public enum ShaderDeployResult { Installed, UserFolder }

public static class ShaderStore
{
    public const string ZipUrl = "https://github.com/crosire/reshade-shaders/archive/refs/heads/slim.zip";
    public const string FolderName = "reshade-shaders";
    public const string MarkerName = ".rhi-shaders";
    private static readonly string[] PackFolders = { "Shaders", "Textures" };

    /// <summary>How old the staged pack can get before 'update' downloads it again.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

    public static string StagingRoot { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RHI", "shaders");

    public static string StagedDir => Path.Combine(StagingRoot, FolderName);
    private static string StampPath => Path.Combine(StagingRoot, "downloaded.txt");

    public static bool IsStaged
    {
        get
        {
            var shaders = Path.Combine(StagedDir, "Shaders");
            try { return Directory.Exists(shaders) && Directory.EnumerateFiles(shaders, "*.fx", SearchOption.AllDirectories).Any(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    public static DateTime? StagedAt => File.Exists(StampPath) ? File.GetLastWriteTimeUtc(StampPath) : null;

    public static bool IsStale => !IsStaged || StagedAt is not { } t || DateTime.UtcNow - t > MaxAge;

    /// <summary>Downloads the slim pack and replaces the staged copy. False (logged) when it can't.</summary>
    public static async Task<bool> DownloadAsync(HttpClient http, IProgress<(string message, double percent)>? progress)
    {
        progress?.Report(("Downloading ReShade's standard shaders (crosire/reshade-shaders)", 0));
        Directory.CreateDirectory(StagingRoot);
        var zip = Path.Combine(StagingRoot, "slim.zip.rhi-tmp");
        var extract = Path.Combine(StagingRoot, "extract.rhi-tmp");
        try
        {
            using (var resp = await http.GetAsync(ZipUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                await using var fs = File.Create(zip);
                await resp.Content.CopyToAsync(fs).ConfigureAwait(false);
            }
            if (Directory.Exists(extract)) Directory.Delete(extract, recursive: true);
            ZipFile.ExtractToDirectory(zip, extract);

            // GitHub zips have one top folder (reshade-shaders-slim/) holding Shaders/ and Textures/
            var root = Directory.GetDirectories(extract).FirstOrDefault(d => Directory.Exists(Path.Combine(d, "Shaders")));
            if (root == null)
            {
                CrashReporter.Log("[ShaderStore.DownloadAsync] No Shaders folder in the downloaded zip");
                return false;
            }
            if (Directory.Exists(StagedDir)) Directory.Delete(StagedDir, recursive: true);
            Directory.Move(root, StagedDir);
            File.WriteAllText(StampPath, DateTime.UtcNow.ToString("O"));
            CrashReporter.Log($"[ShaderStore.DownloadAsync] Staged shaders in '{StagedDir}'");
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException
                                       or TaskCanceledException or UnauthorizedAccessException)
        {
            CrashReporter.Log($"[ShaderStore.DownloadAsync] {ex.Message}");
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(zip)) File.Delete(zip);
                if (Directory.Exists(extract)) Directory.Delete(extract, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CrashReporter.Log($"[ShaderStore.DownloadAsync] Cleanup: {ex.Message}");
            }
        }
    }

    /// <summary>True when the game's reshade-shaders folder is one RHI made.</summary>
    public static bool IsRhiManaged(string installPath) => File.Exists(Path.Combine(installPath, FolderName, MarkerName));

    /// <summary>
    /// Copies the staged pack into &lt;installPath&gt;/reshade-shaders. A folder RHI didn't make is left alone.
    /// In one it made, files it copied before are refreshed and ones the pack no longer has are removed.
    /// </summary>
    public static ShaderDeployResult Deploy(string installPath)
    {
        if (!IsStaged) throw new InvalidOperationException("The shaders aren't downloaded yet.");
        var target = Path.Combine(installPath, FolderName);
        var marker = Path.Combine(target, MarkerName);
        if (Directory.Exists(target) && !File.Exists(marker))
        {
            CrashReporter.Log($"[ShaderStore.Deploy] '{target}' isn't RHI's; left alone");
            return ShaderDeployResult.UserFolder;
        }

        var previous = ReadMarker(marker);
        var copied = new List<string>();
        Directory.CreateDirectory(target);
        foreach (var sub in PackFolders)
        {
            var src = Path.Combine(StagedDir, sub);
            if (!Directory.Exists(src)) continue;
            foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(StagedDir, file);
                var dest = FileHelper.SafeCombine(target, rel);
                if (dest == null) continue;
                // Same name as a file you put there yourself: yours stays
                if (File.Exists(dest) && !previous.Contains(rel)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest, overwrite: true);
                copied.Add(rel);
            }
        }
        foreach (var gone in previous.Except(copied)) DeleteFile(target, gone);
        File.WriteAllLines(marker, copied);
        CrashReporter.Log($"[ShaderStore.Deploy] {copied.Count} file(s) into '{target}'");
        return ShaderDeployResult.Installed;
    }

    /// <summary>Deletes the files RHI copied (and folders left empty). False when the folder isn't RHI's.</summary>
    public static bool Remove(string installPath)
    {
        var target = Path.Combine(installPath, FolderName);
        var marker = Path.Combine(target, MarkerName);
        if (!File.Exists(marker)) return false;

        foreach (var rel in ReadMarker(marker)) DeleteFile(target, rel);
        File.Delete(marker);
        DeleteEmptyDirs(target);
        CrashReporter.Log($"[ShaderStore.Remove] Removed RHI's shaders from '{target}'");
        return true;
    }

    private static HashSet<string> ReadMarker(string marker)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (!File.Exists(marker)) return set;
        foreach (var line in File.ReadAllLines(marker))
            if (!string.IsNullOrWhiteSpace(line)) set.Add(line.Trim());
        return set;
    }

    private static void DeleteFile(string target, string rel)
    {
        var path = FileHelper.SafeCombine(target, rel);
        if (path == null || !File.Exists(path)) return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashReporter.Log($"[ShaderStore.DeleteFile] '{path}': {ex.Message}");
        }
    }

    private static void DeleteEmptyDirs(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var sub in Directory.GetDirectories(dir)) DeleteEmptyDirs(sub);
        try
        {
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashReporter.Log($"[ShaderStore.DeleteEmptyDirs] '{dir}': {ex.Message}");
        }
    }
}
