// SPDX-License-Identifier: GPL-3.0-only
using CurveAlign.Core.Configuration;
using CurveAlign.Infrastructure.Scheduling;

namespace CurveAlign.App.Presentation;

public sealed partial class MainViewModel
{
    internal SchedulerService? Scheduling { get; private set; }
    internal SchedulerTopology? SchedulingTopology { get; private set; }

    internal event Action? SchedulingChanged;

    private void UpdateSchedulingTopology()
    {
        if (IsScreenshotMode)
            return;
        Scheduling ??= SchedulerService.Windows();
        SchedulingTopology = null;
        try
        {
            if (_automaticCalculationTopologyError is null && _topology is not null && _smuCoreTopology is not null &&
                _hardwareCcdTopology is { CcdCount: 2 } && _hardwareCpu is not null && _system is not null)
                SchedulingTopology = SchedulerTopology.Detect(_smuCoreTopology, _hardwareCcdTopology,
                    _topology, LocalEnvironment());
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        Scheduling.Configure(_settings.CcdScheduler, SchedulingTopology);
        SchedulingChanged?.Invoke();
    }

    internal async Task<bool> SaveSchedulerAsync(SchedulerSettings settings)
    {
        EnsureProductionActionsAllowed();
        var next = _settings with { CcdScheduler = settings };
        if (!settings.Enabled || settings.Rules.Count == 0)
            Scheduling!.Configure(settings, SchedulingTopology);
        try { await _settingsStore.SaveAsync(next, CancellationToken.None); }
        catch
        {
            Scheduling!.Configure(_settings.CcdScheduler, SchedulingTopology);
            throw;
        }
        _settings = next;
        bool restored = Scheduling!.Configure(settings, SchedulingTopology);
        SchedulingChanged?.Invoke();
        return restored;
    }
}
