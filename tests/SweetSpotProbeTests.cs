// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using CurveAlign.Calculation.Engine;
using CurveAlign.Core.Configuration;
using Xunit;
using static CurveAlign.Tests.SweetSpotFixture;

namespace CurveAlign.Tests;

public sealed class SweetSpotProbeTests
{
    private static CalculationTransition RunProbe(CalculationStartRequest request,
        Func<MeasureVoltageWindowDecision, VoltageWindowEvidence> sample)
    {
        var step = Engine.Start(request with { EnableSweetSpotUndervoltProbe = true });
        var progress = 0d;
        while (step.Decision is MeasureVoltageWindowDecision m)
        {
            Assert.InRange(m.Sequence, 1, 600);
            Assert.Equal("fmax_sweet_spot_sweep", m.Progress.StageCode);
            Assert.InRange(m.Progress.ProgressPercent, progress, 4.8);
            progress = m.Progress.ProgressPercent;
            Assert.All(m.Offsets.Values, value => Assert.Equal(m.Progress.CurrentOffset, value));
            step = Engine.Advance(step.State, sample(m));
        }
        return step;
    }

    [Theory]
    [InlineData(-20)]
    [InlineData(-30)]
    [InlineData(-40)]
    [InlineData(-10)]
    [InlineData(-37)]
    [InlineData(-50)]
    public void ProbeUsesCommonBoundsAndResetsForAlignment(int minimum)
    {
        var request = Laptop();
        var targets = new List<int>();
        var step = RunProbe(request with { Settings = request.Settings with { MinimumOffset = minimum } }, m =>
        {
            int f = m.FmaxMhz!.Value;
            if (m.Progress.CurrentOffset == 0)
            {
                Assert.True(m.Progress.ProgressPercent < 2.4);
                if (f == 4300)
                    return Evidence(m) with { ActualFmaxMhz = 4325, Samples = [] };
                // CCD 1 alone saturates at the top. CCD 0 alone is limited at the bottom.
                return m.PhysicalCoreId == 1 ? LaptopEvidence(m) :
                    Evidence(m) with { EffectiveFrequencyMhz = f == 4325 ? 3800 : f };
            }
            Assert.Equal(minimum, m.Progress.CurrentOffset);
            if (targets.Count == 0)
                Assert.Equal(2.4, m.Progress.ProgressPercent);
            targets.Add(f);
            return Evidence(m, 920000 + (f - 4350) * 200);
        });
        var prompt = Prompt(step);
        var report = prompt.Report;
        Assert.Equal(Enumerable.Range(0, 30).SelectMany(i => Enumerable.Repeat(5075 - 25 * i, 4)), targets);
        Assert.Equal(4325, report.MinimumScannedFmaxMhz);
        Assert.Equal("clamped", report.StopReason);
        Assert.True(report.UsesProbe);
        Assert.Equal(minimum, report.ProbeOffset);
        Assert.All(report.CcdResults, c =>
        {
            Assert.Equal(37, c.Points.Count);
            Assert.Equal(30, c.ProbePoints!.Count);
            Assert.Equal(20, c.ProbePoints[^1].SlopeMvPer100Mhz);
        });
        Assert.Null(SweetSpotPolicy.Preview(report, SweetSpotPreset.Balanced, 5100));
        var invalid = Engine.Advance(step.State, new SweetSpotSelectionEvidence(prompt.Token, true, 5100));
        Assert.IsType<AbortDecision>(invalid.Decision);
        var next = Engine.Advance(step.State, new SweetSpotSelectionEvidence(prompt.Token, true, 4850));
        var baseline = Assert.IsType<MeasureVoltageWindowDecision>(next.Decision);
        Assert.Equal("zero_offset_baseline", baseline.Progress.StageCode);
        Assert.Equal(4850, baseline.FmaxMhz);
        Assert.All(baseline.Offsets.Values, co => Assert.Equal(0, co));
    }

    [Theory]
    [InlineData(0, 4675)]
    [InlineData(100, 4675)]
    [InlineData(120, 4425)]
    public void QuietSnapsOnlyAcrossStepsStrictlyBelowThreeMillivolts(int slope, int quiet)
    {
        var step = RunProbe(Request(), m =>
        {
            int f = m.FmaxMhz!.Value;
            return m.Progress.CurrentOffset == 0 ? Evidence(m) :
                Evidence(m, 900000 + slope * (Math.Min(f, 4675) - 4000) + 700 * Math.Max(0, f - 4675));
        });
        var report = Prompt(step).Report;
        var curve = Assert.Single(report.CcdResults);
        Assert.Equal(4675, curve.KneeFmaxMhz);
        Assert.Equal(quiet, report.Recommendations.Single(r => r.Preset == SweetSpotPreset.Quiet).FmaxMhz);
        Assert.Equal(4675, Prompt(step).DefaultFmaxMhz);
        Assert.True(report.Recommendations.Select(r => r.FmaxMhz).SequenceEqual(
            report.Recommendations.Select(r => r.FmaxMhz).Order()));
        foreach (var pick in report.Recommendations)
        {
            Assert.Equal(pick, SweetSpotPolicy.Preview(report, pick.Preset, pick.FmaxMhz));
            var target = curve.ProbePoints!.Single(p => p.ActualFmaxMhz == pick.FmaxMhz);
            Assert.Equal((1422500 - target.VoltageMicrovolts) / 1000, pick.VoltageReductionMv);
            Assert.Equal(target.MarginalPowerCost, pick.MarginalPowerCost);
        }
        var manual = SweetSpotPolicy.Preview(report, SweetSpotPreset.Balanced, 4700)!;
        Assert.Equal(curve.ProbePoints!.Single(p => p.ActualFmaxMhz == 4700).MarginalPowerCost,
            manual.MarginalPowerCost);
        Assert.NotEqual(curve.Points.Single(p => p.ActualFmaxMhz == 4700).MarginalPowerCost,
            manual.MarginalPowerCost);
        double volts = (900000 + 675 * slope + 17500) / 1e6;
        Assert.Equal((1.4225 - volts) * 1000, manual.VoltageReductionMv!.Value, 7);
        Assert.Equal(100 * (1 - Math.Pow(volts / 1.4225, 2) * 4700 / Standard),
            manual.DynamicPowerReductionPercent!.Value, 7);
    }

    [Theory]
    [InlineData(3, 175000, 4725, 4825)] // Already 100 MHz apart at 1.35 times the median.
    [InlineData(3, 200000, 4750, 4950)] // Plenty of headroom, cap the lift at 200 MHz.
    [InlineData(8, 225000, 4925, 5025)] // The next point exceeds 5.5× before the halfway mark.
    public void SmoothProbeSeparatesPerformanceFromBalanced(
        int exponent, int curvature, int expectedBalanced, int expectedPerformance)
    {
        var report = Prompt(RunProbe(Request(), m =>
        {
            if (m.Progress.CurrentOffset == 0)
                return Evidence(m);
            int delta = m.FmaxMhz!.Value - 4000;
            double x = delta / (double)(Standard - 4000);
            return Evidence(m, 900000 + 150 * delta + (int)Math.Round(curvature * Math.Pow(x, exponent)));
        })).Report;
        Assert.True(report.UsesProbe);
        var presets = report.Recommendations.ToDictionary(r => r.Preset, r => r.FmaxMhz);
        Assert.Equal(expectedBalanced, presets[SweetSpotPreset.Balanced]);
        Assert.Equal(expectedPerformance, presets[SweetSpotPreset.Performance]);
        Assert.True(presets[SweetSpotPreset.Quiet] < expectedBalanced);
        Assert.InRange(expectedPerformance - expectedBalanced, 100, 200);
        Assert.True(SweetSpotPolicy.Preview(report, SweetSpotPreset.Performance, expectedPerformance)!
            .MarginalPowerCost <= 5.5);
        if (exponent == 8)
            Assert.True(SweetSpotPolicy.Preview(report, SweetSpotPreset.Performance, expectedPerformance + 25)!
                .MarginalPowerCost > 5.5);
    }

    [Theory]
    [InlineData(5050, 225, 5050)] // Only 175 MHz left. Keep the slope-based stop.
    [InlineData(5025, 225, 5125)] // Exactly 200 MHz left. Use half.
    [InlineData(4950, 225, 5075)] // Halfway between samples. Prefer the lower one.
    [InlineData(5025, 550, 5075)] // Spacing cannot cross the high-cost tail.
    [InlineData(4950, 550, 5000)]
    public void PerformanceSpacingRespectsRemainingHeadroom(int knee, int rise, int expected)
    {
        var report = Prompt(RunProbe(Request(), m =>
        {
            int f = m.FmaxMhz!.Value;
            return m.Progress.CurrentOffset == 0 ? Evidence(m) :
                Evidence(m, 900000 + 150 * (f - 4000) + rise * Math.Max(0, f - knee));
        })).Report;
        Assert.Equal(knee, report.Recommendations.Single(r => r.Preset == SweetSpotPreset.Balanced).FmaxMhz);
        Assert.Equal(expected, report.Recommendations.Single(r => r.Preset == SweetSpotPreset.Performance).FmaxMhz);
    }

    [Fact]
    public void LiftedProbeSnapsBeforeCombiningTheTwoCcds()
    {
        var prompt = Prompt(RunProbe(Laptop(), m =>
        {
            if (m.Progress.CurrentOffset == 0)
                return Evidence(m);
            int f = m.FmaxMhz!.Value;
            // Both lift to 4925. CCD 0 has two more flat steps, CCD 1 only one.
            int plateau = Math.Clamp(f - 4925, 0, m.PhysicalCoreId == 0 ? 50 : 25);
            return Evidence(m, 1_000_000 + 150 * (f - 4000) + 45 * Math.Max(0, f - 4725) - 195 * plateau);
        }));
        var report = prompt.Report;
        Assert.True(report.UsesProbe);
        Assert.All(report.CcdResults, c => Assert.Equal(4725, c.KneeFmaxMhz));
        Assert.Equal([4975, 4950], report.CcdResults.Select(c =>
            c.Recommendations.Single(r => r.Preset == SweetSpotPreset.Balanced).FmaxMhz));
        Assert.Equal(1, report.LimitingCcdId);
        Assert.Equal(4950, prompt.DefaultFmaxMhz);
        Assert.Equal([4675, 4950, 5225], report.Recommendations.Select(r => r.FmaxMhz));
    }

    [Fact]
    public void SnappingCannotBridgeALimitedPointOrExceedTheWeakerCcd()
    {
        var report = Prompt(RunProbe(Laptop(), m =>
        {
            int f = m.FmaxMhz!.Value;
            return m.Progress.CurrentOffset == 0 ? Evidence(m) :
                Evidence(m, 900000 + 700 * Math.Max(0, f - 4675)) with
                { EffectiveFrequencyMhz = m.PhysicalCoreId == 1 && f == 4575 ? 4000 : f };
        })).Report;
        var quiet = report.Recommendations.Single(r => r.Preset == SweetSpotPreset.Quiet);
        Assert.Equal(4550, quiet.FmaxMhz);
        Assert.Equal(1, quiet.LimitingCcdId);
        Assert.Null(SweetSpotPolicy.Preview(report, quiet.Preset, 4575));
    }

    [Fact]
    public void OneInsufficientProbeFallsBackOnBothCcdsWithoutLosingSamples()
    {
        var baseline = Prompt(Scan(Laptop())).Report;
        var measured = Prompt(RunProbe(Laptop(), m =>
            m.Progress.CurrentOffset == 0 ? Evidence(m) :
                Evidence(m, 910000) with
                { EffectiveFrequencyMhz = m.PhysicalCoreId == 1 && m.FmaxMhz > 4025 ? 3000 : m.FmaxMhz })).Report;
        var report = JsonSerializer.Deserialize<SweetSpotResult>(JsonSerializer.Serialize(measured))!;
        Assert.False(report.UsesProbe);
        Assert.Equal(Laptop().Settings.MinimumOffset, report.ProbeOffset);
        Assert.All(report.CcdResults, c => Assert.Equal(50, c.ProbePoints!.Count));
        Assert.Equal(baseline.Recommendations.ToArray(), report.Recommendations.ToArray());
        Assert.Equal(SweetSpotPolicy.Preview(baseline, SweetSpotPreset.Balanced, 4750),
            SweetSpotPolicy.Preview(report, SweetSpotPreset.Balanced, 4750));
    }

    [Fact]
    public void ProbeFloorCanStopEarlyAndInvalidOffsetReadbackStillAborts()
    {
        var step = RunProbe(Request(), m => m.Progress.CurrentOffset < 0 && m.FmaxMhz == 5175
            ? Evidence(m) with { ActualFmaxMhz = 5200, Samples = [] } : Evidence(m));
        var report = Prompt(step).Report;
        Assert.False(report.UsesProbe);
        Assert.Equal(2, report.CcdResults[0].ProbePoints!.Count);
        var failed = RunProbe(Request(), m => m.Progress.CurrentOffset < 0
            ? Evidence(m) with { ActualOffsets = Request().InitialHardware.Offsets } : Evidence(m));
        var abort = Assert.IsType<AbortDecision>(failed.Decision);
        Assert.Equal("offset_readback_mismatch", abort.ReasonCode);
        Assert.Equal(Original, abort.RestoreFmaxMhz);
        Assert.Equal(Request().InitialHardware.Offsets, abort.RestoreOffsets);
    }

    [Fact]
    public void LegacyReportWithoutCostsDeserializesAndPreviewsWithoutInventingCost()
    {
        var report = Prompt(Scan(Request())).Report;
        var curve = Assert.Single(report.CcdResults);
        var presets = report.Recommendations.Select(r => r with { MarginalPowerCost = null }).ToArray();
        var legacy = report with
        {
            Recommendations = presets,
            CcdResults = [curve with
            {
                Points = curve.Points.Select(p => p with { MarginalPowerCost = null }).ToArray(),
                Recommendations = presets
            }]
        };
        string json = JsonSerializer.Serialize(legacy);
        Assert.DoesNotContain("MarginalPowerCost", json, StringComparison.Ordinal);
        var restored = JsonSerializer.Deserialize<SweetSpotResult>(json)!;
        Assert.All(restored.CcdResults[0].Points, p => Assert.Null(p.MarginalPowerCost));
        Assert.All(restored.Recommendations, r =>
        {
            Assert.Null(r.MarginalPowerCost);
            Assert.Equal(r, SweetSpotPolicy.Preview(restored, r.Preset, r.FmaxMhz));
        });
    }

    [Fact]
    public void LegacyProtocolIsSinglePassWhileNewPreferencesDefaultOn()
    {
        Assert.True(JsonSerializer.Deserialize<ProductSettings>("{}")!.EnableSweetSpotUndervoltProbe);
        Assert.False(JsonSerializer.Deserialize<ProductSettings>(
            """{"enable_sweet_spot_undervolt_probe":false}""")!.EnableSweetSpotUndervoltProbe);
        var json = JsonSerializer.Serialize(Request());
        Assert.DoesNotContain("EnableSweetSpotUndervoltProbe", json, StringComparison.Ordinal);
        var request = JsonSerializer.Deserialize<CalculationStartRequest>(json)!;
        Assert.False(request.EnableSweetSpotUndervoltProbe);
        var reportJson = JsonSerializer.Serialize(Prompt(Scan(request)).Report);
        Assert.DoesNotContain("Probe", reportJson, StringComparison.Ordinal);
        var report = JsonSerializer.Deserialize<SweetSpotResult>(reportJson)!;
        Assert.Null(report.ProbeOffset);
        Assert.Null(Assert.Single(report.CcdResults).ProbePoints);
        Assert.Equal(350, SweetSpotPolicy.Preview(report, SweetSpotPreset.Balanced, 4725)!.VoltageReductionMv);
    }
}
