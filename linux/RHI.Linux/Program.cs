// Program.cs -- RHI for Linux command line.

using RenoDXCommander.Services;
using RhiLinux.Cli;
using RhiLinux.Core;
using RhiLinux.Steam;

namespace RhiLinux;

public static class Program
{
    private const string Usage = """
        rhi - RenoDX / Luma / ReShade installer for Steam games on Linux (Proton)

        Usage:
          rhi scan [--luma] [--all] [--json]       List games (Steam, non-Steam shortcuts, Lutris, Faugus): engine, API, mods, what's installed
          rhi info <game> [--luma] [--api X]       Details for one game and the launch option it needs
          rhi install <game> [options]             ReShade + the game's RenoDX mod (or Luma with --luma)
          rhi uninstall <game> [--purge]           Remove what RHI installed (--purge also deletes ReShade.ini RHI created)
          rhi update [--check]                     Update ReShade, RenoDX addons and Luma mods RHI installed

        <game> is the game's name, a unique part of it, a Steam app id, or the ID 'rhi scan' shows
        ("rhi install 1245620", "rhi install lutris:some-game").

        Install options:
          --luma            Install the game's Luma mod instead of RenoDX
          --reshade-only    Install ReShade only (e.g. you placed the addon yourself)
          --no-shaders      Don't copy ReShade's standard shaders into the game folder
          --api <list>      Override the detected API: dx9, dx11, dx12, opengl ... (comma separated)
          --force           Back up a non-ReShade DLL with the same name as .original and install over it;
                            also allows Vulkan-only games
          --dry-run         Show what would be installed, change nothing

        General options:
          --library <dir>   Extra Steam library folder to scan (repeatable; also RHI_STEAM_LIBRARIES=a:b)
          --steam-dir <dir> Steam install folder (default: ~/.local/share/Steam, ~/.steam, Flatpak)
          --wiki            Read RenoDX mods from the wiki instead of RHI's database
          --verbose, -v     Print RHI's log lines to stderr
          GITHUB_TOKEN      Optional, raises GitHub's API limit

        Files: ~/.local/share/RHI (downloads, records, logs), same layout as %LocalAppData%\RHI on Windows.
        """;

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return 0;
        }
        if (args[0] is "--version")
        {
            Console.WriteLine($"rhi {typeof(Program).Assembly.GetName().Version}");
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        CliOptions o;
        try { o = ParseOptions(args.Skip(1).ToArray()); }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"rhi: {ex.Message}");
            return 2;
        }

        CrashReporter.EchoToConsole = o.Verbose;
        CrashReporter.VerboseLogging = o.Verbose;
        CrashReporter.Log($"[Program] rhi {string.Join(' ', args)}");

        var defaultLibs = new List<string>(o.Libraries);
        if (o.Libraries.Count == 0 && Directory.Exists("/mnt/Games")) defaultLibs.Add("/mnt/Games");
        var scanner = SteamLibraryScanner.ForCurrentUser(defaultLibs, o.SteamDir);
        if (scanner.SteamRoots.Count == 0 && scanner.ExtraLibraries.Count == 0)
            Console.Error.WriteLine("rhi: no Steam installation found (use --steam-dir or --library); only Lutris and Faugus games will be listed.");

        using var ctx = new RhiContext(scanner);
        try
        {
            return command switch
            {
                "scan" or "list" => await Commands.ScanAsync(ctx, o),
                "info" => await Commands.InfoAsync(ctx, o),
                "install" => await Commands.InstallAsync(ctx, o),
                "uninstall" or "remove" => await Commands.UninstallAsync(ctx, o),
                "update" => await Commands.UpdateAsync(ctx, o),
                _ => UnknownCommand(command),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
                                       or InvalidOperationException or TaskCanceledException)
        {
            CrashReporter.Log($"[Program] {command} failed — {ex}");
            Console.Error.WriteLine($"rhi: {ex.Message}");
            Console.Error.WriteLine($"     log: {CrashReporter.LogPath}");
            return 1;
        }
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"rhi: unknown command '{command}'. Try 'rhi --help'.");
        return 2;
    }

    internal static CliOptions ParseOptions(string[] args)
    {
        var o = new CliOptions();
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string Next()
            {
                if (i + 1 >= args.Length) throw new ArgumentException($"{a} needs a value");
                return args[++i];
            }
            switch (a)
            {
                case "--library": o.Libraries.Add(Next()); break;
                case "--steam-dir": o.SteamDir = Next(); break;
                case "--api": o.Api = Next(); break;
                case "--verbose": case "-v": o.Verbose = true; break;
                case "--json": o.Json = true; break;
                case "--all": o.All = true; break;
                case "--luma": o.Luma = true; break;
                case "--reshade-only": o.ReShadeOnly = true; break;
                case "--force": o.Force = true; break;
                case "--dry-run": case "-n": o.DryRun = true; break;
                case "--purge": o.Purge = true; break;
                case "--check": o.CheckOnly = true; break;
                case "--wiki": o.UseWiki = true; break;
                case "--no-shaders": o.NoShaders = true; break;
                default:
                    if (a.StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"unknown option {a}");
                    o.Positional.Add(a);
                    break;
            }
        }
        if (o.Luma && o.ReShadeOnly) throw new ArgumentException("--luma and --reshade-only can't be combined");
        if (o.Api != null) o.Api = NormalizeApiList(o.Api);
        return o;
    }

    /// <summary>"d3d11,directx12,gl" → "DX11,DX12,OpenGL" (the tags GraphicsApiDetector.ParseApiStrings reads, as in the manifest).</summary>
    internal static string NormalizeApiList(string list) =>
        string.Join(',', list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(a =>
            a.ToLowerInvariant() switch
            {
                "dx8" or "d3d8" or "directx8" => "DX8",
                "dx9" or "d3d9" or "directx9" => "DX9",
                "dx10" or "d3d10" or "directx10" => "DX10",
                "dx11" or "d3d11" or "directx11" => "DX11",
                "dx12" or "d3d12" or "directx12" => "DX12",
                "vk" or "vulkan" => "Vulkan",
                "gl" or "opengl" => "OpenGL",
                _ => a,
            }));
}
