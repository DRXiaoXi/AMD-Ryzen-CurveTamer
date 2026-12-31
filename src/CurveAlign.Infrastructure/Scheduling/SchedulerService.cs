// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using CurveAlign.Core.Configuration;

namespace CurveAlign.Infrastructure.Scheduling;

public sealed class SchedulerService : IDisposable
{
    private readonly Lock _gate = new();
    private readonly Scheduler _scheduler;
    private SchedulerSettings _settings = new();
    private SchedulerTopology? _topology;
    private Timer? _timer;
    private bool _disposed;
    private readonly long _origin = Stopwatch.GetTimestamp();
    public event Action<ScheduleView>? Updated;
    // The tray needs only activation changes, not window titles or executable paths.
    public event Action<bool>? ActivityChanged;
    public bool Active { get; private set; }

    private void SetActive(bool active)
    {
        if (Active == active)
            return;
        Active = active;
        ActivityChanged?.Invoke(active);
    }

    internal SchedulerService(ISchedulePort port, ISchedulePower power) => _scheduler = new(port, power);

    public static SchedulerService Windows() => new(new WindowsProcesses(), PowerGuard.Windows());
    public static void RecoverPower() => PowerGuard.Windows().Restore();

    public bool Configure(SchedulerSettings settings, SchedulerTopology? topology)
    {
        lock (_gate)
        {
            if (_disposed)
                return false;
            _settings = settings;
            _topology = topology;
            if (!settings.Enabled || settings.Rules.Count == 0 || topology is null)
            {
                _timer?.Dispose();
                _timer = null;
                SetActive(false);
                return _scheduler.Stop();
            }
            _timer ??= new Timer(Poll);
            _timer.Change(0, Timeout.Infinite);
            return true;
        }
    }

    private void Poll(object? state)
    {
        lock (_gate)
        {
            if (_timer is null || _disposed)
                return;
            try { Refresh(); }
            catch (Exception ex) { SchedulerLog.Write(ex); }
            finally { _timer?.Change(2000, Timeout.Infinite); }
        }
    }

    public void Refresh()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            var listeners = Updated;
            var view = _scheduler.Tick(_settings, _topology, Stopwatch.GetElapsedTime(_origin), listeners != null);
            SetActive(view.Active);
            listeners?.Invoke(view);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            if (!_scheduler.Stop())
                SchedulerLog.Write(new InvalidOperationException("Some CCD settings could not be restored."));
            Updated = null;
            ActivityChanged = null;
        }
    }
}
