// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using CurveAlign.Calculation.Engine;
using Xunit;
using static CurveAlign.Tests.SweetSpotFixture;

namespace CurveAlign.Tests;

public sealed class SweetSpotEngineTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FloorTruncatesLowerRange(bool rejected)
    {
        var step = Scan(Request(), m => m.FmaxMhz != 4300 ? Evidence(m) :
            rejected ? new FmaxWriteRejectedEvidence(m.Token, 4300, 4325, m.Offsets,
                m.PhysicalCoreId, m.LogicalProcessorId) : Evidence(m) with { ActualFmaxMhz = 4325 });
        var report = Prompt(step).Report;
        Assert.Equal(rejected ? "write_rejected" : "clamped", report.StopReason);
        Assert.Equal(4325, report.MinimumScannedFmaxMhz);
        Assert.Equal(4725, Prompt(step).DefaultFmaxMhz);
        Assert.All(report.CcdResults[0].Points, point => Assert.True(point.ActualFmaxMhz >= 4325));
    }

    [Theory]
    [InlineData(4100)]
    [InlineData(4250)]
    [InlineData(4300)]
    [InlineData(4325)]
    public void LaptopFloorKeepsBothCcdCurvesInOnePass(int floor)
    {
        int count = (Standard - floor) / 25 + 1;
        var step = Scan(Laptop(), m =>
        {
            Assert.Equal(Standard - 25 * ((int)(m.Sequence - 1) / 4), m.FmaxMhz);
            if (m.FmaxMhz >= floor)
                return LaptopEvidence(m);
            Assert.Equal(count * 4 + 1, m.Sequence);
            return Evidence(m) with { ActualFmaxMhz = floor, Samples = [] };
        });
        var prompt = Prompt(step);
        Assert.Equal("clamped", prompt.Report.StopReason);
        Assert.Equal(floor, prompt.Report.MinimumScannedFmaxMhz);
        Assert.Equal(2, prompt.Report.CcdResults.Count);
        Assert.All(prompt.Report.CcdResults, ccd =>
        {
            Assert.Equal(Enumerable.Range(0, count).Select(i => floor + i * 25),
                ccd.Points.Select(p => p.ActualFmaxMhz));
            Assert.True(ccd.Points[^1].IsSaturated);
        });
        Assert.All(prompt.Report.Recommendations, r => Assert.InRange(r.FmaxMhz, floor + 25, 5025));
        var next = Engine.Advance(step.State, new SweetSpotSelectionEvidence(prompt.Token, true, prompt.DefaultFmaxMhz + 25));
        Assert.Equal(prompt.DefaultFmaxMhz + 25, Assert.IsType<MeasureVoltageWindowDecision>(next.Decision).FmaxMhz);
    }

    [Theory]
    [InlineData(4200)]
    [InlineData(4350)]
    [InlineData(4240)]
    public void InvalidFloorReadbacksStillAbort(int actual)
    {
        var step = Scan(Request(), m => m.FmaxMhz == 4225
            ? Evidence(m) with { ActualFmaxMhz = actual } : Evidence(m));
        Assert.Equal("fmax_readback_mismatch", AssertRestored(step).ReasonCode);
    }

    [Fact]
    public void ChangesBetweenCcdsCannotBeMistakenForFloor()
    {
        var step = Scan(Laptop(), m => m.FmaxMhz == 4300 && m.PhysicalCoreId == 1
            ? Evidence(m) with { ActualFmaxMhz = 4325 } : Evidence(m));
        Assert.Equal("fmax_readback_mismatch", AssertRestored(step).ReasonCode);
    }

    [Theory]
    [InlineData(CalculationMode.Alignment, null, false)]
    [InlineData(CalculationMode.Alignment, 4750, true)]
    [InlineData(CalculationMode.VoltageLimit, 4700, false)]
    public void SelectionFlowsThroughSearchAndConfiguration(CalculationMode mode, int? selected, bool legacySweep)
    {
        var step = Scan(Request() with { Mode = mode, MeasureCurveSweep = legacySweep });
        var prompt = Prompt(step);
        int expected = selected ?? prompt.DefaultFmaxMhz;
        step = Engine.Advance(step.State, new SweetSpotSelectionEvidence(prompt.Token, true, selected));
        Assert.Equal("zero_offset_baseline", step.Decision.Progress.StageCode);
        var stages = new HashSet<string>();
        while (step.Decision is not CompleteDecision)
        {
            Assert.True(step.Decision.Sequence < 1000);
            stages.Add(step.Decision.Progress.StageCode);
            if (step.Decision is AwaitUserDecisionDecision limit)
                step = Engine.Advance(step.State, new UserDecisionEvidence(limit.Token, false));
            else
            {
                var m = Assert.IsType<MeasureVoltageWindowDecision>(step.Decision);
                if (m.Progress.StageCode != "curve_sweep")
                    Assert.Equal(expected, m.FmaxMhz);
                step = Engine.Advance(step.State, Evidence(m));
            }
        }
        var done = Assert.IsType<CompleteDecision>(step.Decision);
        Assert.Contains("alignment", stages);
        if (mode == CalculationMode.VoltageLimit)
            Assert.Contains("voltage_limit", stages);
        Assert.Null(done.Result.ResultCode);
        Assert.Equal(expected, done.Result.EffectiveFmaxMhz);
        Assert.Equal(expected, done.Result.SweetSpot!.SelectedFmaxMhz);
        Assert.Equal(Original, done.RestoreFmaxMhz);
        Assert.NotEmpty(done.Result.Configurations);
        Assert.All(done.Result.Configurations, config =>
        {
            Assert.Equal(expected, config.FmaxMhz);
            Assert.Equal(2, config.Offsets.Count);
        });
        if (legacySweep)
            Assert.Equal(Enumerable.Range(-8, 17).Select(i => expected + 25 * i),
                done.Result.ContributionCheckpoints.Select(p => p.FmaxMhz).Distinct().Order());
    }

    [Fact]
    public void ProfileWaitIsUnlimitedButMeasurementIncludesSettleSamplesAndGrace()
    {
        var issued = DateTimeOffset.UnixEpoch;
        var prompt = new AwaitUserDecisionDecision("test", 1, new("voltage_limit_decision", 90),
            "next_profile", 1100000, 1090000);
        Assert.True(CalculationActionDeadlinePolicy.RequiresEvidence(prompt));
        Assert.Null(CalculationActionDeadlinePolicy.GetEvidenceDeadline(prompt, issued));
        var measurement = Assert.IsType<MeasureVoltageWindowDecision>(Engine.Start(Request()).Decision);
        var expected = issued.AddMilliseconds(measurement.SettleMilliseconds +
            (measurement.SampleCount - 1) * measurement.SampleIntervalMilliseconds + 60000);
        Assert.Equal(expected, CalculationActionDeadlinePolicy.GetEvidenceDeadline(measurement, issued));
    }

    [Fact]
    public void PromptRoundTripsWithoutDeadlineAndSupportsCancellation()
    {
        var step = Scan(Request());
        var decision = JsonSerializer.Deserialize<EngineDecision>(JsonSerializer.Serialize(step.Decision))!;
        var prompt = Assert.IsType<AwaitSweetSpotDecision>(decision);
        Assert.True(CalculationActionDeadlinePolicy.RequiresEvidence(prompt));
        Assert.Null(CalculationActionDeadlinePolicy.GetEvidenceDeadline(prompt, DateTimeOffset.UnixEpoch));
        AssertRestored(Engine.Cancel(step.State, CalculationCancellationReasons.ExecutorFailure));
        AssertRestored(Engine.Cancel(step.State, CalculationCancellationReasons.UserCancelled));
        CalculationEvidence decline = new SweetSpotSelectionEvidence(prompt.Token, false);
        var evidence = JsonSerializer.Deserialize<CalculationEvidence>(JsonSerializer.Serialize(decline))!;
        AssertRestored(Engine.Advance(step.State, evidence));
        AssertRestored(Engine.Advance(step.State, new SweetSpotSelectionEvidence("stale", true)));
        var selected = new SweetSpotSelectionEvidence(prompt.Token, true);
        var next = Engine.Advance(step.State, selected);
        AssertRestored(Engine.Advance(next.State, selected));
        var m = Assert.IsType<MeasureVoltageWindowDecision>(next.Decision);
        AssertRestored(Engine.Advance(next.State, Evidence(m) with { ActualFmaxMhz = Standard }));
    }

    [Theory]
    [InlineData(3975)]
    [InlineData(4710)]
    [InlineData(5250)]
    [InlineData(Standard)]
    public void RejectsOutOfRangeUnalignedOrLimitedSelection(int selected)
    {
        var step = Scan(Request(), m => Evidence(m) with
            { EffectiveFrequencyMhz = m.FmaxMhz == Standard ? 4000 : m.FmaxMhz });
        AssertRestored(Engine.Advance(step.State, new SweetSpotSelectionEvidence(step.Decision.Token, true, selected)));
    }

    [Fact]
    public void MissingOrUnverifiedEvidenceCannotMasqueradeAsFloor()
    {
        var first = Engine.Start(Request());
        var m = Assert.IsType<MeasureVoltageWindowDecision>(first.Decision);
        var e = Evidence(m);
        AssertRestored(Engine.Advance(first.State, e with { ActualFmaxMhz = Original }));
        AssertRestored(Engine.Advance(first.State, e with { ActualFmaxMhz = null }));
        AssertRestored(Engine.Advance(first.State, e with { ActualOffsets = Request().InitialHardware.Offsets }));
        AssertRestored(Engine.Advance(first.State, e with { Token = "wrong" }));
        AssertRestored(Engine.Advance(first.State, e with { PhysicalCoreId = 1 }));
        AssertRestored(Engine.Advance(first.State, e with { EffectiveFrequencyMhz = double.NaN }));
        var half = Engine.Advance(first.State, e);
        AssertRestored(Engine.Cancel(half.State, CalculationCancellationReasons.UserCancelled));
        var repeated = Assert.IsType<MeasureVoltageWindowDecision>(half.Decision);
        AssertRestored(Engine.Advance(half.State, Evidence(repeated) with { ActualFmaxMhz = Original }));
        AssertRestored(Scan(Request(), x => x.FmaxMhz == 5125
            ? Evidence(x) with { ActualFmaxMhz = 5250 } : Evidence(x)));
    }

    [Fact]
    public void FewerThanThreeValidPointsAborts()
    {
        var step = Scan(Request(), m => Evidence(m) with
            { EffectiveFrequencyMhz = m.FmaxMhz > 4025 ? 3000 : m.FmaxMhz });
        Assert.Equal("sweet_spot_insufficient_points", AssertRestored(step).ReasonCode);
    }

    [Fact]
    public void AutomaticAndManualRequestsAreMutuallyExclusive()
    {
        Assert.Throws<ArgumentException>(() => Engine.Start(Request() with { TargetFmaxMhz = 4800 }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Engine.Start(Request() with { SweetSpotMinimumFrequencyRatio = 1.1 }));
    }

    private static AbortDecision AssertRestored(CalculationTransition step)
    {
        var abort = Assert.IsType<AbortDecision>(step.Decision);
        Assert.Equal(Original, abort.RestoreFmaxMhz);
        Assert.Equal(Request().InitialHardware.Offsets, abort.RestoreOffsets);
        return abort;
    }
}
