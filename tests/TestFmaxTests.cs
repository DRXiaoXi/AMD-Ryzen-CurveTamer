// SPDX-License-Identifier: GPL-3.0-only
using System.IO;
using System.Text.Json;
using CurveAlign.App.Presentation;
using CurveAlign.Calculation.Engine;
using CurveAlign.Core.Configuration;
using CurveAlign.Core.Domain;
using CurveAlign.Infrastructure.Execution;
using CurveAlign.Infrastructure.Persistence;
using CurveAlign.Infrastructure.Scheduling;
using CurveAlign.Infrastructure.Smu;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CurveAlign.Tests;

public sealed class TestFmaxTests
{
    [Fact]
    public void EmbeddedCatalogIncludesAllProfiles()
    {
        Assert.Equal(39, StandardFmaxLookup.ListCatalog().Count);
        Assert.False(StandardFmaxLookup.Resolve("AMD Ryzen 9 8945HX Other with Radeon Graphics").Matched);
    }

    [Theory]
    [InlineData("Ryzen 9 8945HX", 5425, 2, 16)]
    [InlineData("Ryzen 9 8940HX", 5325, 2, 16)]
    [InlineData("Ryzen 7 8840HX", 5125, 2, 12)]
    [InlineData("Ryzen 7 8745HX", 5125, 1, 8)]
    public void DragonRangeRefreshResolvesTopologyAndStartsCalculation(
        string model, int fmax, int ccdCount, int coreCount)
    {
        var brand = $"AMD {model} with Radeon Graphics";
        var profile = StandardFmaxLookup.Resolve(brand);
        Assert.True(profile.Matched);
        Assert.Equal(model, profile.ProfileModel);
        Assert.Equal(fmax, profile.FmaxMhz);
        Assert.Equal(ccdCount, profile.CcdCount);
        Assert.Equal(coreCount, profile.NominalCoreCount);
        Assert.Null(StandardFmaxLookup.TemperatureLimit(brand));

        var cores = CoreTopology.Create(Enumerable.Range(0, coreCount)
            .ToDictionary(id => id, id => Enumerable.Range(id * 2, 2)));
        var dies = HardwareCcdTopologyBuilder.Create(cores,
            Assert.IsType<int>(profile.CcdCount), Assert.IsType<int>(profile.NominalCoreCount));
        Assert.Equal(ccdCount, dies.CcdCount);
        var perDie = coreCount / ccdCount;
        var cache = new Dictionary<ulong, int>();
        for (int ccd = 0; ccd < ccdCount; ccd++)
        {
            Assert.Equal(Enumerable.Range(ccd * perDie, perDie), dies.CoreIdsFor(ccd));
            cache[((1UL << (perDie * 2)) - 1) << (ccd * perDie * 2)] = 32;
        }
        var scheduler = SchedulerTopology.Create(cores, dies, coreCount * 2, cache, null);
        if (ccdCount == 2)
        {
            Assert.NotNull(scheduler);
            Assert.Equal(perDie, scheduler.First.Cores);
            Assert.Equal(perDie, scheduler.Second.Cores);
            Assert.Equal((1UL << coreCount) - 1, scheduler.First.Mask);
            Assert.Equal(scheduler.First.Mask << coreCount, scheduler.Second.Mask);
        }
        else
            Assert.Null(scheduler);

        var ranking = cores.PhysicalCoreIds.Select(id => new CalculationCore(
            id, dies.CcdFor(id), cores.LogicalIdsFor(id), id % perDie + 1, id == 0, id == 1)).ToArray();
        var request = Request(null) with
        {
            Cpu = new(brand, dies.CcdCount, coreCount, coreCount * 2, ranking),
            InitialHardware = new(cores.PhysicalCoreIds.ToDictionary(id => id, _ => 0), Original),
        };
        var step = new CalculationEngine().Start(request);
        Assert.Equal(fmax, Assert.IsType<MeasureVoltageWindowDecision>(step.Decision).FmaxMhz);
    }

    private const int Original = 5200;
    private const int Custom = 5375;
    private static CalculationStartRequest Request(int? target, bool sweep = false) =>
        new(Guid.NewGuid().ToString(), CalculationMode.Alignment,
            new("Ryzen 7 9800X3D", 1, 2, 4,
                [new(0, 0, [0, 1], 1, true, false), new(1, 0, [2, 3], 2, false, true)]),
            new(new Dictionary<int, int> { [0] = 3, [1] = -4 }, Original),
            new(new ProductSettings().MinimumCoOffset, 3000, 500, 100, 1500, 15, 10000, false, true), sweep, target);

    [Theory]
    [InlineData(975, false)]
    [InlineData(10025, false)]
    [InlineData(5210, false)]
    [InlineData(1175, true)]
    [InlineData(9825, true)]
    public void RejectsInvalidTargets(int target, bool sweep) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new CalculationEngine().Start(Request(target, sweep)));

    [Fact]
    public void CancellationAndReadbackFailuresRestoreOriginal()
    {
        var engine = new CalculationEngine();
        var first = engine.Start(Request(Custom));
        var m = Assert.IsType<MeasureVoltageWindowDecision>(first.Decision);
        var evidence = Evidence(m);
        var next = engine.Advance(first.State, evidence);
        Assert.Equal(Original, Assert.IsType<AbortDecision>(
            engine.Cancel(next.State, CalculationCancellationReasons.UserCancelled).Decision).RestoreFmaxMhz);
        void Mismatch(VoltageWindowEvidence bad, string code)
        {
            var abort = Assert.IsType<AbortDecision>(engine.Advance(first.State, bad).Decision);
            Assert.Equal(code, abort.ReasonCode);
            Assert.Equal(Original, abort.RestoreFmaxMhz);
        }
        Mismatch(evidence with { ActualFmaxMhz = Original }, "fmax_readback_mismatch");
        Mismatch(evidence with { ActualOffsets = Request(Custom).InitialHardware.Offsets }, "offset_readback_mismatch");
    }

    [Fact]
    public void InvalidAlignmentRestoresOriginal()
    {
        var engine = new CalculationEngine();
        var step = engine.Start(Request(Custom));
        while (step.Decision is MeasureVoltageWindowDecision m)
        {
            Assert.True(m.Sequence < 1000);
            var evidence = Evidence(m);
            step = engine.Advance(step.State, evidence with
            {
                Samples = evidence.Samples.Select(s => s with
                {
                    Microvolts = 1100000 + m.Offsets[m.PhysicalCoreId] * 5000,
                }).ToArray(),
            });
        }
        var done = Assert.IsType<CompleteDecision>(step.Decision);
        Assert.Equal(CalculationEngine.AllZeroAlignmentResultCode, done.Result.ResultCode);
        Assert.Equal(Original, done.RestoreFmaxMhz);
    }

    private static VoltageWindowEvidence Evidence(MeasureVoltageWindowDecision m) =>
        new(m.Token, m.Offsets, m.FmaxMhz, m.PhysicalCoreId, m.LogicalProcessorId,
            Enumerable.Range(1, m.SampleCount).Select(i => new RawVoltageSample(
                (m.Sequence * 1000 + i) * 100_000_000L,
                1100000 + m.PhysicalCoreId * 25000 + m.Offsets[m.PhysicalCoreId] * 5000)).ToArray());

    [Theory]
    [InlineData(null, false, CalculationMode.Alignment)]
    [InlineData(5225, false, CalculationMode.Alignment)]
    [InlineData(Custom, true, CalculationMode.VoltageLimit)]
    [InlineData(Custom, false, CalculationMode.Alignment)]
    [InlineData(Custom, true, CalculationMode.Alignment)]
    [InlineData(Custom, false, CalculationMode.VoltageLimit)]
    [InlineData(5025, false, CalculationMode.Alignment)]
    [InlineData(null, false, CalculationMode.VoltageLimit, true)]
    public async Task MeasuresAndExports(int? target, bool sweep, CalculationMode mode, bool floor = false)
    {
        var request = Request(target, sweep) with { Mode = mode };
        var standard = StandardFmaxLookup.Resolve(request.Cpu.Model).FmaxMhz!.Value;
        var expected = target ?? standard;
        var engine = new CalculationEngine();
        var step = engine.Start(request);
        var steps = new List<SessionStep>();
        while (step.Decision is not CompleteDecision)
        {
            Assert.True(steps.Count < 1000);
            CalculationEvidence evidence;
            if (step.Decision is AwaitUserDecisionDecision prompt)
                evidence = new UserDecisionEvidence(prompt.Token, false);
            else
            {
                var m = Assert.IsType<MeasureVoltageWindowDecision>(step.Decision);
                if (m.Progress.StageCode != "curve_sweep")
                    Assert.Equal(expected, m.FmaxMhz);
                var window = Evidence(m);
                evidence = floor && m.Progress.StageCode == "voltage_limit"
                    ? window with { Samples = window.Samples.Select(s => s with { Microvolts = 1_100_000 }).ToArray() }
                    : window;
            }
            steps.Add(new(step.Decision.Sequence, DateTimeOffset.UtcNow, step.Decision, evidence));
            step = engine.Advance(step.State, evidence);
        }
        var done = Assert.IsType<CompleteDecision>(step.Decision);
        Assert.Null(done.Result.ResultCode);
        Assert.Equal(expected == standard ? standard : Original, done.RestoreFmaxMhz);
        Assert.NotEmpty(done.Result.Configurations);
        Assert.All(done.Result.Configurations, c => Assert.Equal(expected, c.FmaxMhz));
        if (sweep)
            Assert.Equal(Enumerable.Range(-8, 17).Select(i => expected + i * 25),
                done.Result.ContributionCheckpoints.Select(c => c.FmaxMhz).Distinct().Order());
        var archive = RoundTrip(request, done, steps);
        Assert.Equal(target, archive.Request.TargetFmaxMhz);
        Assert.Equal(expected, archive.Session.TestFmaxMhz);
        Assert.Equal(expected, archive.Result!.EffectiveFmaxMhz);
        var windows = archive.Steps.Where(s => s.Decision is MeasureVoltageWindowDecision)
            .Select(s => new CapturedMeasurementWindow((MeasureVoltageWindowDecision)s.Decision,
                (VoltageWindowEvidence)s.Evidence, s.Recorded)).ToArray();
        var execution = new CalculationExecutionResult(Guid.Parse(request.SessionId), archive.Session.Started,
            archive.Result, archive.Restored!.Offsets, archive.Restored.FmaxMhz, windows);
        var session = MainViewModel.ConvertResult(execution, archive.Request,
            new CpuInfo("AuthenticAMD", request.Cpu.Model, 2, 4, true), new SensorOption("test", "", "", "", null));
        Assert.Equal(expected, session.TestFmaxMhz);
        Assert.Equal(expected == standard ? "local_catalog" : "pre_run", session.FmaxRestoreSource);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var files = await ReportWriter.WriteBundleAsync(session, folder.FullName, null, CancellationToken.None);
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(files.Json));
            Assert.Equal(expected, json.RootElement.GetProperty("session").GetProperty("test_fmax_mhz").GetInt32());
            if (floor)
            {
                // The SQLite archive, result conversion, both exports and report import must agree.
                Assert.All(Assert.Single(session.VoltageProfiles).Results,
                    r => Assert.Equal(MatchStatus.VoltageFloorReached, r.Status));
                var profile = json.RootElement.GetProperty("voltage_profiles")[0];
                Assert.All(profile.GetProperty("results").EnumerateArray(),
                    r => Assert.Equal("voltage_floor_reached", r.GetProperty("status").GetString()));
                var csv = await File.ReadAllLinesAsync(files.VoltageProfilesCsv);
                Assert.Equal(3, csv.Length);
                Assert.All(csv.Skip(1), line => Assert.EndsWith(",voltage_floor_reached", line, StringComparison.Ordinal));
                var reports = LocalHistory.ReadReports(files.Json, new AppliedConfiguration
                {
                    EnvironmentId = new string('a', 64),
                    CpuManufacturer = "AuthenticAMD",
                    CpuModel = request.Cpu.Model,
                    PhysicalCoreCount = 2,
                    LogicalProcessorCount = 4,
                    CcdCount = 1,
                    CoreToCcd = request.Cpu.Cores.ToDictionary(c => c.PhysicalCoreId, c => c.CcdId)
                });
                Assert.Equal(2, reports.Count);
                Assert.Equal("imported_limit", reports[1].SourceKind);
                Assert.Equal(reports[0].Offsets, reports[1].Offsets);
            }
            var lines = await File.ReadAllLinesAsync(files.ResultsCsv);
            Assert.EndsWith(",test_fmax_mhz", lines[0], StringComparison.Ordinal);
            Assert.Equal(3, lines.Length);
            Assert.All(lines.Skip(1), line => Assert.EndsWith($",{expected}", line, StringComparison.Ordinal));
        }
        finally { folder.Delete(true); }
    }

    // Synthetic completed rows only. No machine data, journal or hardware access.
    private static SessionArchive RoundTrip(CalculationStartRequest request, CompleteDecision done, List<SessionStep> steps)
    {
        using var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        void Run(string sql, params object[] values)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            for (var i = 0; i < values.Length; i++)
                cmd.Parameters.AddWithValue($"$p{i}", values[i]);
            cmd.ExecuteNonQuery();
        }
        var time = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        Run("""
            CREATE TABLE sessions(id,started,finished,status,request,result,restored,revision,error);
            CREATE TABLE steps(session,sequence,recorded,decision,evidence,revision);
            CREATE TABLE profiles(profile);
            CREATE TABLE provenance(session,algorithm,catalog);
            INSERT INTO sessions VALUES($p0,$p1,$p1,'complete',$p2,$p3,$p4,$p5,NULL);
            """, request.SessionId, time, JsonSerializer.Serialize(request), JsonSerializer.Serialize(done.Result),
            JsonSerializer.Serialize(new CalculationHardwareState(done.RestoreOffsets, done.RestoreFmaxMhz)), done.Sequence);
        foreach (var s in steps)
            Run("INSERT INTO steps VALUES($p0,$p1,$p2,$p3,$p4,$p5)", request.SessionId, s.Sequence, time,
                JsonSerializer.Serialize(s.Decision), JsonSerializer.Serialize(s.Evidence), s.Sequence + 1);
        return LocalHistory.ReadArchive(db, request.SessionId);
    }
}
