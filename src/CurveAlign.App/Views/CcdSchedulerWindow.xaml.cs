// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using CurveAlign.App.Presentation;
using CurveAlign.App.Startup;
using CurveAlign.Core.Configuration;
using CurveAlign.Infrastructure.Scheduling;
using Microsoft.Win32;

namespace CurveAlign.App.Views;

public partial class CcdSchedulerWindow : SmoothWindow
{
    private readonly MainViewModel _owner;
    private readonly Localizer _l;
    private readonly SchedulerTopology? _topology;
    // Apply a complete snapshot before notifying the sorted, filtered view.
    private readonly List<Row> _rows = [];
    private readonly ICollectionView _view;
    private string _query = "";
    private readonly string[] _roles;
    private readonly string[] _modes;
    private SchedulerSettings _settings;
    private bool _loading = true;
    private bool _saving;
    private readonly ITrayTask? _task;
    private bool _checkingTask;

    internal CcdSchedulerWindow(MainViewModel owner, ITrayTask? task = null)
    {
        _owner = owner;
        _l = owner.L;
        _roles = [_l["sched_default"], _l["sched_game"], _l["sched_launcher"]];
        _modes = [_l["sched_follow"], _l["sched_hard"], _l["sched_soft"]];
        _settings = owner.Settings.CcdScheduler;
        _topology = owner.SchedulingTopology;
        if (owner.IsScreenshotMode)
        {
            _topology = new(new(0xffff, 8, 96, new(1085000, 8.5)), new(0xffff0000, 8, 32, new(1075000, 6.25)));
            _settings = new() { Enabled = true, Rules = [new("DeltaForceClient-Win64-Shipping.exe", ScheduleRole.Game, GameLockMode.Soft),
                new("GameHub.exe", ScheduleRole.Launcher)] };
        }
        InitializeComponent();
        WindowLayout.Fit(this, Width, Height, MinWidth, MinHeight);
        DataContext = _l;
        Choice.ItemsSource = new[] { _l["sched_automatic"], "CCD 0", "CCD 1" };
        Mode.ItemsSource = new[] { _l["sched_hard"], _l["sched_soft"] };
        string[] headers = [_l["sched_role"], _l["sched_mode"], _l["sched_process"], "PID", _l["sched_window"],
            _l["sched_state"], _l["sched_path"]];
        for (int i = 0; i < headers.Length; i++)
            Processes.Columns[i].Header = headers[i];
        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = item => Matches((Row)item);
        Processes.ItemsSource = _view;
        RefreshProcesses();
        RenderControls();
        if (owner.IsScreenshotMode)
        {
            ShowExample();
            SetStartupStatus(TrayTaskStatus.Missing);
        }
        else
        {
            _task = task ?? new CcdTrayTask();
            Activated += async (_, _) => await CheckStartupAsync();
            if (owner.Scheduling is { } service)
            {
                service.Updated += Receive;
                Closed += (_, _) => service.Updated -= Receive;
                Loaded += async (_, _) => await RefreshAsync();
            }
        }
        Closing += (_, e) => e.Cancel = _saving;
    }

    private void SetStartupStatus(TrayTaskStatus status)
    {
        RemoveTrayTask.Visibility = status == TrayTaskStatus.Conflict ? Visibility.Visible : Visibility.Collapsed;
        StartupCheck.IsChecked = status == TrayTaskStatus.Enabled;
        StartupCheck.IsEnabled = CcdTrayTask.CanToggle(status);
        StartupBadge.Visibility = Visibility.Visible;
        StartupBadge.Style = (Style)FindResource(status switch
        {
            TrayTaskStatus.Enabled => "RegisteredBadge",
            TrayTaskStatus.Conflict or TrayTaskStatus.Error => "AlertBadge",
            _ => "NeutralBadge"
        });
        StartupStatus.Text = _l[status switch
        {
            TrayTaskStatus.Enabled => "tray_enabled",
            TrayTaskStatus.Missing => "tray_missing",
            TrayTaskStatus.Disabled => "tray_disabled",
            TrayTaskStatus.Conflict => "tray_badge_conflict",
            _ => "tray_badge_error"
        }];
        StartupBadge.ToolTip = status switch
        {
            TrayTaskStatus.Conflict => _l["tray_conflict"],
            TrayTaskStatus.Error => _l["tray_error"],
            _ => StartupStatus.Text
        };
    }

    private async Task CheckStartupAsync()
    {
        if (_task is null || _checkingTask || _saving)
            return;
        _checkingTask = true;
        StartupCheck.IsEnabled = false;
        try { SetStartupStatus(await _task.QueryAsync()); }
        catch (Exception) { SetStartupStatus(TrayTaskStatus.Error); }
        finally { _checkingTask = false; }
    }

    private async void RemoveTrayClick(object sender, RoutedEventArgs e)
    {
        if (_task is null || _owner.IsScreenshotMode || _saving || _checkingTask)
            return;
        _saving = true;
        Body.IsEnabled = false;
        try
        {
            if (MessageBox.Show(this, _l.Format("remove_tray_confirm", _task.Name), _l["remove_tray"],
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            var status = await _task.DeleteConflictingAsync();
            SetStartupStatus(status);
            if (status == TrayTaskStatus.Conflict)
                MessageBox.Show(this, _l["remove_task_refused"], _l["remove_tray"],
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            else if (status == TrayTaskStatus.Missing)
                State.Text = _l["old_task_removed"];
        }
        catch (Exception)
        {
            State.Text = _l["tray_failed"];
            try { SetStartupStatus(await _task.QueryAsync()); }
            catch (Exception) { SetStartupStatus(TrayTaskStatus.Error); }
        }
        finally { Body.IsEnabled = true; _saving = false; }
    }

    private async void StartupClick(object sender, RoutedEventArgs e)
    {
        if (_task is null || _owner.IsScreenshotMode || _saving || _checkingTask)
            return;
        _saving = true;
        Body.IsEnabled = false;
        try { SetStartupStatus(await _task.SetEnabledAsync(StartupCheck.IsChecked == true)); }
        catch (Exception)
        {
            State.Text = _l["tray_failed"];
            try { SetStartupStatus(await _task.QueryAsync()); }
            catch (Exception) { SetStartupStatus(TrayTaskStatus.Error); }
        }
        finally { Body.IsEnabled = true; _saving = false; }
    }

    private void RenderControls()
    {
        _loading = true;
        Enable.IsEnabled = Choice.IsEnabled = Mode.IsEnabled = _topology != null;
        Enable.IsChecked = _topology != null && _settings.Enabled;
        Choice.SelectedIndex = (int)_settings.GameCcd;
        Mode.SelectedIndex = (int)_settings.LockMode;
        State.Text = _l[_topology is null ? "sched_unsupported" : !_settings.Enabled ? "sched_disabled"
            : _settings.Rules.Count == 0 ? "sched_empty" : "sched_idle"];
        Cards.Children.Clear();
        if (_topology != null)
        {
            var (game, reason) = _topology.Recommend(_settings.GameCcd);
            for (int i = 0; i < 2; i++)
            {
                var die = _topology.Die(i);
                bool selected = game == i;
                var content = new StackPanel();
                var heading = new DockPanel();
                var tag = new TextBlock
                {
                    Text = selected ? _l.Format("sched_selected", _l[reason]) : _l["sched_other"],
                    FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)FindResource(selected ? "PrimaryBrush" : "MutedBrush")
                };
                DockPanel.SetDock(tag, Dock.Right);
                heading.Children.Add(tag);
                heading.Children.Add(new TextBlock { Text = $"CCD {i}", FontSize = 18, FontWeight = FontWeights.Bold });
                content.Children.Add(heading);
                content.Children.Add(new TextBlock { Text = _l.Format("sched_cores", die.Cores,
                    die.L3Mb?.ToString(System.Globalization.CultureInfo.CurrentCulture) ?? "—"),
                    Margin = new Thickness(0, 5, 0, 3), FontWeight = FontWeights.SemiBold });
                content.Children.Add(new TextBlock { Text = die.Quality is { } q
                    ? _l.Format("sched_quality", q.Microvolts / 1_000_000, q.MeanAbsoluteCo) : _l["sched_missing"],
                    Foreground = (Brush)FindResource("MutedBrush") });
                var card = new Border { Style = (Style)FindResource("PanelBox"), Child = content,
                    Margin = new Thickness(i * 6, 0, (1 - i) * 6, 0) };
                if (selected)
                {
                    card.Background = Brushes.AliceBlue;
                    card.BorderBrush = Brushes.CornflowerBlue;
                }
                Cards.Children.Add(card);
            }
        }
        Rules.Children.Clear();
        if (_settings.Rules.Count == 0)
            Rules.Children.Add(new TextBlock { Text = _l["sched_none"], Foreground = Brushes.SlateGray });
        foreach (var rule in _settings.Rules.OrderBy(r => r.Role))
        {
            var remove = new Button { Content = "×", MinWidth = 24, Height = 24, Padding = new Thickness(2),
                Margin = new Thickness(8, 0, 0, 0), ToolTip = _l["sched_remove"] };
            remove.Click += async (_, _) => await SetRoleAsync(rule.Executable, ScheduleRole.Default);
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            var suffix = rule.Role == ScheduleRole.Game && rule.LockMode is { } mode
                ? "   ·   " + _modes[(int)mode + 1] : "";
            var label = new TextBlock { Text = $"{_roles[(int)rule.Role]}   ·   {Path.GetFileName(rule.Executable)}{suffix}",
                VerticalAlignment = VerticalAlignment.Center, MaxWidth = 480, TextTrimming = TextTrimming.CharacterEllipsis };
            if (rule.Role == ScheduleRole.Game)
            {
                // Rules added from disk are editable before the game is running.
                var menu = new ContextMenu();
                for (int i = 0; i < _modes.Length; i++)
                {
                    GameLockMode? preset = i == 0 ? null : (GameLockMode)(i - 1);
                    var option = new MenuItem { Header = _modes[i], IsChecked = preset == rule.LockMode };
                    option.Click += async (_, _) => await SetModeAsync(rule, preset);
                    menu.Items.Add(option);
                }
                label.Text += "  ▾";
                label.Cursor = System.Windows.Input.Cursors.Hand;
                label.ContextMenu = menu;
                label.MouseLeftButtonUp += (_, _) =>
                {
                    menu.PlacementTarget = label;
                    menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                    menu.IsOpen = true;
                };
            }
            panel.Children.Add(label);
            panel.Children.Add(remove);
            Rules.Children.Add(new Border { Child = panel, ToolTip = rule.Executable, CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 4, 4, 4), Margin = new Thickness(0, 6, 8, 0),
                Background = rule.Role == ScheduleRole.Game ? Brushes.AliceBlue : Brushes.Lavender });
        }
        _loading = false;
    }

    private void Receive(ScheduleView view) => Dispatcher.BeginInvoke(() =>
    {
        if (IsLoaded && !_saving)
            Render(view);
    });

    private void Render(ScheduleView view)
    {
        if (_topology != null && _settings.Enabled && _settings.Rules.Count > 0)
        {
            string status = view.GraceSeconds > 0 ? _l.Format("sched_grace", view.GraceSeconds)
                : _l[view.Active ? "sched_active" : "sched_idle"];
            State.Text = _l.Format("sched_counts", status, view.Locked, view.Isolated);
        }
        if (view.PendingRestore)
            State.Text = _l["sched_pending"];
        int game = _topology?.Recommend(_settings.GameCcd).Index ?? 0;
        var old = _rows.Select((row, index) => (row.Item.Process.Key, index))
            .ToDictionary(pair => pair.Key, pair => pair.index);
        bool changed = false;
        foreach (var item in view.Processes)
        {
            var state = item.State switch
            {
                ScheduleState.Exempt => _l["sched_exempt"],
                ScheduleState.Hard => _l.Format("sched_bound", game),
                ScheduleState.Soft => _l.Format("sched_preferred", game),
                ScheduleState.Fallback => _l.Format("sched_fallback", game),
                ScheduleState.Background => _l.Format("sched_background", 1 - game),
                ScheduleState.Denied => _l["sched_denied"],
                ScheduleState.RestorePending => _l["sched_pending"],
                _ => "—"
            };
            if (old.Remove(item.Process.Key, out int index))
            {
                var row = _rows[index];
                if (row.Item == item && row.Status == state)
                    continue;
                _rows[index] = new(this, item, state);
            }
            else
                _rows.Add(new(this, item, state));
            changed = true;
        }
        if (old.Count != 0)
            _rows.RemoveAll(row => old.ContainsKey(row.Item.Process.Key));
        // Avoid resetting a live row's open combo box on identical polling ticks.
        if (changed || old.Count != 0)
            RefreshProcesses();
    }

    private bool Matches(Row row)
    {
        string q = _query;
        return (OnlyWindows.IsChecked != true || row.Title.Length != 0) &&
            (row.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             row.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
             row.Path.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    private void RefreshProcesses()
    {
        _query = Search.Text.Trim();
        _view.Refresh();
        ProcessCount.Text = _l.Format("sched_processCount", Processes.Items.Count, _rows.Count);
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (!_loading)
            RefreshProcesses();
    }

    private async Task RefreshAsync()
    {
        if (_owner.Scheduling is not { } service)
            return;
        try { await Task.Run(service.Refresh); }
        catch (Exception) { State.Text = _l["sched_readError"]; }
    }

    private async void RefreshClick(object sender, RoutedEventArgs e)
    {
        await Task.WhenAll(RefreshAsync(), CheckStartupAsync());
    }
    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    private async void AddGame(object sender, RoutedEventArgs e) => await AddAsync(ScheduleRole.Game);
    private async void AddLauncher(object sender, RoutedEventArgs e) => await AddAsync(ScheduleRole.Launcher);

    private async Task AddAsync(ScheduleRole role)
    {
        if (_owner.IsScreenshotMode)
            return;
        var dialog = new OpenFileDialog { Filter = _l["sched_files"] + "|*.exe", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true)
            await SetRoleAsync(dialog.FileName, role);
    }

    private Task SetModeAsync(ProcessRule rule, GameLockMode? mode)
    {
        var rules = _settings.Rules.Select(r => r == rule ? r with { LockMode = mode } : r).ToArray();
        return SaveAsync(_settings with { Rules = rules });
    }

    private Task SetRoleAsync(string executable, ScheduleRole role)
    {
        var rules = _settings.Rules.Where(r => !string.Equals(r.Executable, executable,
            StringComparison.OrdinalIgnoreCase)).ToList();
        if (role != ScheduleRole.Default)
            rules.Add(new(executable, role));
        return SaveAsync(_settings with { Rules = rules });
    }

    private async void ControlsChanged(object sender, RoutedEventArgs e)
    {
        if (!_loading)
            await SaveAsync(_settings with { Enabled = Enable.IsChecked == true,
                GameCcd = (GameCcdChoice)Choice.SelectedIndex, LockMode = (GameLockMode)Mode.SelectedIndex });
    }

    internal bool Saving => _saving;

    internal Task ToggleFromTrayAsync() => SaveAsync(_settings with { Enabled = !_settings.Enabled });

    private async Task SaveAsync(SchedulerSettings next)
    {
        if (_saving || _owner.IsScreenshotMode)
            return;
        _saving = true;
        Body.IsEnabled = false;
        try
        {
            bool restored = await _owner.SaveSchedulerAsync(next);
            _settings = next;
            RenderControls();
            if (!restored)
                State.Text = _l["sched_pending"];
        }
        catch (Exception)
        {
            RenderControls();
            State.Text = _l["sched_saveError"];
        }
        finally { Body.IsEnabled = true; _saving = false; }
        await RefreshAsync();
    }

    private sealed class Row(CcdSchedulerWindow window, ProcessDisplay item, string status)
    {
        public ProcessDisplay Item => item;
        public string Name => item.Process.Name;
        public int Pid => item.Process.Key.Pid;
        public string Title => item.Process.Title;
        public string Path => item.Process.Path;
        public string Status => status;
        public bool Editable => !item.Process.Exempt;
        public string[] Choices => window._roles;
        public string RoleText => Choices[(int)item.Role];
        public string[] Modes => window._modes;
        public Visibility ModeVisibility => item.Role == ScheduleRole.Game ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FixedVisibility => item.Role == ScheduleRole.Game ? Visibility.Collapsed : Visibility.Visible;
        public string ModeText => item.Role switch
        {
            ScheduleRole.Game => Modes[ModeIndex],
            ScheduleRole.Launcher => window._l["sched_fixed"],
            _ => "—"
        };
        public int ModeIndex
        {
            get => item.LockMode is { } mode ? (int)mode + 1 : 0;
            set
            {
                if (item.Role != ScheduleRole.Game || value is < 0 or > 2 || value == ModeIndex ||
                    item.Process.MatchingRule(window._settings) is not { } rule)
                    return;
                GameLockMode? mode = value == 0 ? null : (GameLockMode)(value - 1);
                _ = window.SetModeAsync(rule, mode);
            }
        }
        public int RoleIndex
        {
            get => (int)item.Role;
            set
            {
                if (value >= 0 && value != (int)item.Role && Editable)
                {
                    string key = item.Process.MatchingRule(window._settings)?.Executable ?? item.Process.Executable;
                    _ = window.SetRoleAsync(key, (ScheduleRole)value);
                }
            }
        }
    }

    internal void PreviewTrayStatus(TrayTaskStatus status)
    {
        if (!_owner.IsScreenshotMode)
            throw new InvalidOperationException("Screenshot mode is required.");
        SetStartupStatus(status);
        UpdateLayout();
    }

    internal void VerifyFiltersForScreenshot()
    {
        if (!_owner.IsScreenshotMode)
            throw new InvalidOperationException("Screenshot mode is required.");

        void Check(int visible)
        {
            if (Processes.Items.Count != visible || ProcessCount.Text != _l.Format("sched_processCount", visible, 238))
                throw new InvalidOperationException("Unexpected CCD process filter or count.");
        }

        Check(6);
        OnlyWindows.IsChecked = false;
        Check(238);
        Search.Text = " SVCHOST.exe ";
        Check(32);
        OnlyWindows.IsChecked = true;
        Check(0);
        Search.Text = "Game Hub";
        Check(1);
        Search.Text = "";
        Check(6);
    }

    private void ShowExample()
    {
        static ProcessDisplay Sample(int id, string name, string title, ScheduleRole role, ScheduleState state) =>
            new(new(new(id, DateTime.UnixEpoch), name + ".exe", $@"C:\Apps\{name}\{name}.exe", title), role, state,
                role == ScheduleRole.Game ? GameLockMode.Soft : null);
        Render(new([
            Sample(12560, "Arena", "Arena", ScheduleRole.Game, ScheduleState.Soft),
            Sample(9216, "GameHub", "Game Hub", ScheduleRole.Launcher, ScheduleState.Hard),
            Sample(17520, "Browser", "Browser", ScheduleRole.Default, ScheduleState.Background),
            Sample(4108, "Chat", "Chat", ScheduleRole.Default, ScheduleState.Background),
            Sample(5240, "Studio", "Studio", ScheduleRole.Default, ScheduleState.Background),
            Sample(7012, "Notes", "Notes", ScheduleRole.Default, ScheduleState.Background),
            .. Enumerable.Range(0, 232).Select(i => Sample(30000 + i, i < 32 ? "svchost" : "Worker" + i,
                "", ScheduleRole.Default, ScheduleState.None))
        ], true, 0, 2, 4, false));
    }
}
