// Program.cs -- RHI for Linux desktop app.

using Avalonia;

namespace RhiLinux.Gui;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var code = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        // Exit straight away: a D-Bus disconnect arriving after the UI thread has stopped otherwise throws
        // TaskCanceledException on a thread-pool thread and crashes the closing app.
        Environment.Exit(code);
        return code;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // No global menu or file picker in this app, so no D-Bus connection for them
            .With(new X11PlatformOptions { UseDBusMenu = false, UseDBusFilePicker = false })
            .WithInterFont()
            .LogToTrace();
}
