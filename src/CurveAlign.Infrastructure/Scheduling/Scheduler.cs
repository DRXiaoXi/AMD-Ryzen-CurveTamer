// SPDX-License-Identifier: GPL-3.0-only
using CurveAlign.Core.Configuration;

namespace CurveAlign.Infrastructure.Scheduling;

public readonly record struct ProcessKey(int Pid, DateTime StartTimeUtc);
public sealed record ProcessEntry(ProcessKey Key, string Name, string Path = "", string Title = "")
{
    public string Executable => Path.Length == 0 ? Name : Path;
    public bool Exempt => Key.Pid <= 4 || Key.Pid == Environment.ProcessId ||
        Name.ToUpperInvariant() is "SYSTEM.EXE" or "REGISTRY.EXE" or "MEMORY COMPRESSION.EXE" or "IDLE.EXE";

    public ProcessRule? MatchingRule(SchedulerSettings settings)
    {
        var exact = settings.Rules.FirstOrDefault(r => string.Equals(r.Executable, Executable,
            StringComparison.OrdinalIgnoreCase));
        if (exact != null)
            return exact;
        foreach (var rule in settings.Rules)
        {
            // A protected game may expose only its image name. Never use a guessed
            // launcher path to grant a launcher role.
            var nameOnly = System.IO.Path.GetFileName(rule.Executable);
            if (string.Equals(nameOnly, Name, StringComparison.OrdinalIgnoreCase) &&
                (nameOnly == rule.Executable || (Path.Length == 0 && rule.Role == ScheduleRole.Game)))
                return rule;
        }
        return null;
    }
}

public enum ScheduleState { None, Exempt, Hard, Soft, Fallback, Background, Denied, RestorePending }
public sealed record ProcessDisplay(ProcessEntry Process, ScheduleRole Role, ScheduleState State,
    GameLockMode? LockMode = null);
public sealed record ScheduleView(IReadOnlyList<ProcessDisplay> Processes, bool Active, int GraceSeconds,
    int Locked, int Isolated, bool PendingRestore);

internal readonly record struct ThreadKey(int Tid, long Created);
internal interface IProcessSession : IDisposable
{
    bool Read(out ulong affinity, out ulong defaultSets);
    bool SetAffinity(ulong mask);
    bool SetDefault(ulong mask);
    IReadOnlyList<int> Threads();
    bool ChangeThread(int tid, ulong mask, out ThreadKey key, out ulong prior);
    bool RestoreThread(ThreadKey key, ulong prior);
}

internal interface ISchedulePort
{
    IReadOnlyList<ProcessEntry> Snapshot(bool details, IReadOnlyList<ProcessRule> rules);
    IProcessSession? Open(ProcessKey key, bool hard);
}

internal interface ISchedulePower
{
    void Activate();
    bool Restore();
}

internal sealed class Scheduler(ISchedulePort port, ISchedulePower power)
{
    private sealed record Change(ScheduleState State, ulong Target, ulong Affinity, ulong Default)
    {
        internal Dictionary<ThreadKey, ulong> Threads { get; } = [];
        internal bool ProcessRestored { get; set; }
    }

    private readonly Dictionary<ProcessKey, Change> _changed = [];
    private TimeSpan? _missingSince;
    private bool _active;
    private bool _powerPending;
    private bool _powerApplied;

    internal ScheduleView Tick(SchedulerSettings settings, SchedulerTopology? topology, TimeSpan now, bool details)
    {
        bool enabled = settings.Enabled && topology is not null && settings.Rules.Count != 0;
        if (!enabled)
            Stop();
        var entries = port.Snapshot(details, settings.Rules);
        var roles = entries.Select(p => (Entry: p, Rule: p.Exempt ? null : p.MatchingRule(settings))).ToArray();
        var live = entries.ToDictionary(p => p.Key.Pid, p => p.Key);
        foreach (var key in _changed.Keys.ToArray())
        {
            if (!live.TryGetValue(key.Pid, out var identity) ||
                (identity.StartTimeUtc != default && identity != key))
                _changed.Remove(key);
        }

        int seconds = 0;
        bool present = roles.Any(r => r.Rule?.Role == ScheduleRole.Game);
        if (enabled && present)
        {
            _missingSince = null;
            if (!_active)
            {
                _powerApplied = true;
                power.Activate();
                _active = true;
                _powerPending = false;
            }
        }
        else if (_active)
        {
            _missingSince ??= now;
            seconds = (int)Math.Ceiling((TimeSpan.FromSeconds(8) - (now - _missingSince.Value)).TotalSeconds);
            if (seconds <= 0 || !settings.Rules.Any(r => r.Role == ScheduleRole.Game))
            {
                seconds = 0;
                _active = false;
                _missingSince = null;
            }
        }

        int game = topology?.Recommend(settings.GameCcd).Index ?? 0;
        var rows = new List<ProcessDisplay>(roles.Length);
        int locked = 0, isolated = 0;
        foreach (var (entry, rule) in roles)
        {
            var role = rule?.Role ?? ScheduleRole.Default;
            var preset = role == ScheduleRole.Game ? rule?.LockMode : null;
            var key = entry.Key;
            bool background = role == ScheduleRole.Default;
            ulong mask = enabled && !entry.Exempt && (role == ScheduleRole.Launcher || _active)
                ? topology!.Die(background ? 1 - game : game).Mask : 0;
            var wanted = role switch
            {
                ScheduleRole.Default => ScheduleState.Background,
                ScheduleRole.Game when (preset ?? settings.LockMode) == GameLockMode.Soft => ScheduleState.Soft,
                _ => ScheduleState.Hard
            };
            var state = entry.Exempt ? ScheduleState.Exempt : ScheduleState.None;
            if (_changed.TryGetValue(key, out var old))
            {
                if (mask == old.Target && !old.ProcessRestored &&
                    (old.State == wanted || (old.State == ScheduleState.Fallback &&
                        wanted == ScheduleState.Hard && role == ScheduleRole.Game)))
                    state = old.State;
                else if (!Restore(key, old))
                    state = ScheduleState.RestorePending;
            }
            if (mask != 0 && state == ScheduleState.None)
            {
                state = Apply(key, wanted, mask);
                if (state == ScheduleState.Denied && role == ScheduleRole.Game && wanted == ScheduleState.Hard)
                    state = Apply(key, ScheduleState.Fallback, mask);
            }
            if (state is ScheduleState.Hard or ScheduleState.Fallback or ScheduleState.Soft)
                locked++;
            if (state == ScheduleState.Background)
                isolated++;
            rows.Add(new(entry, role, state, preset));
        }
        if (!_active && (_powerPending || _powerApplied))
            RestorePower();
        return new(rows, _active, seconds, locked, isolated,
            _powerPending || rows.Any(r => r.State == ScheduleState.RestorePending));
    }

    private ScheduleState Apply(ProcessKey key, ScheduleState state, ulong mask)
    {
        if (key.StartTimeUtc == default)
            return ScheduleState.Denied;
        bool hard = state == ScheduleState.Hard;
        try
        {
            using var session = port.Open(key, hard);
            if (session is null || !session.Read(out ulong affinity, out ulong sets))
                return ScheduleState.Denied;
            var change = new Change(state, mask, affinity, sets);
            if (!(hard ? session.SetAffinity(mask) : session.SetDefault(mask)))
                return ScheduleState.Denied;
            _changed.Add(key, change);
            if (!hard)
            {
                foreach (int tid in session.Threads())
                    if (session.ChangeThread(tid, mask, out var id, out ulong prior))
                        change.Threads[id] = prior;
            }
            return state;
        }
        catch (Exception ex)
        {
            SchedulerLog.Write(ex);
            return _changed.ContainsKey(key) ? state : ScheduleState.Denied;
        }
    }

    private bool Restore(ProcessKey key, Change change)
    {
        try
        {
            bool hard = change.State == ScheduleState.Hard;
            using var session = port.Open(key, hard);
            if (session is null)
                return false;
            if (!change.ProcessRestored)
                change.ProcessRestored = hard ? session.SetAffinity(change.Affinity) : session.SetDefault(change.Default);
            foreach (var (id, value) in change.Threads.ToArray())
                if (session.RestoreThread(id, value))
                    change.Threads.Remove(id);
            if (change.ProcessRestored && change.Threads.Count == 0)
                return _changed.Remove(key);
        }
        catch (Exception ex) { SchedulerLog.Write(ex); }
        return false;
    }

    private void RestorePower()
    {
        _powerPending = !power.Restore();
        _powerApplied = false;
    }

    internal bool Stop()
    {
        _active = false;
        _missingSince = null;
        foreach (var (key, change) in _changed.ToArray())
            Restore(key, change);
        if (_powerApplied || _powerPending)
            RestorePower();
        return !_powerPending && _changed.Count == 0;
    }
}
