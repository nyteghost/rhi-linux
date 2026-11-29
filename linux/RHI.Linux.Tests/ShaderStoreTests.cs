using RhiLinux.Install;
using Xunit;

namespace RhiLinux.Tests;

public class ShaderStoreTests
{
    private static string Staged(TempDir t, params string[] files)
    {
        ShaderStore.StagingRoot = System.IO.Path.Combine(t.Path, "staging");
        foreach (var f in files) t.File(System.IO.Path.Combine("staging", ShaderStore.FolderName, f), "x");
        return ShaderStore.StagedDir;
    }

    [Fact]
    public void Deploys_into_a_game_without_shaders_and_lists_what_it_copied()
    {
        using var t = new TempDir();
        Staged(t, "Shaders/Tonemap.fx", "Shaders/ReShade.fxh", "Textures/LUT.png");
        var game = t.Sub("game");

        Assert.True(ShaderStore.IsStaged);
        Assert.Equal(ShaderDeployResult.Installed, ShaderStore.Deploy(game));

        Assert.True(File.Exists(System.IO.Path.Combine(game, "reshade-shaders", "Shaders", "Tonemap.fx")));
        Assert.True(File.Exists(System.IO.Path.Combine(game, "reshade-shaders", "Textures", "LUT.png")));
        Assert.True(ShaderStore.IsRhiManaged(game));
        Assert.Equal(3, File.ReadAllLines(System.IO.Path.Combine(game, "reshade-shaders", ShaderStore.MarkerName)).Length);
    }

    [Fact]
    public void A_reshade_shaders_folder_RHI_did_not_make_is_left_alone()
    {
        using var t = new TempDir();
        Staged(t, "Shaders/Tonemap.fx");
        var mine = t.File("game/reshade-shaders/Shaders/Tonemap.fx", "my edit");
        var game = System.IO.Path.Combine(t.Path, "game");

        Assert.Equal(ShaderDeployResult.UserFolder, ShaderStore.Deploy(game));
        Assert.Equal("my edit", File.ReadAllText(mine));
        Assert.False(ShaderStore.IsRhiManaged(game));
        Assert.False(ShaderStore.Remove(game));
        Assert.True(File.Exists(mine));
    }

    [Fact]
    public void Remove_keeps_shaders_the_user_added()
    {
        using var t = new TempDir();
        Staged(t, "Shaders/Tonemap.fx", "Textures/LUT.png");
        var game = t.Sub("game");
        ShaderStore.Deploy(game);
        var added = t.File("game/reshade-shaders/Shaders/Mine.fx", "mine");

        Assert.True(ShaderStore.Remove(game));

        Assert.True(File.Exists(added));
        Assert.False(File.Exists(System.IO.Path.Combine(game, "reshade-shaders", "Shaders", "Tonemap.fx")));
        Assert.False(Directory.Exists(System.IO.Path.Combine(game, "reshade-shaders", "Textures")));
        Assert.False(File.Exists(System.IO.Path.Combine(game, "reshade-shaders", ShaderStore.MarkerName)));
    }

    [Fact]
    public void Redeploy_removes_files_the_pack_dropped_and_keeps_the_users()
    {
        using var t = new TempDir();
        var staged = Staged(t, "Shaders/Old.fx", "Shaders/Keep.fx");
        var game = t.Sub("game");
        ShaderStore.Deploy(game);
        var added = t.File("game/reshade-shaders/Shaders/Mine.fx", "mine");

        File.Delete(System.IO.Path.Combine(staged, "Shaders", "Old.fx"));
        t.File("staging/reshade-shaders/Shaders/New.fx", "x");
        ShaderStore.Deploy(game);

        var dir = System.IO.Path.Combine(game, "reshade-shaders", "Shaders");
        Assert.False(File.Exists(System.IO.Path.Combine(dir, "Old.fx")));
        Assert.True(File.Exists(System.IO.Path.Combine(dir, "New.fx")));
        Assert.True(File.Exists(System.IO.Path.Combine(dir, "Keep.fx")));
        Assert.Equal("mine", File.ReadAllText(added));
    }
}
