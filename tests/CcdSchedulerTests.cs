// SPDX-License-Identifier: GPL-3.0-only
using System.IO;
using CurveAlign.Core.Configuration;
using CurveAlign.Core.Domain;
using CurveAlign.Infrastructure.Persistence;
using CurveAlign.Infrastructure.Scheduling;
using CurveAlign.Infrastructure.Smu;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CurveAlign.Tests;

public sealed class CcdSchedulerTests
{
    private static SchedulerTopology Topology => new(new(3, 1, 32, null), new(12, 1, 32, null));
    private static SchedulerSettings Enabled => new()
    {
        Enabled = true,
        Rules = [new("Game.exe", ScheduleRole.Game), new("Launcher.exe", ScheduleRole.Launcher)]
    };

    [Fact]
    public void CacheThenVoltageThenOffsetThenDefaultWithManualOverride()
    {
        var board = Topology;
        Assert.Equal((0, "sched_default"), board.Recommend(GameCcdChoice.Automatic));
        board = new(board.First with { Quality = new(1075000, 2) },
            board.Second with { Quality = new(1072000, 9) });
        Assert.Equal((1, "sched_measured"), board.Recommend(GameCcdChoice.Automatic));
        board = board with { First = board.First with { Quality = new(1074999, 2) } };
        Assert.Equal((0, "sched_measured"), board.Recommend(GameCcdChoice.Automatic));
        board = board with { Second = board.Second with { L3Mb = 96 } };
        Assert.Equal((1, "sched_cache"), board.Recommend(GameCcdChoice.Automatic));
        Assert.Equal(0, board.Recommend(GameCcdChoice.Ccd0).Index);
        Assert.Equal(1, Topology.Recommend(GameCcdChoice.Ccd1).Index);
    }

    [Fact]
    public void SingleGroupCacheMasksMustMatchOperationalSmtLayout()
    {
        var cores = CoreTopology.Create(new Dictionary<int, IEnumerable<int>> { [0] = [0, 2], [1] = [1, 3] });
        var dies = HardwareCcdTopologyBuilder.Create(cores, 2, 2);
        var bytes = new byte[112];
        for (int i = 0; i < 2; i++)
        {
            var record = bytes.AsSpan(i * 56);
            record[0] = 2;
            record[4] = 56;
            record[8] = 3;
            BitConverter.TryWriteBytes(record[12..], (i == 0 ? 96 : 32) << 20);
            record[38] = 1;
            record[40] = (byte)(i == 0 ? 5 : 10);
        }
        var cache = SchedulerTopology.ReadCaches(bytes);
        var board = SchedulerTopology.Create(cores, dies, 4, cache, null)!;
        Assert.Equal(5UL, board.First.Mask);
        Assert.Equal(10UL, board.Second.Mask);
        Assert.Equal(96, board.First.L3Mb);
        Assert.Null(SchedulerTopology.Create(cores, dies, 65, cache, null));
        Assert.Null(SchedulerTopology.Create(cores, CoreCcdTopology.ForSingleCcd(cores), 4, cache, null));
        Assert.Null(SchedulerTopology.Create(cores, dies, 4, new Dictionary<ulong, int> { [3] = 32 }, null));
    }

    [Fact]
    public void LatestCompleteLocalMeasurementSkipsOtherTopologyAndInvalidRows()
    {
        using var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE sessions(environment, topology, status, result, finished, restored);
            INSERT INTO sessions VALUES('e','t','complete',
              '{"CcdResults":[{"CcdId":0,"ReferenceMicrovolts":1110000},{"CcdId":1,"ReferenceMicrovolts":1075000}],
                "AlignmentResults":[{"PhysicalCoreId":0,"CcdId":0,"Offset":-3},{"PhysicalCoreId":1,"CcdId":1,"Offset":-7}]}',1,1);
            INSERT INTO sessions SELECT environment,'x',status,replace(result,'-7','-5'),2,1 FROM sessions;
            INSERT INTO sessions SELECT environment,topology,status,replace(result,'-7','-8'),3,1 FROM sessions;
            INSERT INTO sessions VALUES('e','t','complete','{"CcdResults":[{},{}]}',4,1);
            """;
        cmd.ExecuteNonQuery();
        var data = LocalHistory.ReadCcdQuality(db, "e", "t", new(new Dictionary<int, int> { [0] = 0, [1] = 1 }));
        Assert.Equal(new CcdQuality(1075000, 8), data![1]);
    }

    private sealed class FakeProcess(int pid, string name, int generation = 1) : IProcessSession
    {
        internal ProcessEntry Entry { get; } = new(new(pid, generation == 0 ? default : DateTime.UnixEpoch.AddSeconds(generation)), name);
        internal ulong Affinity = 10;
        internal ulong Sets = 8;
        internal ulong Thread = 2;
        internal bool DenyHard;
        internal bool DenySoft;
        internal int Opens;
        internal List<(ulong, ulong, ulong)> Snapshots { get; } = [];
        internal List<string> Calls { get; } = [];
        public bool Read(out ulong affinity, out ulong defaultSets)
        {
            Snapshots.Add((Affinity, Sets, Thread));
            affinity = Affinity;
            defaultSets = Sets;
            return true;
        }
        public bool SetAffinity(ulong mask)
        {
            if (DenyHard) return false;
            Affinity = mask;
            return true;
        }
        public bool SetDefault(ulong mask)
        {
            Calls.Add("default");
            if (DenySoft) return false;
            Sets = mask;
            return true;
        }
        public IReadOnlyList<int> Threads() => [10];
        public bool ChangeThread(int tid, ulong mask, out ThreadKey key, out ulong prior)
        {
            Calls.Add("thread");
            key = new(tid, Entry.Key.StartTimeUtc.Ticks);
            prior = Thread;
            Thread = mask;
            return true;
        }
        public bool RestoreThread(ThreadKey key, ulong prior)
        {
            Assert.Equal(Entry.Key.StartTimeUtc.Ticks, key.Created);
            Thread = prior;
            return true;
        }
        public void Dispose() { }
    }

    private sealed class FakeSystem : ISchedulePort, ISchedulePower
    {
        public List<FakeProcess> Items { get; } = [];
        internal int PowerStarts, PowerStops, Scans;
        public void Activate() => PowerStarts++;
        public bool Restore() { PowerStops++; return true; }
        public IReadOnlyList<ProcessEntry> Snapshot(bool details, IReadOnlyList<ProcessRule> rules)
        {
            Scans++;
            return Items.Select(p => p.Entry).ToArray();
        }
        public IProcessSession? Open(ProcessKey key, bool hard)
        {
            var process = Items.SingleOrDefault(p => p.Entry.Key == key);
            if (process != null) process.Opens++;
            return process;
        }
    }

    [Fact]
    public void ReusedPidLateArrivalDebounceAndExactRestoration()
    {
        var os = new FakeSystem();
        var scheduler = new Scheduler(os, os);
        var game = new FakeProcess(101, "Game.exe");
        var old = new FakeProcess(103, "App.exe");
        var exempt = new FakeProcess(105, "Registry.exe");
        os.Items.AddRange([game, old, exempt]);
        ScheduleView Tick(int seconds) => scheduler.Tick(Enabled, Topology, TimeSpan.FromSeconds(seconds), true);
        Assert.True(Tick(0).Active);
        Assert.Equal(3UL, game.Affinity);
        Assert.Equal(12UL, old.Sets);
        Assert.Equal(["default", "thread"], old.Calls);
        Assert.Equal(0, exempt.Opens);
        var late = new FakeProcess(107, "Late.exe") { Sets = 0, Thread = 0 };
        os.Items.Add(late);
        Assert.Equal(2, Tick(2).Isolated);
        Assert.Equal(1, old.Opens);
        os.Items.Remove(old);
        var replacement = new FakeProcess(103, "New.exe", 2);
        os.Items.Add(replacement);
        Tick(4);
        Assert.Equal(12UL, replacement.Thread);
        os.Items.Remove(game);
        Assert.Equal(8, Tick(6).GraceSeconds);
        Assert.Equal(1, Tick(13).GraceSeconds);
        os.Items.Add(new(109, "Game.exe"));
        Assert.Equal(0, Tick(14).GraceSeconds);
        os.Items.RemoveAt(os.Items.Count - 1);
        Tick(16);
        Assert.True(Tick(23).Active);
        Assert.False(Tick(24).Active);
        Assert.Equal((1, 1), (os.PowerStarts, os.PowerStops));
        Assert.Equal((8UL, 2UL), (replacement.Sets, replacement.Thread));
        Assert.Equal((0UL, 0UL), (late.Sets, late.Thread));
        Assert.Equal(1, old.Opens);
    }

    [Fact]
    public void LauncherAloneNeverActivatesAndSurvivesGameExitUntilDisabled()
    {
        var os = new FakeSystem();
        var scheduler = new Scheduler(os, os);
        var launcher = new FakeProcess(201, "Launcher.exe");
        var app = new FakeProcess(203, "App.exe");
        os.Items.AddRange([launcher, app]);
        Assert.False(scheduler.Tick(Enabled, Topology, TimeSpan.Zero, true).Active);
        Assert.Equal(3UL, launcher.Affinity);
        Assert.Equal(0, app.Opens);
        Assert.Equal(0, os.PowerStarts);
        os.Items.Add(new(205, "Game.exe"));
        scheduler.Tick(Enabled, Topology, TimeSpan.FromSeconds(2), true);
        os.Items.RemoveAt(2);
        scheduler.Tick(Enabled, Topology, TimeSpan.FromSeconds(4), true);
        scheduler.Tick(Enabled, Topology, TimeSpan.FromSeconds(12), true);
        Assert.Equal(3UL, launcher.Affinity);
        scheduler.Tick(Enabled with { Enabled = false }, Topology, TimeSpan.FromSeconds(13), true);
        Assert.Equal(10UL, launcher.Affinity);
        Assert.Equal(8UL, app.Sets);
    }

    [Theory]
    [InlineData(GameLockMode.Hard, false, false, ScheduleState.Hard)]
    [InlineData(GameLockMode.Hard, true, false, ScheduleState.Fallback)]
    [InlineData(GameLockMode.Hard, true, true, ScheduleState.Denied)]
    [InlineData(GameLockMode.Soft, false, false, ScheduleState.Soft)]
    public void GamePresenceTriggersEvenWhenWritesFail(GameLockMode mode, bool hardDenied,
        bool softDenied, ScheduleState expected)
    {
        var os = new FakeSystem();
        var scheduler = new Scheduler(os, os);
        var game = new FakeProcess(301, "Game.exe") { DenyHard = hardDenied, DenySoft = softDenied };
        os.Items.AddRange([game, new(303, "App.exe")]);
        var view = scheduler.Tick(Enabled with { LockMode = mode }, Topology, TimeSpan.Zero, true);
        Assert.True(view.Active);
        Assert.Equal(1, view.Isolated);
        Assert.Equal(expected, view.Processes[0].State);
        Assert.True(scheduler.Stop());
        Assert.Equal((10UL, 8UL, 2UL), (game.Affinity, game.Sets, game.Thread));
    }

    [Fact]
    public void ProtectedGameWithoutPathOrCreationTimeStillTriggersButNeverReceivesWrites()
    {
        var os = new FakeSystem();
        var scheduler = new Scheduler(os, os);
        var blocked = new FakeProcess(501, "Game.exe", 0);
        os.Items.AddRange([blocked, new(503, "Backup.exe")]);
        var rules = Enabled with { Rules = [new(@"C:\Games\Game.exe", ScheduleRole.Game)] };
        var state = scheduler.Tick(rules, Topology, TimeSpan.Zero, true);
        Assert.True(state.Active);
        Assert.Equal(ScheduleState.Denied, state.Processes[0].State);
        Assert.Equal(0, blocked.Opens);
        Assert.Equal(1, state.Isolated);
        Assert.Null((blocked.Entry with { Path = @"D:\Tools\Game.exe" }).MatchingRule(rules));
        Assert.True(scheduler.Stop());
    }

    [Fact]
    public void SwitchingRoleOrCcdRestoresOriginalValuesBeforeRebinding()
    {
        var os = new FakeSystem();
        var scheduler = new Scheduler(os, os);
        var game = new FakeProcess(601, "Game.exe");
        var app = new FakeProcess(603, "App.exe");
        os.Items.AddRange([game, app]);
        scheduler.Tick(Enabled, Topology, TimeSpan.Zero, true);
        var change = Enabled with { GameCcd = GameCcdChoice.Ccd1, LockMode = GameLockMode.Soft };
        scheduler.Tick(change, Topology, TimeSpan.FromSeconds(2), true);
        Assert.Equal((10UL, 12UL), (game.Affinity, game.Sets));
        Assert.Equal(3UL, app.Sets);
        var launcherOnly = change with { Rules = [new("Game.exe", ScheduleRole.Launcher)] };
        var view = scheduler.Tick(launcherOnly, Topology, TimeSpan.FromSeconds(4), true);
        Assert.False(view.Active);
        Assert.Equal(8UL, app.Sets);
        Assert.Equal((12UL, 8UL), (game.Affinity, game.Sets));
        Assert.True(scheduler.Stop());
        Assert.Equal((10UL, 8UL), (game.Affinity, game.Sets));
    }

    [Fact]
    public void MixedGamesSwitchInPlaceAndRestoreBeforeEveryRebind()
    {
        var os = new FakeSystem();
        var scheduler = new Scheduler(os, os);
        var arena = new FakeProcess(201, "Arena.exe");
        var race = new FakeProcess(203, "Race.exe");
        var follow = new FakeProcess(205, "Default.exe");
        var launcher = new FakeProcess(207, "Launcher.exe");
        var protectedGame = new FakeProcess(209, "Protected.exe") { DenyHard = true };
        os.Items.AddRange([arena, race, follow, launcher, protectedGame]);
        var settings = Enabled with
        {
            LockMode = GameLockMode.Soft,
            Rules = [new("Arena.exe", ScheduleRole.Game, GameLockMode.Hard),
                new("Race.exe", ScheduleRole.Game, GameLockMode.Soft),
                new("Default.exe", ScheduleRole.Game),
                new("Launcher.exe", ScheduleRole.Launcher, GameLockMode.Soft),
                new("Protected.exe", ScheduleRole.Game, GameLockMode.Hard)]
        };
        var first = scheduler.Tick(settings, Topology, TimeSpan.Zero, true).Processes;
        Assert.Equal([ScheduleState.Hard, ScheduleState.Soft, ScheduleState.Soft, ScheduleState.Hard,
            ScheduleState.Fallback], first.Select(p => p.State));
        Assert.Equal(GameLockMode.Hard, first[0].LockMode);
        Assert.Equal(GameLockMode.Soft, first[1].LockMode);
        Assert.Null(first[2].LockMode);
        Assert.Null(first[3].LockMode);
        var switched = settings with
        {
            LockMode = GameLockMode.Hard,
            Rules = settings.Rules.Select(r => r.Executable switch
            {
                "Arena.exe" => r with { LockMode = GameLockMode.Soft },
                "Race.exe" => r with { LockMode = GameLockMode.Hard },
                _ => r
            }).ToArray()
        };
        var second = scheduler.Tick(switched, Topology, TimeSpan.FromSeconds(2), true);
        Assert.Equal([ScheduleState.Soft, ScheduleState.Hard, ScheduleState.Hard, ScheduleState.Hard,
            ScheduleState.Fallback], second.Processes.Select(p => p.State));
        Assert.Equal((10UL, 3UL, 3UL), (arena.Affinity, arena.Sets, arena.Thread));
        Assert.Equal((3UL, 8UL, 2UL), (race.Affinity, race.Sets, race.Thread));
        Assert.Single(launcher.Snapshots);
        foreach (var game in new[] { arena, race, follow })
        {
            Assert.Equal(2, game.Snapshots.Count);
            Assert.All(game.Snapshots, before => Assert.Equal((10UL, 8UL, 2UL), before));
        }
        Assert.True(scheduler.Stop());
        Assert.All(os.Items, p => Assert.Equal((10UL, 8UL, 2UL), (p.Affinity, p.Sets, p.Thread)));
    }

    private sealed class FakePower(string path) : IPowerPort
    {
        internal Guid Scheme { get; set; } = Guid.NewGuid();
        internal Dictionary<(Guid Scheme, Guid Setting, bool Dc), uint> Values { get; } = [];
        internal int Writes;
        internal bool Fail;
        public Guid ActiveScheme() => Scheme;
        public uint Read(Guid scheme, Guid setting, bool dc)
        {
            var key = (scheme, setting, dc);
            if (!Values.ContainsKey(key))
                Values[key] = (uint)(Values.Count + 1);
            return Values[key];
        }
        public void Write(Guid scheme, Guid setting, bool dc, uint value)
        {
            Assert.True(File.Exists(path));
            if (Fail) throw new IOException();
            Values[(scheme, setting, dc)] = value;
            Writes++;
        }
        public void Refresh(Guid scheme) { }
    }

    [Fact]
    public void DurablePowerBackupSurvivesRestartAndFailedRestoreWithoutChangingNewScheme()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "pending");
            var port = new FakePower(path);
            var original = port.Scheme;
            var errors = new List<Exception>();
            new PowerGuard(port, path, errors.Add).Activate();
            Assert.Empty(errors);
            Assert.Equal(6, port.Writes);
            Assert.Equal([4u, 0u, 0u, 4u, 0u, 0u], port.Values.Values);
            port.Scheme = Guid.NewGuid();
            port.Fail = true;
            Assert.False(new PowerGuard(port, path, errors.Add).Restore());
            Assert.True(File.Exists(path));
            port.Fail = false;
            Assert.True(new PowerGuard(port, path, errors.Add).Restore());
            Assert.False(File.Exists(path));
            Assert.Equal([1u, 2u, 3u, 4u, 5u, 6u], port.Values.Values);
            Assert.All(port.Values.Keys, key => Assert.Equal(original, key.Scheme));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void NoBackupMeansNoPowerWrites()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "absent", "pending");
            var port = new FakePower(path);
            var errors = new List<Exception>();
            new PowerGuard(port, path, errors.Add).Activate();
            Assert.NotEmpty(errors);
            Assert.Equal(0, port.Writes);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void DisabledEmptyAndUnsupportedModesStayIdleAndDisposalRestoresSynchronously()
    {
        var os = new FakeSystem();
        var game = new FakeProcess(401, "Game.exe");
        var launcher = new FakeProcess(403, "Launcher.exe");
        os.Items.AddRange([game, launcher]);
        using (var service = new SchedulerService(os, os))
        {
            service.Configure(Enabled with { Enabled = false }, Topology);
            service.Configure(Enabled with { Rules = [] }, Topology);
            service.Configure(Enabled, null);
            Assert.Equal(0, os.Scans);
            service.Configure(Enabled, Topology);
            service.Refresh();
            Assert.Equal(3UL, game.Affinity);
            Assert.Equal(3UL, launcher.Affinity);
        }
        Assert.Equal(10UL, game.Affinity);
        Assert.Equal(10UL, launcher.Affinity);
        Assert.Equal(1, os.PowerStops);
    }

    [Fact]
    public async Task OldSettingsRemainDisabledAndBothRuleTypesPersist()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            var store = new SettingsStore(path);
            await File.WriteAllTextAsync(path, "{}");
            var original = await store.LoadAsync(CancellationToken.None);
            Assert.False(original.CcdScheduler.Enabled);
            Assert.Empty(original.CcdScheduler.Rules);
            Assert.Equal(GameLockMode.Hard, original.CcdScheduler.LockMode);
            await store.SaveAsync(original with { CcdScheduler = Enabled with { GameCcd = GameCcdChoice.Ccd1 } },
                CancellationToken.None);
            var loaded = (await store.LoadAsync(CancellationToken.None)).CcdScheduler;
            Assert.True(loaded.Enabled);
            Assert.Equal(GameCcdChoice.Ccd1, loaded.GameCcd);
            Assert.Equal(Enabled.Rules, loaded.Rules);
            var json = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path));
            Assert.False(json!["ccd_scheduler"]!["rules"]![0]!.AsObject().ContainsKey("lock_mode"));
            Assert.Null(loaded.Rules[0].LockMode);
            var personalized = loaded with
            {
                Rules = [loaded.Rules[0] with { LockMode = GameLockMode.Soft },
                    new("Hard.exe", ScheduleRole.Game, GameLockMode.Hard), loaded.Rules[1]]
            };
            await store.SaveAsync(original with { CcdScheduler = personalized }, CancellationToken.None);
            Assert.Equal(personalized.Rules, (await store.LoadAsync(CancellationToken.None)).CcdScheduler.Rules);
        }
        finally { folder.Delete(true); }
    }
}
