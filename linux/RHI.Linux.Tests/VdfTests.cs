using RhiLinux.Steam;
using Xunit;

namespace RhiLinux.Tests;

public class VdfTests
{
    [Fact]
    public void Parses_nested_objects_case_insensitively()
    {
        var root = Vdf.Parse("""
            "AppState"
            {
                "appid"     "1245620"
                "name"      "ELDEN RING"
                "installdir"    "ELDEN RING"
                "UserConfig"
                {
                    "language"  "english"
                }
            }
            """);
        Assert.Equal("1245620", root["appstate"]?.GetString("APPID"));
        Assert.Equal("english", root.At("AppState", "UserConfig", "language")?.Value);
    }

    [Fact]
    public void Handles_escapes_comments_and_conditionals()
    {
        var root = Vdf.Parse("""
            // comment line
            "Root"
            {
                "path"  "C:\\Games\\Steam"   [$WIN32]
                "quote" "say \"hi\""
                bare    value
            }
            """);
        var r = root["Root"]!;
        Assert.Equal(@"C:\Games\Steam", r.GetString("path"));
        Assert.Equal("say \"hi\"", r.GetString("quote"));
        Assert.Equal("value", r.GetString("bare"));
    }

    [Fact]
    public void Keeps_key_order()
    {
        var root = Vdf.Parse("\"a\" { \"z\" \"1\" \"b\" \"2\" \"m\" \"3\" }");
        Assert.Equal(new[] { "z", "b", "m" }, root["a"]!.Keys);
    }
}
