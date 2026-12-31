// SPDX-License-Identifier: GPL-3.0-only
// Run only through scripts/check_windows_safety.py. No SMU, drivers or workload processes.
using System.IO;
using CurveAlign.App.Presentation;
using CurveAlign.App.Startup;
using CurveAlign.Core;
using CurveAlign.Calculation.Engine;
using CurveAlign.Core.Configuration;
using CurveAlign.Core.Abstractions;
using CurveAlign.Core.Domain;
using CurveAlign.Core.Application;
using CurveAlign.Infrastructure.Execution;
using CurveAlign.Infrastructure.Persistence;
using CurveAlign.Infrastructure.Workload;

static void Expect(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
}

try
{
    await RunTests();
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}

static async Task RunTests()
{
    var defaults = new ProductSettings();
    Expect(defaults.CoFloorPreset == CoFloorPreset.Low && defaults.ToAlgorithmSettings().MinimumOffset == -20,
        "laptop default CO floor");
    Expect(SamplingProfiles.CoFloor(CoFloorPreset.Low) == -20 &&
        SamplingProfiles.CoFloor(CoFloorPreset.Medium) == -30 &&
        SamplingProfiles.CoFloor(CoFloorPreset.High) == -40, "laptop CO floor presets");
    var isolated = Path.Combine(AppContext.BaseDirectory, "synthetic", "CurveAlign", "Local");
    Expect(LocalPaths.Root == isolated && !Directory.Exists(isolated), "new isolated data directory");
    // Check task XML and snapshot identity without registering a task or touching hardware.
    var install = Path.Combine(isolated, "Test Install");
    var program = WindowsStartupTaskManager.ExecutablePath(install);
    var previous = Path.Combine(install, "CurveAlign.exe");
    Expect(Path.GetFileName(program) == "AMD-Ryzen-CurveAlign.exe" &&
        ProductInfo.Name == "CurveAlign", "renamed host with stable report identifier");
    var task = WindowsStartupTaskManager.BuildTaskXml(program);
    Expect(WindowsStartupTaskManager.ParseTaskXml(task, program).IsOperational, "new startup executable");
    Expect(!WindowsStartupTaskManager.ParseTaskXml(
        WindowsStartupTaskManager.BuildTaskXml(previous), program).IsOperational, "old startup task rejected");
    Expect(WindowsStartupTaskManager.MatchesInstallation(program.ToUpperInvariant(), install) &&
        !WindowsStartupTaskManager.MatchesInstallation(previous, install) &&
        !WindowsStartupTaskManager.MatchesInstallation(program, isolated) &&
        !WindowsStartupTaskManager.MatchesInstallation(null, install), "startup snapshot installation identity");
    LocalPaths.Prepare();
    var environment = new string('A', 64);
    var topology = new string('B', 64);
    const ulong minimum = 2560UL * 1024 * 1024;
    Expect(HeavyLoadController.CalculateExpectedAllocatedBytes(minimum, 8) == 128UL * 1024 * 1024,
        "minimum memory accepted");
    try
    {
        HeavyLoadController.CalculateExpectedAllocatedBytes(minimum - 1, 8);
        throw new Exception("Insufficient memory accepted.");
    }
    catch (InvalidOperationException) { Console.WriteLine("PASS insufficient memory"); }

    var store = new LastAppliedConfigurationStore(LocalPaths.LastApplied);
    var saved = new AppliedConfiguration
    {
        CpuManufacturer = "AuthenticAMD", CpuModel = "Ryzen 7 9800X3D",
        EnvironmentId = environment, PhysicalCoreCount = 2, LogicalProcessorCount = 4, CcdCount = 1,
        Offsets = new Dictionary<int, int> { [0] = -2, [1] = 0 },
        CoreToCcd = new Dictionary<int, int> { [0] = 0, [1] = 0 },
        FmaxMhz = 5200, ApplyFmax = true,
    };
    foreach (var existing in new[] { false, true })
    {
        if (existing) await store.SaveAsync(saved, CancellationToken.None);
        try
        {
            await store.SaveWithBootUpdateAsync(saved with { FmaxMhz = 5225 },
                _ => throw new IOException("Synthetic boot save failure."), CancellationToken.None);
            throw new Exception("Boot save failure ignored.");
        }
        catch (IOException)
        {
            var actual = await store.LoadAsync(CancellationToken.None);
            Expect(existing ? actual?.FmaxMhz == 5200 : actual is null, "undo linked cache update " + existing);
        }
    }

    foreach (var scenario in new[] {
        "custom", "custom-sweep", "custom-cancel", "custom-limit", "custom-wait-stop", "custom-invalid",
        "original", "standard", "split", "sweep", "dual", "ranking", "keep", "cancel-prompt", "measurement-timeout",
        "cancel-window", "sensor", "drift", "stale", "retry", "cancel-terminal", "cancel-standard",
        "sweet", "sweet-cancel", "sweet-wait-stop", "sweet-clamp", "sweet-reject", "sweet-unknown",
        "sweet-probe", "sweet-floor4250", "sweet-floor4300", "sweet-recheck",
        "sweet-drift", "sweet-limit", "sweet-late", "sweet-split", "sweet-invalid",
        "invalid", "preset", "stop-failure", "unverified"
    })
    {
        var sweet = scenario.StartsWith("sweet", StringComparison.Ordinal);
        var dual = scenario is "dual" or "sweet";
        var custom = scenario.StartsWith("custom-", StringComparison.Ordinal) || scenario == "custom";
        var sweep = scenario is "sweep" or "dual" or "custom-sweep";
        var search = scenario is "sweet-limit" or "custom-limit" or "custom-wait-stop" or "keep" or "cancel-prompt";
        var model = dual ? "Ryzen 9 9950X" : "Ryzen 7 9800X3D";
        var catalogFmax = StandardFmaxLookup.Resolve(model).FmaxMhz!.Value;
        var atCatalog = scenario is "custom-sweep" or "original" or "cancel-terminal" or "stop-failure" or "unverified";
        var cores = Enumerable.Range(0, dual ? 4 : 2)
            .Select(i => new CalculationCore(i, i / 2, [2 * i, 2 * i + 1], 1 + i % 2, i == 0, i == 1))
            .ToArray();
        var initial = new CalculationHardwareState(
            cores.ToDictionary(c => c.PhysicalCoreId, c => c.PhysicalCoreId == 0 ? 3 : -4),
            atCatalog ? catalogFmax : 5200);
        var cpu = new CalculationCpu(model,
            dual ? 2 : 1, cores.Length, cores.Length * 2, cores);
        var req = new CalculationStartRequest(Guid.NewGuid().ToString(),
            search ? CalculationMode.VoltageLimit : CalculationMode.Alignment, cpu, initial,
            new(defaults.MinimumCoOffset, 3000, 500, 100, 1500, 15, 10000, scenario == "ranking", true),
            sweep, custom ? catalogFmax + 150 : null, sweet,
            EnableSweetSpotUndervoltProbe: scenario is "sweet-probe" or "sweet-cancel" or "sweet-wait-stop");
        using var cancel = new CancellationTokenSource();
        var ports = new MemoryPorts(req, scenario, cancel);
        if (scenario == "preset")
        {
            var change = new Dictionary<int, int> { [0] = -5, [1] = -6 };
            try
            {
                await HardwareConfigurationApplier.ApplyAsync(ports, change, ports, 5225, cancel.Token,
                    beforeWrite: (co, mhz) => LocalHistory.BeginVerifiedChange(
                        "preset", change, initial.FmaxMhz, co, mhz));
                throw new Exception("Changed offsets accepted.");
            }
            catch (InvalidOperationException)
            {
                Expect(ports.Writes == 0 && !LocalHistory.RequiresReview, "CO drift before confirmation");
            }
            try
            {
                await HardwareConfigurationApplier.ApplyFmaxAsync(ports, 5225, cancel.Token,
                    mhz => LocalHistory.BeginVerifiedChange("fmax", null, 5250, null, mhz));
                throw new Exception("Changed FMax accepted.");
            }
            catch (InvalidOperationException)
            {
                Expect(ports.Writes == 0 && !LocalHistory.RequiresReview, "FMax drift before confirmation");
            }
            try
            {
                await HardwareConfigurationApplier.ApplyAsync(ports, initial.Offsets, ports, 5225, cancel.Token);
                throw new Exception("A positive target escaped validation.");
            }
            catch (ArgumentOutOfRangeException) { Expect(ports.Writes == 0, "reject positive target"); }
            try
            {
                await HardwareConfigurationApplier.ApplyAsync(ports, change, ports, 5225, cancel.Token,
                    (_, _) => throw new IOException("Synthetic write failure."));
                throw new Exception("Save failure ignored.");
            }
            catch (HardwareConfigurationApplyException ex)
            {
                Expect(ex.RollbackSucceeded && ex.InnerException is IOException && ports.Writes == 4 &&
                    ports.Offsets[0] == 3 && ports.Offsets[1] == -4 && ports.Fmax == initial.FmaxMhz,
                    "failed preset save restores positive baseline and FMax");
            }
            ports.DriftAfterFmax = true;
            try
            {
                await HardwareConfigurationApplier.ApplyAsync(ports, change, ports, 5225, cancel.Token);
                throw new Exception("CO drift during FMax write accepted.");
            }
            catch (HardwareConfigurationApplyException ex)
            {
                Expect(ex.RollbackSucceeded && ports.Offsets[0] == 3 && ports.Fmax == initial.FmaxMhz,
                    "CO verified again after FMax");
            }
            continue;
        }
        var executor = new CalculationHardwareExecutor(ports, ports, ports, ports,
            (_, _) => Task.CompletedTask, scenario is "split" or "sweet-split" ? null : ports);
        var prompts = 0;
        var waiting = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<T> PendingReply<T>(CancellationToken token)
        {
            waiting.SetResult(token);
            // Simulate a dialog that never replies, even when its owner cancels.
            return new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
        }
        Task<bool> Answer(AwaitUserDecisionDecision prompt, CancellationToken token)
        {
            prompts++;
            if (scenario == "cancel-prompt")
            {
                cancel.Cancel();
                throw new OperationCanceledException(token);
            }
            Expect(CalculationActionDeadlinePolicy.GetEvidenceDeadline(prompt, DateTimeOffset.UtcNow) is null,
                scenario + " no profile deadline");
            if (scenario == "custom-wait-stop")
                return PendingReply<bool>(token);
            return Task.FromResult(false);
        }
        Task<int?> SelectSweet(AwaitSweetSpotDecision prompt, CancellationToken token)
        {
            Expect(!ports.IsRunning && prompt.Report.CcdResults.Count == cpu.CcdCount,
                scenario + " idle at selection");
            Expect(CalculationActionDeadlinePolicy.GetEvidenceDeadline(prompt, DateTimeOffset.UtcNow) is null,
                scenario + " no sweet spot deadline");
            if (req.EnableSweetSpotUndervoltProbe)
            {
                Expect(prompt.Report.UsesProbe && prompt.Report.ProbeOffset == req.Settings.MinimumOffset &&
                    prompt.Report.CcdResults.All(c => c.ProbePoints?.Count == c.Points.Count),
                    scenario + " complete probe");
                Expect(ports.Offsets.Values.All(co => co == 0), scenario + " neutral CO at confirmation");
            }
            if (scenario == "sweet-wait-stop") return PendingReply<int?>(token);
            if (scenario == "sweet-clamp") Expect(prompt.Report.StopReason == "clamped", "verified clamp");
            if (scenario is "sweet-floor4250" or "sweet-floor4300")
                Expect(prompt.Report.StopReason == "clamped" &&
                    prompt.Report.MinimumScannedFmaxMhz == (scenario == "sweet-floor4250" ? 4250 : 4300),
                    scenario + " verified device floor");
            if (scenario == "sweet-reject") Expect(prompt.Report.StopReason == "write_rejected", "verified rejection");
            return Task.FromResult<int?>(scenario switch
            {
                "sweet-cancel" => null,
                "sweet-invalid" => 4711,
                _ => 4750,
            });
        }
        CalculationExecutionResult? result = null;
        Exception? failure = null;
        try
        {
            var run = executor.RunAsync(req, environment, topology, DateTimeOffset.UtcNow,
                Answer, ports, cancel.Token, sweet ? SelectSweet : null);
            if (scenario is "custom-wait-stop" or "sweet-wait-stop")
            {
                await Task.WhenAny(run, waiting.Task);
                Expect(waiting.Task.IsCompletedSuccessfully && !run.IsCompleted && !ports.IsRunning,
                    scenario + " waiting with workload stopped");
                var dialogToken = await waiting.Task;
                Expect(dialogToken.CanBeCanceled && !dialogToken.IsCancellationRequested,
                    scenario + " still pending");
                cancel.Cancel();
                Expect(dialogToken.IsCancellationRequested, scenario + " dialog notified");
                result = await run.WaitAsync(TimeSpan.FromSeconds(5));
            }
            else
                result = await run;
        }
        catch (Exception ex) { failure = ex; }

        Expect(!ports.IsRunning, scenario + " workload stopped");
        if (scenario == "stale")
        {
            Expect(failure is ArgumentException && ports.Writes == 0 && !LocalHistory.RequiresReview,
                "pre-run drift rejected before writes");
            continue;
        }
        if (scenario == "stop-failure")
        {
            Expect(failure is CalculationRecoveryException && LocalHistory.RequiresReview &&
                ports.FinalReads == 1 && ports.Offsets[0] == 3 && ports.Fmax == initial.FmaxMhz,
                "stop error blocks completion without rewriting a verified state");
            LocalHistory.ArchiveAfterReview();
            continue;
        }
        if (scenario == "unverified")
        {
            Expect(failure is CalculationRecoveryException && LocalHistory.RequiresReview &&
                ports.FinalReads == 2, "unverified recovery stays blocked");
            try
            {
                LocalHistory.RequireClear();
                throw new Exception("Missing recovery gate.");
            }
            catch (InvalidOperationException) { Console.WriteLine("PASS recovery gate"); }
            LocalHistory.ArchiveAfterReview();
            continue;
        }
        var expectedFmax = !sweet && !custom && result is { Result.ResultCode: null } ? catalogFmax : initial.FmaxMhz;
        Expect(ports.Offsets.OrderBy(p => p.Key).SequenceEqual(initial.Offsets.OrderBy(p => p.Key)) &&
            ports.Fmax == expectedFmax && !LocalHistory.RequiresReview, scenario + " restored");
        if (scenario is "sweet-cancel" or "sweet-wait-stop" or "sweet-unknown" or "sweet-drift" or "sweet-recheck" or "sweet-late" or "sweet-invalid")
        {
            var audit = LocalHistory.ReadSession(req.SessionId);
            if (scenario is "sweet-drift" or "sweet-recheck")
                Expect(failure is InvalidDataException && failure.Message.Contains(scenario == "sweet-recheck"
                    ? "target=4225, previous=4250, read=4250, confirmed=4300"
                    : "target=4225, previous=4250, read=4350", StringComparison.Ordinal),
                    scenario + " readback diagnostics");
            Expect(failure != null && result == null && audit.Session.LinkedProfiles == 0 &&
                audit.Session.Status == (scenario switch
                {
                    "sweet-wait-stop" or "sweet-cancel" => "cancelled",
                    _ => "aborted",
                }), scenario + " failed closed");
            continue;
        }
        if (scenario is "cancel-terminal" or "cancel-standard")
        {
            Expect(failure is OperationCanceledException &&
                ports.FinalReads == (atCatalog ? 1 : 2), scenario + " cancellation during restore");
            continue;
        }
        if (scenario is "custom-wait-stop" or "custom-cancel" or "cancel-prompt" or "measurement-timeout" or "cancel-window" or "sensor" or "drift")
        {
            Expect(scenario switch
            {
                "sensor" => failure is SensorException,
                "drift" => failure is InvalidOperationException,
                _ => failure is OperationCanceledException,
            }, scenario + " expected exception " + failure?.GetType().Name);
            var status = LocalHistory.ReadSession(req.SessionId).Session.Status;
            Expect(status == (scenario switch
            {
                "measurement-timeout" => "timeout",
                "custom-wait-stop" or "custom-cancel" or "cancel-prompt" or "cancel-window" => "cancelled",
                _ => "aborted",
            }), scenario + " audit state");
            Expect(ports.FinalReads == 1 && (!search || prompts == 1), scenario + " independent verification");
            continue;
        }
        if (failure is not null) throw new Exception(scenario, failure);
        var archive = LocalHistory.ReadSession(req.SessionId);
        if (scenario is "invalid" or "custom-invalid")
        {
            Expect(result?.Result.ResultCode == CalculationEngine.AllZeroAlignmentResultCode &&
                archive.Session.Status == "invalid" && archive.Session.LinkedProfiles == 0,
                "invalid results restore original hardware");
            continue;
        }
        Expect(result is { Result.ResultCode: null } && result.RestoredFmaxMhz == expectedFmax &&
            archive.Session.RestoredFmaxMhz == expectedFmax, scenario + " recorded target");
        if (sweet)
        {
            if (scenario == "sweet-probe")
                Expect(archive.Result?.SweetSpot is { UsesProbe: true } stored &&
                    stored.ProbeOffset == req.Settings.MinimumOffset &&
                    stored.CcdResults.All(c => c.ProbePoints?.Count > 0) && archive.Request.EnableSweetSpotUndervoltProbe,
                    "both V/F curves persisted");
            var profiles = LocalHistory.Profiles(environment).Where(p =>
                p.SourceReportPath?.StartsWith("session:" + req.SessionId + "/", StringComparison.Ordinal) == true).ToArray();
            Expect(archive.Result?.SweetSpot?.SelectedFmaxMhz == 4750 && archive.Session.TestFmaxMhz == 4750 &&
                profiles.Length > 0 && profiles.All(p => p.FmaxMhz == 4750 && p.ApplyFmax && p.Offsets.Count == cores.Length),
                scenario + " selected frequency and offsets persisted");
            Expect(archive.Steps.Any(s => s.Evidence is SweetSpotSelectionEvidence { SelectedFmaxMhz: 4750 }) &&
                archive.Steps.Where(s => s.Decision is MeasureVoltageWindowDecision m &&
                    m.Progress.StageCode != "fmax_sweet_spot_sweep").All(s =>
                    ((MeasureVoltageWindowDecision)s.Decision).FmaxMhz == 4750), scenario + " target carried forward");
            var boot = new LastAppliedConfigurationStore(Path.Combine(isolated, scenario + "-snapshot.bin"));
            await boot.SaveAsync(profiles[0] with { BootBackend = "Arca", BootExecutable = program }, CancellationToken.None);
            var snapshot = await boot.LoadAsync(CancellationToken.None);
            Expect(snapshot?.FmaxMhz == 4750 && snapshot.ApplyFmax &&
                snapshot.Offsets.OrderBy(p => p.Key).SequenceEqual(profiles[0].Offsets.OrderBy(p => p.Key)),
                scenario + " isolated boot snapshot");
            var destination = Path.Combine(AppContext.BaseDirectory, scenario + ".zip");
            await MainViewModel.ExportHistoryAsync(req.SessionId, destination);
            using var bundle = System.IO.Compression.ZipFile.OpenRead(destination);
            using var json = System.Text.Json.JsonDocument.Parse(bundle.GetEntry("result.json")!.Open());
            var session = json.RootElement.GetProperty("session");
            Expect(session.GetProperty("target_fmax_mhz").GetInt32() == 4750 &&
                session.GetProperty("sweet_spot").GetProperty("selected_fmax_mhz").GetInt32() == 4750 &&
                session.GetProperty("fmax_restore_source").GetString() == "pre_run", scenario + " exported report");
            if (scenario == "sweet-limit") Expect(prompts == 1, "sweet voltage limit");
            continue;
        }
        if (scenario != "split")
            Expect(ports.FinalReads == (scenario == "retry" ? 2 : 1), scenario + " final read count");
        if (custom)
        {
            var profiles = LocalHistory.Profiles(environment)
                .Where(p => p.SourceReportPath?.StartsWith("session:" + req.SessionId + "/", StringComparison.Ordinal) == true).ToList();
            Expect(profiles.Count > 0 && profiles.All(p => p.FmaxMhz == req.TargetFmaxMhz) &&
                archive.Session.TestFmaxMhz == req.TargetFmaxMhz &&
                archive.Request.TargetFmaxMhz == req.TargetFmaxMhz, scenario + " profiles and history");
            var destination = Path.Combine(AppContext.BaseDirectory, scenario + ".zip");
            await MainViewModel.ExportHistoryAsync(req.SessionId, destination);
            using var bundle = System.IO.Compression.ZipFile.OpenRead(destination);
            using var json = System.Text.Json.JsonDocument.Parse(bundle.GetEntry("result.json")!.Open());
            Expect(json.RootElement.GetProperty("session").GetProperty("test_fmax_mhz").GetInt32() == req.TargetFmaxMhz,
                scenario + " history re-export");
        }
        if (scenario is "standard" or "original" or "custom")
        {
            var session = MainViewModel.ConvertResult(result!, req,
                new CpuInfo("AuthenticAMD", cpu.Model, cpu.PhysicalCoreCount, cpu.LogicalProcessorCount, true),
                new SensorOption("test", "", "", "", null));
            Expect(session.FmaxRestoreSource == (custom ? "pre_run" : "local_catalog") &&
                session.RestoredFmaxMhz == expectedFmax && session.RestoredOriginalHardwareState == (custom || atCatalog),
                scenario + " report target");
            var blocked = Path.Combine(isolated, "obstruction");
            File.WriteAllText(blocked, "fixture");
            var writes = ports.Writes;
            try
            {
                await ReportWriter.WriteBundleAsync(session, blocked, null, CancellationToken.None);
                throw new Exception("Unexpected export success.");
            }
            catch (IOException)
            {
                Expect(!LocalHistory.RequiresReview && LocalHistory.ReadSession(req.SessionId).Session.Status == "complete",
                    scenario + " failed export retains history");
            }
            var files = await ReportWriter.WriteBundleAsync(session, Path.Combine(isolated, scenario),
                null, CancellationToken.None);
            Expect(File.Exists(files.Json) && File.Exists(files.SamplesCsv) && writes == ports.Writes,
                scenario + " subsequent export without hardware");
        }
        if (search) Expect(prompts == 1, "stop search and keep");
        if (sweep)
        {
            var steps = archive.Steps.Count(s => s.Decision is MeasureVoltageWindowDecision m &&
                m.Progress.StageCode == "curve_sweep");
            Expect(archive.Session.Checkpoints == 68 && steps == 136 * cpu.CcdCount,
                scenario + " windows and checkpoints");
            var rebuilt = LocalHistory.Tuning(cpu.Model, environment, topology, cpu.PhysicalCoreCount,
                cpu.CcdCount, catalogFmax);
            if (custom)
            {
                Expect(rebuilt.CurveSet == null && LocalHistory.Quality(cpu.Model, environment, topology,
                    cpu.PhysicalCoreCount, cpu.CcdCount, catalogFmax).SampleCount == 0,
                    "custom sweep isolated even when original equals standard");
                continue;
            }
            Expect(rebuilt.CurveSet?.Aligned.Points.Count == 17, scenario + " curve rebuild");
            var wrong = LocalHistory.Tuning(cpu.Model, environment, topology, cpu.PhysicalCoreCount,
                cpu.CcdCount, initial.FmaxMhz);
            Expect(wrong.CurveSet == null, scenario + " no off-grid curves");
        }
    }
    Expect(!File.Exists(LocalPaths.Boot) && !LocalHistory.RequiresReview, "no startup state");
}

sealed class MemoryPorts(CalculationStartRequest start, string scenario, CancellationTokenSource cancel)
    : ICurveOptimizerBackend, IFrequencyLimitBackend, ICombinedHardwareStateBackend,
      IVoltageProvider, IWorkloadController, IProgress<DecisionProgress>
{
    private int _core;
    private long _time;
    public bool DriftAfterFmax { get; set; }
    public int Writes { get; private set; }
    public int FinalReads { get; private set; }
    public Dictionary<int, int> Offsets { get; private set; } = start.InitialHardware.Offsets.ToDictionary();
    public int Fmax { get; private set; } = start.InitialHardware.FmaxMhz + (scenario == "stale" ? 25 : 0);
    public bool IsRunning { get; private set; }

    private bool _sweet;
    private bool _recheckFloor;
    public void Report(DecisionProgress p)
    {
        _core = p.PhysicalCoreId ?? 0;
        _sweet = p.StageCode == "fmax_sweet_spot_sweep";
    }
    public Task<CoreTopology> GetEnabledCoreMappingAsync(CancellationToken ct) =>
        Task.FromResult(CoreTopology.Create(start.Cpu.Cores.ToDictionary(
            c => c.PhysicalCoreId, c => c.LogicalProcessorIds.AsEnumerable())));
    public Task<IReadOnlyDictionary<int, int>> GetOffsetsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<int, int>>(Offsets.ToDictionary());
    public Task SetOffsetsAsync(IReadOnlyDictionary<int, int> offsets, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Offsets = offsets.ToDictionary();
        Writes++;
        return Task.CompletedTask;
    }
    public Task VerifyOffsetsAsync(IReadOnlyDictionary<int, int> offsets, CancellationToken ct) =>
        offsets.Count == Offsets.Count && offsets.All(pair => Offsets[pair.Key] == pair.Value)
            ? Task.CompletedTask : throw new InvalidOperationException("Verification mismatch.");
    public Task<int> GetFmaxAsync(CancellationToken ct) => Task.FromResult(Fmax);
    public Task SetFmaxAsync(int mhz, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_sweet && mhz == 4325)
        {
            if (scenario == "sweet-unknown") throw new BackendException("synthetic transport failure");
            if (scenario == "sweet-clamp") return Task.CompletedTask;
            if (scenario == "sweet-reject") throw new BackendException("rejection",
                new CurveAlign.Infrastructure.Smu.FmaxRejectedException(mhz, new InvalidOperationException()));
        }
        if (_sweet && mhz == 4275 && scenario == "sweet-floor4300") mhz = 4300;
        if (_sweet && mhz == 4225)
        {
            if (scenario is "sweet-floor4250" or "sweet-recheck") mhz = 4250;
            _recheckFloor = scenario == "sweet-recheck";
            if (scenario == "sweet-drift") mhz = 4350;
        }
        if (!_sweet && scenario == "sweet-late" && mhz == 4750) mhz += 25;
        Fmax = mhz;
        if (DriftAfterFmax)
        {
            Offsets[0]++;
            DriftAfterFmax = false;
        }
        Writes++;
        return Task.CompletedTask;
    }
    public Task<HardwareControlState> ReadHardwareStateAsync(CancellationToken ct)
    {
        var fmax = Fmax;
        // The positive initial offset distinguishes restoration from every measurement.
        if (Writes > 0 && Offsets[0] > 0)
        {
            FinalReads++;
            if (scenario is "cancel-terminal" or "cancel-standard") cancel.Cancel();
            if (scenario == "unverified" || (scenario == "retry" && FinalReads == 1)) fmax += 25;
        }
        else if (_recheckFloor && _sweet && fmax == 4250) fmax = 4300;
        else if (scenario == "drift" && _time != 0) fmax += 25;
        return Task.FromResult(new HardwareControlState(Offsets.ToDictionary(), fmax));
    }
    public async Task<HardwareControlState> ApplyAndReadHardwareStateAsync(
        IReadOnlyDictionary<int, int>? offsets, int? mhz, CancellationToken ct)
    {
        if (offsets != null) await SetOffsetsAsync(offsets, ct);
        if (mhz != null) await SetFmaxAsync(mhz.Value, ct);
        return new HardwareControlState(Offsets.ToDictionary(), Fmax);
    }
    public Task InitializeAsync(CancellationToken ct) => Task.CompletedTask;
    public Task<IReadOnlyList<VoltageSensor>> EnumerateVoltageSensorsAsync(CancellationToken ct) =>
        throw new NotSupportedException();
    public Task SelectSensorAsync(string id, CancellationToken ct) => throw new NotSupportedException();
    public Task<long> PrepareMeasurementWindowAsync(CancellationToken ct) => Task.FromResult(_time);
    public Task<VoltageSample> ReadVoltageAsync(CancellationToken ct)
    {
        if (scenario is "cancel-window" or "custom-cancel") cancel.Cancel();
        // Simulate expiry inside a measurement without waiting for the real grace period.
        if (scenario == "measurement-timeout") throw new OperationCanceledException(ct);
        ct.ThrowIfCancellationRequested();
        if (scenario == "sensor") throw new SensorException("Synthetic sensor loss.");
        _time += 100_000_000;
        return Task.FromResult(new VoltageSample(_time, DateTimeOffset.UtcNow,
            1.1 + (scenario is "invalid" or "custom-invalid" ? 0 : _core * 0.025) + Offsets[_core] * 0.005, "test", "memory"));
    }
    public Task StartAsync(int id, CancellationToken ct)
    {
        IsRunning = true;
        return Task.CompletedTask;
    }
    public Task StopAsync(CancellationToken ct)
    {
        IsRunning = false;
        if (scenario == "stop-failure" && Writes > 0)
            throw new InvalidOperationException("Synthetic workload stop failure.");
        return Task.CompletedTask;
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
