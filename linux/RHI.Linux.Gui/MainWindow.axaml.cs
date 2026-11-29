using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RenoDXCommander.Services;
using RhiLinux.Gui.ViewModels;

namespace RhiLinux.Gui;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        // Keep the log on its newest line
        _vm.Log.CollectionChanged += (_, _) =>
            Dispatcher.UIThread.Post(() => LogScroll.ScrollToEnd(), DispatcherPriority.Background);
        Opened += OnOpened;
        Closed += (_, _) =>
        {
            _vm.Dispose();
            // Leave before Avalonia's shutdown: closing its D-Bus connection afterwards posts to the stopped
            // UI thread, which throws TaskCanceledException on a thread-pool thread and crashes the exit.
            Environment.Exit(0);
        };
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        try { await _vm.InitializeAsync(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException)
        {
            CrashReporter.Log($"[MainWindow.OnOpened] {ex}");
            _vm.Status = "Startup failed: " + ex.Message;
        }
    }

    private async void CopyLaunchOption_Click(object? sender, RoutedEventArgs e)
    {
        var option = _vm.SelectedGame?.LaunchOption;
        if (option == null || Clipboard == null) return;
        try
        {
            await Clipboard.SetTextAsync(option);
            _vm.Status = "Launch option copied. Paste it into the game's Properties > General > Launch Options in Steam.";
        }
        catch (InvalidOperationException ex)
        {
            CrashReporter.Log($"[MainWindow.CopyLaunchOption_Click] {ex.Message}");
            _vm.Status = "Couldn't copy to the clipboard. Select the text and copy it by hand.";
        }
    }
}
