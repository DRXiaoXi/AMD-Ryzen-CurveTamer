// SPDX-License-Identifier: GPL-3.0-only
using CurveAlign.Calculation.Engine;
using CurveAlign.Core.Configuration;
using Xunit;
using static CurveAlign.Tests.SweetSpotFixture;

namespace CurveAlign.Tests;

public sealed class SweetSpotPolicyTests
{
    [Theory]
    [InlineData(5200, 4000, 49)]
    [InlineData(5225, 4000, 50)]
    [InlineData(4600, 4000, 25)]
    [InlineData(4500, 3900, 25)]
    [InlineData(4200, 3600, 25)]
    [InlineData(1500, 1000, 21)]
    public void SweepIncludesBothBounds(int standard, int floor, int count)
    {
        var plan = SweetSpotPolicy.BuildSweetSpotSweep(standard);
        Assert.Equal(count, plan.Count);
        Assert.Equal(standard, plan[0]);
        Assert.Equal(floor, plan[^1]);
        Assert.All(plan, f => Assert.Equal(0, f % 25));
        for (int i = 1; i < plan.Count; i++)
            Assert.Equal(plan[i - 1] - 25, plan[i]);
    }

    [Fact]
    public void KnownKneeAndSlidingSlopesYieldCorrectBenefits()
    {
        var prompt = Prompt(Scan(Request()));
        var curve = Assert.Single(prompt.Report.CcdResults);
        Assert.Equal(4725, curve.KneeFmaxMhz);
        Assert.Equal(4725, prompt.DefaultFmaxMhz);
        Assert.False(prompt.Report.NoDistinctKnee);
        Assert.Equal(50, curve.Points.Count);
        Assert.Equal(50, curve.Points.Select(p => p.ActualFmaxMhz).Distinct().Count());
        Assert.Equal(10, curve.Points.Single(p => p.ActualFmaxMhz == 4725).SlopeMvPer100Mhz);
        Assert.Equal(25, curve.Points.Single(p => p.ActualFmaxMhz == 4750).SlopeMvPer100Mhz);
        Assert.Null(curve.Points[0].SlopeMvPer100Mhz);
        var balanced = prompt.Report.Recommendations.Single(r => r.Preset == SweetSpotPreset.Balanced);
        Assert.Equal(500, balanced.FrequencyReductionMhz);
        Assert.Equal(100d * 500 / Standard, balanced.FrequencyReductionPercent, 8);
        Assert.Equal(350, balanced.VoltageReductionMv);
        Assert.Equal(100 * (1 - Math.Pow(1.0725 / 1.4225, 2) * 4725 / Standard),
            balanced.DynamicPowerReductionPercent!.Value, 8);
    }

    [Fact]
    public void DualCcdUsesLowerConstraintPerPreset()
    {
        var report = Prompt(Scan(Request(dual: true), m =>
        {
            int f = m.FmaxMhz!.Value;
            int knee = m.PhysicalCoreId == 0 ? 5225 : 5025;
            return Evidence(m, 1_000_000 + 100 * (f - 4000) + Math.Max(0, f - knee) * 600);
        })).Report;
        Assert.Equal(1, report.LimitingCcdId);
        Assert.Equal(5225, report.CcdResults[0].KneeFmaxMhz);
        Assert.Equal(5025, report.CcdResults[1].KneeFmaxMhz);
        Assert.Equal([4775, 5025, 5075], report.Recommendations.Select(r => r.FmaxMhz));
        foreach (var ccd in report.CcdResults)
        {
            Assert.Equal(70, ccd.Points.Count);
            Assert.Equal(70, ccd.Points.Select(p => p.ActualFmaxMhz).Distinct().Count());
            Assert.Contains(ccd.Points, p => p.ActualFmaxMhz == 5050);
            Assert.Contains(ccd.Points, p => p.ActualFmaxMhz == 5250);
        }
    }

    [Fact]
    public void PowerKneeCanDifferFromVoltageSlopeChange()
    {
        var report = Prompt(Scan(Request(dual: true))).Report;
        // The second CCD changes voltage slope at 4525. Normalized V²f
        // has D(4725)=0.255533, D(4750)=0.255771, D(4775)=0.255705.
        Assert.Equal(4750, report.CcdResults[1].KneeFmaxMhz);
        Assert.Equal(4725, report.CcdResults[0].KneeFmaxMhz);
        Assert.Equal(0, report.LimitingCcdId);
        Assert.Equal(4475, report.Recommendations.Single(r => r.Preset == SweetSpotPreset.Quiet).FmaxMhz);
    }

    [Fact]
    public void LimitedFirstPointOnSecondCcdDoesNotStopEitherCurve()
    {
        var report = Prompt(Scan(Request(dual: true), m => Evidence(m, 1_000_000) with
        {
            EffectiveFrequencyMhz = m.PhysicalCoreId == 1 && m.FmaxMhz == 5725
                ? 5100 : m.FmaxMhz * 0.93,
        })).Report;
        Assert.False(report.CcdResults[0].Points[^1].IsLimited);
        Assert.True(report.CcdResults[1].Points[^1].IsLimited);
        Assert.True(report.NoDistinctKnee);
        Assert.Equal(1, report.LimitingCcdId);
        Assert.Equal([5500, 5700, 5700], report.Recommendations.Select(r => r.FmaxMhz));
    }

    [Fact]
    public void QuietStopsBeforeRiseButPerformanceKeepsModerateTail()
    {
        var report = Prompt(Scan(Request(), m =>
        {
            int f = m.FmaxMhz!.Value;
            return Evidence(m, 1_000_000 + 100 * (f - 4000) + 250 * Math.Max(0, f - 4425));
        })).Report;
        var presets = report.Recommendations.ToDictionary(r => r.Preset, r => r.FmaxMhz);
        Assert.InRange(presets[SweetSpotPreset.Balanced] - presets[SweetSpotPreset.Quiet], 150, 250);
        Assert.InRange(presets[SweetSpotPreset.Balanced], 4425, Standard - 25);
        Assert.Equal(Standard, presets[SweetSpotPreset.Performance]);
    }

    [Fact]
    public void BalancedLiftsFortyPercentAndQuietTracksTheNewSelection()
    {
        var prompt = Prompt(Scan(Request(), m =>
        {
            int f = m.FmaxMhz!.Value;
            return Evidence(m, 1_000_000 + 150 * (f - 4000) + 45 * Math.Max(0, f - 4725));
        }));
        var curve = Assert.Single(prompt.Report.CcdResults);
        Assert.Equal(4725, curve.KneeFmaxMhz);
        Assert.False(prompt.Report.NoDistinctKnee);
        Assert.Equal(4925, prompt.DefaultFmaxMhz); // 4725 + 40% of 500 MHz.
        Assert.Equal([4675, 4925, 5225], prompt.Report.Recommendations.Select(r => r.FmaxMhz));
        Assert.All(curve.Points.Where(p => p.ActualFmaxMhz >= 4725),
            p => Assert.True(p.MarginalPowerCost <= 5.5));
    }

    [Fact]
    public void BalancedAvoidsHighCostAtTheWeightedTarget()
    {
        var prompt = Prompt(Scan(Request(), m =>
        {
            int f = m.FmaxMhz!.Value;
            return Evidence(m, 1_000_000 + 100 * (f - 4000) + 250 * Math.Max(0, f - 4425)
                + (f >= 4800 ? 35_000 : 0));
        }));
        var curve = Assert.Single(prompt.Report.CcdResults);
        Assert.Equal(4525, curve.KneeFmaxMhz);
        Assert.Equal(Standard, curve.Recommendations.Single(r => r.Preset == SweetSpotPreset.Performance).FmaxMhz);
        // Target 4805 MHz. The nearest 25 MHz sample is inside the costly ramp.
        Assert.True(curve.Points.Single(p => p.ActualFmaxMhz == 4800).MarginalPowerCost > 5.5);
        Assert.Equal(4775, prompt.DefaultFmaxMhz);
        Assert.True(curve.Recommendations.Single(r => r.Preset == SweetSpotPreset.Balanced).MarginalPowerCost <= 5.5);
    }

    [Theory]
    [InlineData(4775, 5000)] // 225 MHz gap: retain the median.
    [InlineData(4725, 5075)] // 250 MHz gap: lift the median by 100 MHz.
    public void LinearPowerCurveRetainsNoDistinctKneeAcrossLiftThreshold(int floor, int expected)
    {
        var prompt = Prompt(Scan(Request(), m =>
        {
            int f = m.FmaxMhz!.Value;
            if (f < floor)
                return Evidence(m) with { ActualFmaxMhz = floor };
            // Set V so that V²f grows linearly while the cost stays above 4×.
            double volts = Math.Sqrt((floor + 5.45 * (f - floor)) / f);
            return Evidence(m, (int)Math.Round(volts * 1_000_000));
        }));
        var curve = Assert.Single(prompt.Report.CcdResults);
        Assert.Null(curve.KneeFmaxMhz);
        Assert.True(prompt.Report.NoDistinctKnee);
        Assert.All(curve.Points.Skip(1), p => Assert.True(p.MarginalPowerCost > 4));
        Assert.Equal(expected, prompt.DefaultFmaxMhz);
        Assert.Equal(Standard, curve.Recommendations.Single(r => r.Preset == SweetSpotPreset.Performance).FmaxMhz);
    }

    [Fact]
    public void QuietStaysNearTargetWhenLimitedPointsLeaveAGap()
    {
        var report = Prompt(Scan(Request(), m =>
        {
            int f = m.FmaxMhz!.Value;
            return Evidence(m) with { EffectiveFrequencyMhz = f is >= 4475 and <= 4575 ? 3800 : f };
        })).Report;
        var quiet = report.Recommendations.Single(r => r.Preset == SweetSpotPreset.Quiet);
        Assert.Equal(4725, report.CcdResults[0].KneeFmaxMhz);
        // Both 4450 and 4600 are 75 MHz from the target. Prefer the lower cost.
        Assert.Equal(4450, quiet.FmaxMhz);
        Assert.True(quiet.MarginalPowerCost < SweetSpotPolicy.Preview(report, quiet.Preset, 4600)!.MarginalPowerCost);
    }

    [Fact]
    public void LaptopPlateauIsPlottedButDoesNotFlattenRecommendations()
    {
        var report = Prompt(Scan(Laptop(), m => m.FmaxMhz == 4300
            ? Evidence(m) with { ActualFmaxMhz = 4325 } : LaptopEvidence(m))).Report;
        Assert.False(report.NoDistinctKnee);
        Assert.All(report.CcdResults, c =>
        {
            Assert.Equal(37, c.Points.Count);
            Assert.Equal(4825, c.KneeFmaxMhz);
            Assert.All(c.Points, p => Assert.Equal(p.ActualFmaxMhz > 5075, p.IsSaturated));
            Assert.Equal(37.5, c.Points[1].SlopeMvPer100Mhz);
            Assert.Equal(67.5, c.Points.Single(p => p.ActualFmaxMhz == 5025).SlopeMvPer100Mhz);
            Assert.Equal(0, c.Points[^1].SlopeMvPer100Mhz);
        });
        Assert.Equal([4675, 4825, 4850], report.Recommendations.Select(r => r.FmaxMhz));
        Assert.All(report.Recommendations, r => Assert.True(r.DynamicPowerReductionPercent > 0));
        var balanced = report.Recommendations.Single(r => r.Preset == SweetSpotPreset.Balanced);
        Assert.Equal(balanced, SweetSpotPolicy.Preview(report, balanced.Preset, balanced.FmaxMhz));
        var preview = SweetSpotPolicy.Preview(report, balanced.Preset, 4850)!;
        Assert.Equal(375, preview.FrequencyReductionMhz);
        Assert.True(preview.MarginalPowerCost <= 5.5);
        Assert.True(SweetSpotPolicy.Preview(report, balanced.Preset, 4875)!.MarginalPowerCost > 5.5);
        Assert.Equal(118.125, preview.VoltageReductionMv);
        Assert.Equal(100 * (1 - Math.Pow(1.154375 / 1.2725, 2) * 4850 / Standard),
            preview.DynamicPowerReductionPercent!.Value, 8);
        Assert.Null(SweetSpotPolicy.Preview(report, balanced.Preset, 4300));
    }

    [Fact]
    public void FlatVoltageCapCannotHideSteepRampWhenClocksAreMissing()
    {
        var report = Prompt(Scan(Laptop(), m => m.FmaxMhz == 4300
            ? Evidence(m) with { ActualFmaxMhz = 4325 }
            : LaptopEvidence(m) with { EffectiveFrequencyMhz = null })).Report;
        Assert.All(report.CcdResults, c => Assert.DoesNotContain(c.Points, p => p.IsSaturated));
        var picks = report.Recommendations.Select(r => r.FmaxMhz).ToArray();
        Assert.InRange(picks[2], picks[1], 5025);
    }

    [Fact]
    public void LinearDualCcdFallsBackToLowerUnsaturatedCeiling()
    {
        var report = Prompt(Scan(Laptop(), m => Evidence(m, 1_100_000) with
        {
            EffectiveFrequencyMhz = m.PhysicalCoreId == 1 ? Math.Min(m.FmaxMhz!.Value, 5025) : m.FmaxMhz,
        })).Report;
        Assert.True(report.NoDistinctKnee);
        Assert.Equal(1, report.LimitingCcdId);
        Assert.DoesNotContain(report.CcdResults[0].Points, p => p.IsSaturated);
        Assert.Equal(6, report.CcdResults[1].Points.Count(p => p.IsSaturated));
        // At 5075 the effective gain is exactly 50 MHz over 100 MHz, so it remains eligible.
        Assert.Equal([4875, 5075, 5075], report.Recommendations.Select(r => r.FmaxMhz));
        var manual = SweetSpotPolicy.Preview(report, SweetSpotPreset.Balanced, 5100)!;
        Assert.Equal(1, manual.LimitingCcdId);
        Assert.Equal(125, manual.FrequencyReductionMhz);
    }

    [Fact]
    public void SlidingSlopeSkipsLimitedAnchorAndIgnoresSingleStepNoise()
    {
        var report = Prompt(Scan(Request(), m =>
        {
            int f = m.FmaxMhz!.Value;
            int jitter = f is 4800 or 4875 ? 15000 : 0;
            return Evidence(m, 950000 + 400 * (f - 4000) + jitter) with
            {
                EffectiveFrequencyMhz = f == 4800 ? 4000 : f,
            };
        })).Report;
        var points = Assert.Single(report.CcdResults).Points;
        Assert.Null(points.Single(p => p.ActualFmaxMhz == 4800).SlopeMvPer100Mhz);
        Assert.Equal(40, points.Single(p => p.ActualFmaxMhz == 4900).SlopeMvPer100Mhz);
        Assert.Null(SweetSpotPolicy.Preview(report, SweetSpotPreset.Quiet, 4800));
        Assert.Null(points.Single(p => p.ActualFmaxMhz == 4800).MarginalPowerCost);
        // The 4800 anchor is limited. The 4775 point wins the tie over 4825.
        double expected = (Math.Pow(1.31 / 1.26, 2) * 4900 / 4775 - 1) / (125d / 4775);
        Assert.Equal(expected, points.Single(p => p.ActualFmaxMhz == 4900).MarginalPowerCost!.Value, 8);
    }

    [Fact]
    public void ConstantVoltageCostsOneEvenAtShortSpansAndRampCostsMore()
    {
        var report = Prompt(Scan(Request(), m =>
            Evidence(m, 1_000_000 + 750 * Math.Max(0, m.FmaxMhz!.Value - 4825)))).Report;
        var points = Assert.Single(report.CcdResults).Points;
        Assert.Null(points[0].MarginalPowerCost);
        Assert.All(points.Skip(1).TakeWhile(p => p.ActualFmaxMhz <= 4825),
            p => Assert.Equal(1, p.MarginalPowerCost!.Value, 10));
        var ramp = points.Single(p => p.ActualFmaxMhz == 4925);
        Assert.True(ramp.MarginalPowerCost > 5.5);
        Assert.Equal((1.075 * 1.075 * 4925 / 4825 - 1) / (100d / 4825),
            ramp.MarginalPowerCost!.Value, 8);
    }

    [Theory]
    [InlineData(275, 5125)]
    [InlineData(285, 5075)]
    [InlineData(350, 5125)]
    public void SmoothCurveUsesLastAffordablePointOrMedian(int slope, int expected)
    {
        var report = Prompt(Scan(Request(), m =>
        {
            int d = m.FmaxMhz!.Value - 5025;
            return d < 0 ? Evidence(m) with { ActualFmaxMhz = 5025 } :
                Evidence(m, 1_000_000 + slope * d + d * d / 10);
        })).Report;
        Assert.True(report.NoDistinctKnee);
        var points = Assert.Single(report.CcdResults).Points;
        var balanced = report.Recommendations.Single(r => r.Preset == SweetSpotPreset.Balanced);
        Assert.Equal(expected, balanced.FmaxMhz);
        if (slope == 350)
            Assert.DoesNotContain(points, p => p.MarginalPowerCost <= 4);
        else
        {
            Assert.True(balanced.MarginalPowerCost <= 4);
            Assert.All(points.Where(p => p.ActualFmaxMhz > expected), p => Assert.True(p.MarginalPowerCost > 4));
        }
    }

    [Fact]
    public void CostAloneStopsPerformanceWhenSlopeStaysBelowThreshold()
    {
        var report = Prompt(Scan(Request(), m =>
        {
            int f = m.FmaxMhz!.Value;
            int d = Math.Max(0, f - 5000);
            return f < 4825 ? Evidence(m) with { ActualFmaxMhz = 4825 } :
                Evidence(m, 1_000_000 + 400 * (f - 4825) + d * d / 4);
        })).Report;
        var points = Assert.Single(report.CcdResults).Points;
        Assert.All(points.Skip(1), p => Assert.InRange(p.SlopeMvPer100Mhz!.Value, 40, 49));
        var performance = report.Recommendations.Single(r => r.Preset == SweetSpotPreset.Performance);
        Assert.Equal(5175, performance.FmaxMhz);
        Assert.True(performance.MarginalPowerCost <= 5.5);
        Assert.All(points.TakeLast(2), p => Assert.True(p.MarginalPowerCost > 5.5));
    }

    [Fact]
    public void ExactlyThreeLinearPointsCanProceedAfterClamp()
    {
        var step = Scan(Request(), m => m.FmaxMhz == 5150
            ? Evidence(m) with { ActualFmaxMhz = 5175 }
            : Evidence(m, 1_000_000));
        var prompt = Prompt(step);
        Assert.True(prompt.Report.NoDistinctKnee);
        Assert.Equal(3, prompt.Report.CcdResults[0].Points.Count);
        Assert.Equal(Standard, prompt.DefaultFmaxMhz);
        Assert.Equal("clamped", prompt.Report.StopReason);
    }

    [Theory]
    [InlineData(0.00, null, true)]
    [InlineData(0.91, null, true)]
    [InlineData(0.92, null, false)]
    [InlineData(0.93, null, false)]
    [InlineData(0.93, 0.95, true)]
    [InlineData(0.90, 0.88, false)]
    public void LimitedFirstPointIsRetainedAndScanningContinues(double ratio, double? threshold, bool limited)
    {
        var request = Request() with { SweetSpotMinimumFrequencyRatio = threshold };
        var report = Prompt(Scan(request, m => Evidence(m) with
        {
            EffectiveFrequencyMhz = m.FmaxMhz == Standard ? Standard * ratio : m.FmaxMhz,
        })).Report;
        var curve = Assert.Single(report.CcdResults);
        Assert.Equal(limited, curve.Points[^1].IsLimited);
        Assert.Equal(4000, report.MinimumScannedFmaxMhz);
        Assert.All(report.Recommendations, r =>
        {
            Assert.Equal(limited, r.VoltageReductionMv is null);
            Assert.Equal(limited, r.DynamicPowerReductionPercent is null);
        });
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(10, false)]
    [InlineData(-50, false)]
    [InlineData(0, true)]
    public void LowCostLinearCurveUsesHighestValidPointAndStillAcceptsSelection(int slope, bool limitFirst)
    {
        var step = Scan(Request(), m => Evidence(m, 1_000_000 + slope * (m.FmaxMhz!.Value - 4000))
            with { EffectiveFrequencyMhz = limitFirst && m.FmaxMhz == Standard ? 4000 : null });
        var prompt = Prompt(step);
        int top = limitFirst ? Standard - 25 : Standard;
        Assert.True(prompt.Report.NoDistinctKnee);
        Assert.Null(Assert.Single(prompt.Report.CcdResults).KneeFmaxMhz);
        Assert.Equal(top, prompt.DefaultFmaxMhz);
        Assert.All(prompt.Report.Recommendations.Where(r => r.Preset != SweetSpotPreset.Quiet),
            r => Assert.Equal(top, r.FmaxMhz));
        var next = Engine.Advance(step.State, new SweetSpotSelectionEvidence(prompt.Token, true));
        Assert.Equal(top, Assert.IsType<MeasureVoltageWindowDecision>(next.Decision).FmaxMhz);
    }
}

internal static class SweetSpotFixture
{
    internal const int Standard = 5225;
    internal const int Original = 5100;
    internal static CalculationEngine Engine { get; } = new();

    internal static CalculationStartRequest Request(bool dual = false) =>
        new("synthetic", CalculationMode.Alignment,
            new(dual ? "Ryzen 9 9950X3D" : "Ryzen 7 9800X3D", dual ? 2 : 1, 2, 4,
                [new(0, 0, [0, 1], 1, true, false),
                 new(1, dual ? 1 : 0, [2, 3], dual ? 1 : 2, false, !dual)]),
            new(new Dictionary<int, int> { [0] = 3, [1] = -4 }, Original),
            new(new ProductSettings().MinimumCoOffset, 3000, 500, 100, 300, 3, 10000, false, true),
            EnableFmaxSweetSpotSweep: true);

    internal static CalculationStartRequest Laptop()
    {
        var request = Request(dual: true);
        return request with { Cpu = request.Cpu with { Model = "Ryzen 9 7940HX" } };
    }

    internal static VoltageWindowEvidence LaptopEvidence(MeasureVoltageWindowDecision m)
    {
        // Synthetic 7940HX profile: 37.5 then 67.5 mV/100 MHz, flat above 5025.
        int f = Math.Min(m.FmaxMhz!.Value, 5025);
        int uv = 950_000 + 375 * (f - 4325) + 300 * Math.Max(0, f - 4825);
        return Evidence(m, uv + 15000 * m.PhysicalCoreId) with { EffectiveFrequencyMhz = f };
    }

    internal static VoltageWindowEvidence Evidence(MeasureVoltageWindowDecision m, int? voltage = null)
    {
        int f = m.FmaxMhz!.Value;
        int knee = m.PhysicalCoreId == 0 ? 4725 : 4525;
        int uv = voltage ?? (m.Progress.StageCode == "fmax_sweet_spot_sweep"
            ? 1_000_000 + 100 * (f - 4000) + Math.Max(0, f - knee) * 600
            : 1_100_000 + m.PhysicalCoreId * 25000 + m.Offsets[m.PhysicalCoreId] * 5000);
        return new(m.Token, m.Offsets, f, m.PhysicalCoreId, m.LogicalProcessorId,
            Enumerable.Range(1, m.SampleCount).Select(i => new RawVoltageSample(
                (m.Sequence * 1000 + i) * 100_000_000L, uv)).ToArray(), f);
    }

    internal static CalculationTransition Scan(CalculationStartRequest request,
        Func<MeasureVoltageWindowDecision, CalculationEvidence>? evidence = null)
    {
        var step = Engine.Start(request);
        while (step.Decision is MeasureVoltageWindowDecision m)
        {
            Assert.InRange(m.Sequence, 1, 300);
            Assert.Equal("fmax_sweet_spot_sweep", m.Progress.StageCode);
            Assert.All(m.Offsets.Values, offset => Assert.Equal(0, offset));
            step = Engine.Advance(step.State, evidence?.Invoke(m) ?? Evidence(m));
        }
        return step;
    }

    internal static AwaitSweetSpotDecision Prompt(CalculationTransition step) =>
        Assert.IsType<AwaitSweetSpotDecision>(step.Decision);
}
