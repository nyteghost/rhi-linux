// MainViewModel.cs -- game list, selection and the install / remove / update actions.

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RenoDXCommander.Services;
using RhiLinux.Core;
using RhiLinux.Steam;

namespace RhiLinux.Gui.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private RhiContext? _ctx;
    private GameActions? _actions;
    private List<GameItemViewModel> _all = new();

    public ObservableCollection<GameItemViewModel> FilteredGames { get; } = new();
    public ObservableCollection<string> Log { get; } = new();

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _showNative;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private GameItemViewModel? _selectedGame;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isBusy;
    [ObservableProperty] private string _status = "Starting…";
    [ObservableProperty] private bool _forceReplace;
    [ObservableProperty] private bool _purgeIni;
    [ObservableProperty] private bool _installShaders = true;

    public bool IsIdle => !IsBusy;
    public bool HasSelection => SelectedGame != null;

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnShowNativeChanged(bool value) => ApplyFilter();

    public async Task InitializeAsync() => await RefreshAsync();

    // ── Loading ────────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        Status = "Reading Steam libraries and mod lists…";
        var keepKey = SelectedGame?.Key;
        try
        {
            if (_ctx == null)
            {
                var extra = Directory.Exists("/mnt/Games") ? new[] { "/mnt/Games" } : Array.Empty<string>();
                var scanner = SteamLibraryScanner.ForCurrentUser(extra);
                _ctx = new RhiContext(scanner);
                _actions = new GameActions(_ctx);
            }
            var ctx = _ctx;
            var actions = _actions!;

            await ctx.LoadManifestAsync();
            await ctx.LoadModsAsync();
            await ctx.LoadLumaAsync();

            Status = "Checking game folders…";
            var items = await Task.Run(() =>
            {
                var games = ctx.ScanGames();
                return games
                    .AsParallel().WithDegreeOfParallelism(4)
                    .Select(g => new GameItemViewModel(ctx, actions, ctx.SafeAnalyze(g)))
                    .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            });

            _all = items;
            ApplyFilter();
            SelectedGame = FilteredGames.FirstOrDefault(g => g.Key == keepKey) ?? FilteredGames.FirstOrDefault();
            var steam = _all.Count(g => g.HasWindowsExe && g.Info.Game.Source == GameSource.Steam);
            var shortcuts = _all.Count(g => g.HasWindowsExe && g.Info.Game.Source == GameSource.SteamShortcut);
            var lutris = _all.Count(g => g.HasWindowsExe && g.Info.Game.Source == GameSource.Lutris);
            var faugus = _all.Count(g => g.HasWindowsExe && g.Info.Game.Source == GameSource.Faugus);
            Status = $"{steam} Steam · {shortcuts} shortcuts · {lutris} Lutris · {faugus} Faugus · {ctx.AllMods.Count} RenoDX mods ({ctx.ModSource}) · {ctx.LumaMods.Count} Luma mods";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
                                       or InvalidOperationException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Fail("Refresh failed", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyFilter()
    {
        var selected = SelectedGame;
        FilteredGames.Clear();
        foreach (var g in _all)
        {
            if (!ShowNative && !g.HasWindowsExe) continue;
            if (SearchText.Length > 0 && !g.Name.Contains(SearchText, StringComparison.OrdinalIgnoreCase)) continue;
            FilteredGames.Add(g);
        }
        if (selected != null && FilteredGames.Contains(selected)) SelectedGame = selected;
    }

    // ── Actions ────────────────────────────────────────────────────────────────

    [RelayCommand]
    private Task InstallRenoDxAsync() => InstallAsync(InstallKind.RenoDx);

    [RelayCommand]
    private Task InstallLumaAsync() => InstallAsync(InstallKind.Luma);

    [RelayCommand]
    private Task InstallReShadeOnlyAsync() => InstallAsync(InstallKind.ReShadeOnly);

    private async Task InstallAsync(InstallKind kind)
    {
        var game = SelectedGame;
        if (game == null || _actions == null || IsBusy) return;
        IsBusy = true;
        AddLog($"{game.Name}: install {KindLabel(kind)}");
        try
        {
            var plan = _actions.Plan(game.Info, kind, ForceReplace);
            if (!plan.CanInstall)
            {
                Status = plan.Problem!;
                AddLog(plan.Problem!);
                return;
            }
            foreach (var note in plan.Notes) AddLog("Note: " + note);

            var result = await _actions.InstallAsync(plan, ForceReplace, NewProgress(), shaders: InstallShaders);
            foreach (var line in result.Lines) AddLog(line);
            game.RefreshInstalled();
            if (result.Ok)
            {
                Status = game.Info.Game.Source switch
                {
                    GameSource.Lutris => $"Installed in {game.Name}. Add the DLL override in Lutris, then turn HDR on in the game.",
                    GameSource.Faugus => $"Installed in {game.Name}. Add the launch arguments in Faugus, then turn HDR on in the game.",
                    _ => $"Installed in {game.Name}. Copy the launch option into Steam, then turn HDR on in the game.",
                };
                if (result.Launch != null) AddLog($"{result.Launch.Title}: {result.Launch.Value}");
            }
            else
            {
                Status = result.Error ?? "Install failed";
                AddLog(Status);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
                                       or InvalidOperationException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Fail("Install failed", ex);
            game.RefreshInstalled();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Uninstall()
    {
        var game = SelectedGame;
        if (game == null || _actions == null || IsBusy) return;
        IsBusy = true;
        AddLog($"{game.Name}: remove");
        try
        {
            var result = _actions.Uninstall(game.Info, PurgeIni);
            foreach (var line in result.Lines) AddLog(line);
            Status = $"Removed from {game.Name}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Fail("Remove failed", ex);
        }
        finally
        {
            game.RefreshInstalled();
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task UpdateAllAsync()
    {
        if (_actions == null || _ctx == null || IsBusy) return;
        IsBusy = true;
        Status = "Updating ReShade, RenoDX and Luma…";
        AddLog("Update all");
        try
        {
            await _ctx.LoadManifestAsync();
            var result = await _actions.UpdateAllAsync(checkOnly: false, NewProgress());
            foreach (var line in result.Lines) AddLog(line);
            foreach (var g in _all) g.RefreshInstalled();
            Status = result.Ok ? "Everything RHI installed is up to date." : result.Error ?? "Some updates failed";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
                                       or InvalidOperationException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Fail("Update failed", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static string KindLabel(InstallKind kind) => kind switch
    {
        InstallKind.RenoDx => "ReShade + RenoDX",
        InstallKind.Luma => "ReShade + Luma",
        _ => "ReShade",
    };

    /// <summary>Progress from the services, marshalled to the UI thread (Progress&lt;T&gt; posts to the UI context it was made on).</summary>
    private IProgress<(string message, double percent)> NewProgress()
    {
        string last = "";
        return new Progress<(string message, double percent)>(p =>
        {
            Status = p.message;
            var stage = new string(p.message.TakeWhile(c => !char.IsDigit(c)).ToArray()).TrimEnd('.', ' ');
            if (stage == last) return;
            last = stage;
            AddLog("  " + p.message);
        });
    }

    public void AddLog(string line)
    {
        Log.Add($"{DateTime.Now:HH:mm:ss}  {StripEmoji(line)}");
        while (Log.Count > 500) Log.RemoveAt(0);
    }

    /// <summary>RHI's messages carry emoji (✅) that the app font can't draw; drop them.</summary>
    internal static string StripEmoji(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsSurrogate(ch) || ch == '\uFE0F') continue;
            var cat = char.GetUnicodeCategory(ch);
            if (cat == System.Globalization.UnicodeCategory.OtherSymbol) continue;
            sb.Append(ch);
        }
        return System.Text.RegularExpressions.Regex.Replace(sb.ToString(), "  +", " ").TrimEnd();
    }

    private void Fail(string what, Exception ex)
    {
        CrashReporter.Log($"[MainViewModel] {what} — {ex}");
        Status = $"{what}: {ex.Message}";
        AddLog(Status);
        AddLog("Log file: " + CrashReporter.LogPath);
    }

    public void Dispose() => _ctx?.Dispose();
}
