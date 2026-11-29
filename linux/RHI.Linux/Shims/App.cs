// App.cs (Linux shim) -- ReShadeUpdateService resolves IUpdateLogService through App.Services.
// The CLI builds a small ServiceCollection at startup and puts it here.

namespace RenoDXCommander;

public static class App
{
    public static IServiceProvider Services { get; set; } = null!;
}
