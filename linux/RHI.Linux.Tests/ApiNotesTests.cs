using RenoDXCommander.Models;
using RhiLinux.Core;
using RhiLinux.Install;
using RhiLinux.Steam;
using Xunit;

namespace RhiLinux.Tests;

public class ApiNotesTests
{
    private static GameInfo Info(params GraphicsApiType[] apis) => new(
        new LibraryGame(2694490, "Path of Exile 2", "Path of Exile 2", "/lib", "/lib/common/Path of Exile 2"),
        "/lib/common/Path of Exile 2", EngineType.Unknown, "/lib/common/Path of Exile 2/PathOfExileSteam.exe", false,
        new HashSet<GraphicsApiType>(apis), apis.FirstOrDefault());

    [Fact]
    public void Dx11_only_mod_on_a_game_that_also_runs_DX12_gets_a_note()
    {
        var note = GameActions.ApiOnlyNote(
            Info(GraphicsApiType.DirectX11, GraphicsApiType.DirectX12, GraphicsApiType.Vulkan),
            new GameMod { Name = "Path of Exile 2 DX11 Only" });

        Assert.NotNull(note);
        Assert.Contains("only works with DirectX 11", note);
        Assert.Contains("DirectX 12 / Vulkan", note);
    }

    [Theory]
    [InlineData("Some Game")]
    [InlineData("Game DX11 Edition")]
    public void Mods_without_an_only_marker_get_no_note(string name) =>
        Assert.Null(GameActions.ApiOnlyNote(Info(GraphicsApiType.DirectX11, GraphicsApiType.DirectX12), new GameMod { Name = name }));

    [Fact]
    public void No_note_when_the_game_only_has_that_api()
    {
        Assert.Null(GameActions.ApiOnlyNote(Info(GraphicsApiType.DirectX11), new GameMod { Name = "Game (DX11-only)" }));
        Assert.Null(GameActions.ApiOnlyNote(Info(GraphicsApiType.DirectX11), null));
    }

    [Theory]
    [InlineData("dxgi.dll", true)]
    [InlineData("d3d9.dll", true)]
    [InlineData("D3D8.DLL", true)]
    [InlineData("opengl32.dll", false)]
    public void Proton_loads_its_dxvk_names_without_an_override(string dll, bool expected) =>
        Assert.Equal(expected, ProtonLaunch.LoadsWithoutOverride(dll));

    [Fact]
    public void Steam_launch_help_says_how_to_turn_ReShade_off_but_Lutris_does_not()
    {
        var steam = new LibraryGame(1, "G", "G", "/l", "/l/G");
        Assert.Contains("remove it with RHI", GameActions.LaunchSetupFor(steam, "dxgi.dll").Help);
        Assert.DoesNotContain("remove it with RHI", GameActions.LaunchSetupFor(steam, "opengl32.dll").Help);
        var lutris = steam with { Source = GameSource.Lutris, LutrisSlug = "g" };
        Assert.DoesNotContain("remove it with RHI", GameActions.LaunchSetupFor(lutris, "dxgi.dll").Help);
    }

    [Fact]
    public void After_uninstall_the_override_is_called_harmless()
    {
        Assert.Contains("WINEDLLOVERRIDES launch option is harmless", GameActions.AfterUninstallNote(new LibraryGame(1, "G", "G", "/l", "/l/G")));
        Assert.Contains("DLL override is harmless",
            GameActions.AfterUninstallNote(new LibraryGame(0, "G", "G", "/l", "/l/G") { Source = GameSource.Lutris }));
    }
}
