// AppPaths.cs (Linux shim) -- RHI ships 7z.exe beside RHI.exe. On Linux the distro's 7-Zip is used
// (CachyOS/Arch: the "7zip" package provides 7z; p7zip provides 7z/7za).

namespace RenoDXCommander.Services;

public static class AppPaths
{
    public static string ExeDir { get; } =
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    public static string InExeDir(string fileName) => Path.Combine(ExeDir, fileName);

    /// <summary>7-Zip executable for LumaService's .7z extraction. Falls back to "7z" on PATH.</summary>
    public static string Bundled7Zip => Find7Zip() ?? "7z";

    public static string? Find7Zip()
    {
        foreach (var name in new[] { "7z", "7zz", "7za" })
        {
            var found = FindOnPath(name);
            if (found != null) return found;
        }
        return null;
    }

    public static string? FindOnPath(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
