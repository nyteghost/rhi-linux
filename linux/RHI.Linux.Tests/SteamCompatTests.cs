using RhiLinux.Install;
using RhiLinux.Steam;
using Xunit;

namespace RhiLinux.Tests;

public class SteamCompatTests
{
    private const string Config = """
        "InstallConfigStore"
        {
            "Software"
            {
                "Valve"
                {
                    "Steam"
                    {
                        "CompatToolMapping"
                        {
                            "0"       { "name" "proton_experimental" "config" "" "priority" "75" }
                            "2947440" { "name" "GE-Proton11-12" "config" "" "priority" "250" }
                            "1245620" { "name" "proton-cachyos-11.0-20261015-slr" "config" "" "priority" "250" }
                            "2124490" { "name" "" "config" "" "priority" "250" }
                        }
                    }
                }
            }
        }
        """;

    [Fact]
    public void Per_game_tool_wins_over_the_default()
    {
        var t = SteamCompat.ForApp(Config, 2947440);
        Assert.Equal("GE-Proton11-12", t.Name);
        Assert.True(t.IsGameSetting);
        Assert.Equal(ProtonHdrSupport.HdrBuild, t.Hdr);
        Assert.False(t.NeedsHdrWarning);
        Assert.False(SteamCompat.ForApp(Config, 1245620).NeedsHdrWarning);
    }

    [Fact]
    public void Games_without_an_entry_use_the_global_default()
    {
        var t = SteamCompat.ForApp(Config, 12345);
        Assert.Equal("proton_experimental", t.Name);
        Assert.False(t.IsGameSetting);
        Assert.True(t.NeedsHdrWarning);
        // Empty name = "Default" picked in the dropdown
        Assert.Equal("proton_experimental", SteamCompat.ForApp(Config, 2124490).Name);
    }

    [Fact]
    public void No_mapping_means_steams_default()
    {
        var t = SteamCompat.ForApp("\"InstallConfigStore\" { }", 1);
        Assert.Null(t.Name);
        Assert.Equal(ProtonHdrSupport.SteamDefault, t.Hdr);
        Assert.True(t.NeedsHdrWarning);
    }

    [Theory]
    [InlineData("proton_10", ProtonHdrSupport.ValveBuild)]
    [InlineData("proton_hotfix", ProtonHdrSupport.ValveBuild)]
    [InlineData("GE-Proton11-12-x86_64", ProtonHdrSupport.HdrBuild)]
    [InlineData("Proton-CachyOS Latest", ProtonHdrSupport.HdrBuild)]
    [InlineData("UMU-Proton-10.0-4", ProtonHdrSupport.Unknown)]
    public void Classifies_tools(string name, ProtonHdrSupport expected)
    {
        Assert.Equal(expected, SteamCompat.Classify(name));
    }

    [Fact]
    public void Hdr_launch_option_is_spelled_out()
    {
        Assert.Equal("PROTON_ENABLE_WAYLAND=1 PROTON_ENABLE_HDR=1 WINEDLLOVERRIDES=\"dxgi=n,b\" %command%",
            ProtonLaunch.HdrLaunchOption(new[] { "dxgi.dll" }));
    }

    [Fact]
    public void Reads_config_vdf_from_a_steam_root()
    {
        using var t = new TempDir();
        t.File("Steam/config/config.vdf", Config);
        var tool = SteamCompat.ForApp(new[] { System.IO.Path.Combine(t.Path, "Steam") }, 2947440);
        Assert.Equal("GE-Proton11-12", tool?.Name);
        Assert.Null(SteamCompat.ForApp(new[] { t.Path }, 2947440));
    }

    [Theory]
    [InlineData("proton_experimental", "Proton Experimental")]
    [InlineData("proton_10", "Proton 10")]
    [InlineData("proton_hotfix", "Proton Hotfix")]
    [InlineData("GE-Proton10-12", "GE-Proton10-12")]
    public void Valve_tool_names_are_shown_readably(string name, string expected) =>
        Assert.Equal(expected, CompatTool.DisplayName(name));
}
