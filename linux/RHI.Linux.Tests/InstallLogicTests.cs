using System.IO.Compression;
using System.Text;
using RenoDXCommander.Models;
using RenoDXCommander.Services;
using RhiLinux.Install;
using Xunit;

namespace RhiLinux.Tests;

public class ProtonLaunchTests
{
    [Theory]
    [InlineData("dxgi.dll", GraphicsApiType.DirectX12)]
    [InlineData("dxgi.dll", GraphicsApiType.DirectX11, GraphicsApiType.DirectX9)] // DX11 wins over a legacy d3d9 import
    [InlineData("d3d9.dll", GraphicsApiType.DirectX9)]
    [InlineData("d3d8.dll", GraphicsApiType.DirectX8)]
    [InlineData("opengl32.dll", GraphicsApiType.OpenGL)]
    [InlineData("d3d9.dll", GraphicsApiType.DirectX9, GraphicsApiType.OpenGL)]
    [InlineData("dxgi.dll", GraphicsApiType.DirectX10)]
    [InlineData("dxgi.dll")]
    public void ReShade_dll_name_follows_the_api(string expected, params GraphicsApiType[] apis)
    {
        Assert.Equal(expected, ProtonLaunch.ReShadeDllName(new HashSet<GraphicsApiType>(apis)));
    }

    [Fact]
    public void Vulkan_only_is_detected()
    {
        Assert.True(ProtonLaunch.IsVulkanOnly(new HashSet<GraphicsApiType> { GraphicsApiType.Vulkan }));
        Assert.False(ProtonLaunch.IsVulkanOnly(new HashSet<GraphicsApiType> { GraphicsApiType.Vulkan, GraphicsApiType.DirectX12 }));
        Assert.False(ProtonLaunch.IsVulkanOnly(new HashSet<GraphicsApiType> { GraphicsApiType.DirectX11 }));
    }

    [Fact]
    public void Launch_option_uses_native_then_builtin()
    {
        Assert.Equal("WINEDLLOVERRIDES=\"dxgi=n,b\" %command%", ProtonLaunch.LaunchOption(new[] { "dxgi.dll" }));
        Assert.Equal("d3d9=n,b;dxgi=n,b", ProtonLaunch.DllOverrides(new[] { "DXGI.dll", "d3d9.dll", "dxgi.dll" }));
    }
}

public class SentinelTests
{
    [Fact]
    public void Zero_byte_sentinel_deletes_rhis_file()
    {
        using var t = new TempDir();
        var dll = t.File("dxgi.dll", "reshade");
        File.WriteAllBytes(dll + ".original", Array.Empty<byte>());

        AuxInstallService.SentinelRestore(dll);

        Assert.False(File.Exists(dll));
        Assert.False(File.Exists(dll + ".original"));
    }

    [Fact]
    public void Real_backup_is_restored()
    {
        using var t = new TempDir();
        var dll = t.File("dxgi.dll", "reshade");
        File.WriteAllText(dll + ".original", "games own dxgi");

        AuxInstallService.SentinelRestore(dll);

        Assert.Equal("games own dxgi", File.ReadAllText(dll));
        Assert.False(File.Exists(dll + ".original"));
    }

    [Fact]
    public void No_sentinel_leaves_the_file_alone()
    {
        using var t = new TempDir();
        var dll = t.File("dxgi.dll", "someone else's");
        AuxInstallService.SentinelRestore(dll);
        Assert.True(File.Exists(dll));
    }
}

public class VersionTests
{
    [Theory]
    [InlineData("0.2026.0325.2215", "renodx-x.addon64", "26.0325.2215")]
    [InlineData("6.7.3", "dxgi.dll", "6.7.3")]
    [InlineData("6.7.3.1234", "ReShade64.dll", "6.7.3")]
    [InlineData("6.8.0 UNOFFICIAL", "dxgi.dll", "6.8.0 Nightly")]
    public void Formats_like_rhi(string raw, string file, string expected)
    {
        Assert.Equal(expected, AuxInstallService.FormatVersion(raw, file));
    }

    [Fact]
    public void Reads_string_value_from_version_block()
    {
        // Minimal StringFileInfo-like layout: key, null, padding to 4 bytes, value
        var ms = new MemoryStream();
        void W(string s) { var b = Encoding.Unicode.GetBytes(s + "\0"); ms.Write(b); while (ms.Length % 4 != 0) ms.WriteByte(0); }
        ms.Write(new byte[6]); W("CompanyName"); W("crosire");
        ms.Write(new byte[6]); W("ProductVersion"); W("6.7.3");
        Assert.Equal("6.7.3", PeVersionReader.FindStringValue(ms.ToArray(), "ProductVersion"));
        Assert.Null(PeVersionReader.FindStringValue(ms.ToArray(), "FileVersion"));
    }

    [Fact]
    public void Non_pe_file_has_no_version()
    {
        using var t = new TempDir();
        var f = t.File("not-a-dll.dll", "<html>404</html>");
        Assert.Null(PeVersionReader.ReadProductVersion(f));
    }
}

public class AppendedZipTests
{
    [Fact]
    public async Task Reads_zip_appended_to_an_exe()
    {
        using var t = new TempDir();
        var zipBytes = new MemoryStream();
        using (var zip = new ZipArchive(zipBytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            var e = zip.CreateEntry("ReShade64.dll");
            using var s = e.Open();
            s.Write(Encoding.ASCII.GetBytes("fake reshade 64"));
        }
        var exe = Path.Combine(t.Path, "ReShade_Setup_6.7.3_Addon.exe");
        var stub = new byte[4096];
        stub[0] = (byte)'M'; stub[1] = (byte)'Z';
        File.WriteAllBytes(exe, stub.Concat(zipBytes.ToArray()).ToArray());

        var extractor = new LinuxArchiveExtractor();
        Assert.Contains("ReShade64.dll", extractor.ListEntries(exe));

        var outPath = Path.Combine(t.Path, "staged", "ReShade64.dll");
        await extractor.ExtractFileAsync(exe, "ReShade64.dll", outPath);
        Assert.Equal("fake reshade 64", File.ReadAllText(outPath));
    }
}

public class ReShadeIniTests
{
    [Fact]
    public void Existing_ini_in_any_case_is_found_and_kept()
    {
        using var t = new TempDir();
        t.File("reshade.ini", "[GENERAL]\nmine=1\n");
        Assert.NotNull(ReShadeIni.FindGameIni(t.Path));
        Assert.False(ReShadeIni.DeployIfMissing(t.Path));
        Assert.Equal("[GENERAL]\nmine=1\n", File.ReadAllText(Path.Combine(t.Path, "reshade.ini")));
    }

    [Fact]
    public void Built_in_template_disables_the_same_addons_as_rhi()
    {
        Assert.Contains("DisabledAddons=Generic Depth,Effect Runtime Sync", ReShadeIni.BuiltInTemplate);
    }
}

public class OptionTests
{
    [Fact]
    public void Parses_game_words_and_flags()
    {
        var o = Program.ParseOptions(new[] { "Elden", "Ring", "--api", "d3d11,dx12", "--force", "--library", "/mnt/Games" });
        Assert.Equal(new[] { "Elden", "Ring" }, o.Positional);
        Assert.Equal("DX11,DX12", o.Api);
        Assert.True(o.Force);
        Assert.Equal(new[] { "/mnt/Games" }, o.Libraries);
        Assert.Equal(2, GraphicsApiDetector.ParseApiStrings(o.Api).Count);
    }

    [Fact]
    public void Rejects_unknown_options_and_conflicts()
    {
        Assert.Throws<ArgumentException>(() => Program.ParseOptions(new[] { "--nope" }));
        Assert.Throws<ArgumentException>(() => Program.ParseOptions(new[] { "x", "--luma", "--reshade-only" }));
        Assert.Throws<ArgumentException>(() => Program.ParseOptions(new[] { "--api" }));
    }
}
