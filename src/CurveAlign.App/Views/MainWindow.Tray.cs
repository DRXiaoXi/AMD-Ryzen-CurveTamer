// SPDX-License-Identifier: GPL-3.0-only
using System.Windows;
using System.Windows.Threading;
using CurveAlign.App.Startup;
using CurveAlign.Core;
using CurveAlign.Infrastructure.Scheduling;

namespace CurveAlign.App.Views;

public partial class MainWindow
{
    private SchedulerTrayIcon? _tray;
    private SchedulerService? _observed;
    private bool _forceExit;
    private bool _traySaving;
    private bool _pausedFromTray;
    private DispatcherTimer? _trayRetry;

    private bool SupportsScheduling => _viewModel.SchedulingTopology != null;

    private bool CanHideInTray => TrayPolicy.ShouldHide(_viewModel.Settings.CcdScheduler,
        SupportsScheduling, _viewModel.IsScreenshotMode, _forceExit);

    internal async Task StartInTrayAsync()
    {
        // Initialize without Show/Hide, so there is no taskbar flash at sign-in.
        await InitializeMainAsync();
        if (_initializationCompleted.Task.IsCompletedSuccessfully && (!CanHideInTray || _tray is null))
            Show();
    }

    private void ActivityChanged(bool active) => Dispatcher.BeginInvoke(SyncTray);

    private void SyncTray()
    {
        if (!TrayPolicy.ShouldShowIcon(_viewModel.IsScreenshotMode, _forceExit))
            return;
        if (_observed is null && _viewModel.Scheduling is { } service)
        {
            _observed = service;
            service.ActivityChanged += ActivityChanged;
        }
        bool hasRules = _viewModel.Settings.CcdScheduler.Rules.Count > 0;
        if (CanHideInTray || !SupportsScheduling || !hasRules)
            _pausedFromTray = false;
        bool iconAvailable = EnsureTray();
        if (!IsVisible && !_closeWhenIdle && _initializationCompleted.Task.IsCompletedSuccessfully &&
            TrayPolicy.ShouldRestore(CanHideInTray, iconAvailable, _pausedFromTray, SupportsScheduling, hasRules))
            RestoreMain();
    }

    private bool EnsureTray()
    {
        try
        {
            _tray ??= new SchedulerTrayIcon(this, TrayLabel, OnTrayCommand, SyncTray);
            string tip = SchedulerTrayIcon.Tooltip(_viewModel.L, SupportsScheduling,
                _viewModel.Settings.CcdScheduler.Enabled, _observed?.Active == true, _pausedFromTray);
            if (_tray.Show(tip, SupportsScheduling))
            {
                _trayRetry?.Stop();
                return true;
            }
            System.Diagnostics.Trace.TraceWarning("Shell_NotifyIconW could not register the tray icon.");
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        _tray?.Dispose();
        _tray = null;
        // Explorer may not be ready at sign-in. Never hide behind a missing icon.
        if (_trayRetry is null)
        {
            _trayRetry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _trayRetry.Tick += (_, _) => SyncTray();
        }
        _trayRetry.Start();
        return false;
    }

    private string TrayLabel(TrayCommand command) => _viewModel.L[command switch
    {
        TrayCommand.Open => "tray_open",
        TrayCommand.Scheduler => "tray_scheduler",
        TrayCommand.Toggle => _viewModel.Settings.CcdScheduler.Enabled ? "tray_pause" : "tray_resume",
        _ => "tray_exit"
    }];

    private void RestoreMain()
    {
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        OwnedWindows.OfType<Window>().LastOrDefault(w => w.IsVisible)?.Activate();
    }

    private async void OnTrayCommand(TrayCommand command)
    {
        if (_forceExit || _traySaving || _viewModel.IsScreenshotMode ||
            !SchedulerTrayIcon.IsAvailable(command, SupportsScheduling))
            return;
        var scheduler = OwnedWindows.OfType<CcdSchedulerWindow>().FirstOrDefault(w => w.IsVisible);
        if (scheduler?.Saving == true)
            return;
        if (command == TrayCommand.Toggle && scheduler != null && _viewModel.IsIdle)
        {
            _pausedFromTray = _viewModel.Settings.CcdScheduler.Enabled;
            await scheduler.ToggleFromTrayAsync();
            _pausedFromTray = !_viewModel.Settings.CcdScheduler.Enabled;
            return;
        }
        if (command == TrayCommand.Exit)
        {
            _forceExit = true;
            // Keep the normal cancellation and hardware restoration path while busy.
            if (!_viewModel.IsIdle)
                RestoreMain();
            Close();
            return;
        }
        if (command == TrayCommand.Open || !_viewModel.IsIdle ||
            OwnedWindows.OfType<Window>().Any(w => w.IsVisible))
        {
            RestoreMain();
            return;
        }
        if (command == TrayCommand.Scheduler)
        {
            RestoreMain();
            new CcdSchedulerWindow(_viewModel) { Owner = this }.ShowDialog();
            return;
        }
        _traySaving = true;
        IsEnabled = false;
        var settings = _viewModel.Settings.CcdScheduler;
        _pausedFromTray = settings.Enabled;
        try
        {
            if (!await _viewModel.SaveSchedulerAsync(settings with { Enabled = !settings.Enabled }))
            {
                RestoreMain();
                await ShowErrorAsync(_viewModel.L["sched_pending"], ProductInfo.DisplayName);
            }
        }
        catch (Exception)
        {
            _pausedFromTray = !settings.Enabled;
            SyncTray();
            RestoreMain();
            await ShowErrorAsync(_viewModel.L["sched_saveError"], ProductInfo.DisplayName);
        }
        finally { IsEnabled = true; _traySaving = false; }
    }

    internal void ShutdownScheduling()
    {
        _forceExit = true;
        _trayRetry?.Stop();
        _viewModel.SchedulingChanged -= SyncTray;
        if (_observed != null)
            _observed.ActivityChanged -= ActivityChanged;
        try { _viewModel.Scheduling?.Dispose(); }
        finally
        {
            _tray?.Dispose();
            _tray = null;
        }
    }
}
