// SPDX-License-Identifier: GPL-3.0-only
namespace CurveAlign.Calculation.Engine;

public static class SweetSpotPolicy
{
    public const double DefaultMinimumFrequencyRatio = 0.92;
    public const double MinimumKneeDistance = 0.03;
    private const int SlopeSpanMhz = 100;
    private const double MinimumClockGainRatio = 0.5;
    private const double HighSlopeRatio = 1.35;
    public const double EfficientMarginalCost = 3.0;
    private const double BalancedMarginalCost = 4.0;
    public const double HighMarginalCost = 5.5;

    public static IReadOnlyList<int> BuildSweetSpotSweep(int standardFmaxMhz)
    {
        StandardFmaxPolicy.ValidateFmax(standardFmaxMhz);
        int floor = standardFmaxMhz >= 4600 ? 4000 :
            Math.Max(StandardFmaxPolicy.MinimumSupportedFmaxMhz, standardFmaxMhz - 600);
        var plan = new List<int>();
        for (int f = standardFmaxMhz; f >= floor; f -= 25)
            plan.Add(f);
        return plan;
    }

    public static int ProbeOffset(int minimumOffset) => minimumOffset;

    internal static SweetSpotPoint[][] PrepareCurves(SweetSpotSweepState sweep) =>
        sweep.ReferenceCoreIds.Select((_, ccd) =>
            PreparePoints(sweep.Points.Where(p => p.CcdId == ccd))).ToArray();

    private static bool Usable(SweetSpotPoint point) => !point.IsLimited && !point.IsSaturated;

    private static int[] CommonFrequencies(SweetSpotPoint[][] curves) =>
        curves.SelectMany(c => c).Where(Usable).GroupBy(p => p.ActualFmaxMhz)
            .Where(g => g.Count() == curves.Length).Select(g => g.Key).OrderDescending().ToArray();

    internal static int[] BuildProbeSweep(SweetSpotPoint[][] baseline)
    {
        if (baseline.Any(c => c.Count(Usable) < 3))
            throw new EngineEvidenceException("sweet_spot_insufficient_points");
        var common = CommonFrequencies(baseline);
        if (common.Length == 0)
            throw new EngineEvidenceException("sweet_spot_no_common_frequency");
        // The endpoints must both have been measured successfully on every CCD.
        return Enumerable.Range(0, (common[0] - common[^1]) / 25 + 1)
            .Select(i => common[0] - i * 25).ToArray();
    }

    private static SweetSpotPoint[] PreparePoints(IEnumerable<SweetSpotPoint> samples)
    {
        var points = samples.OrderBy(p => p.ActualFmaxMhz).ToArray();
        // Keep indices into the full plot so limited points never serve as a baseline.
        var valid = new List<int>();
        var lower = new int[points.Length];
        for (int i = 0; i < points.Length; ++i)
        {
            var point = points[i];
            if (point.IsLimited)
                continue;
            if (valid.Count > 0)
            {
                if (point.ActualFmaxMhz <= points[valid[^1]].ActualFmaxMhz)
                    throw new EngineEvidenceException("sweet_spot_duplicate_frequency");
                // Nearest to f - 100 MHz, preferring the longer span on ties.
                lower[i] = valid.MinBy(j => Math.Abs(point.ActualFmaxMhz - SlopeSpanMhz - points[j].ActualFmaxMhz));
                var reference = points[lower[i]];
                int span = point.ActualFmaxMhz - reference.ActualFmaxMhz;
                double slope = (point.VoltageMicrovolts - reference.VoltageMicrovolts) / (10d * span);
                double deltaFreqRatio = span / (double)reference.ActualFmaxMhz;
                double? cost = null;
                if (reference.RelativeDynamicPower > 0 && deltaFreqRatio > 0)
                {
                    double deltaPowerRatio = (point.RelativeDynamicPower - reference.RelativeDynamicPower)
                        / reference.RelativeDynamicPower;
                    cost = deltaPowerRatio / deltaFreqRatio;
                }
                points[i] = point with { SlopeMvPer100Mhz = slope, MarginalPowerCost = cost };
            }
            valid.Add(i);
        }

        // Only strip a continuous top plateau. Do not infer saturation from missing telemetry.
        while (valid.Count > 1)
        {
            int i = valid[^1];
            var point = points[i];
            var reference = points[lower[i]];
            if (point.EffectiveFrequencyMhz is not double clock ||
                reference.EffectiveFrequencyMhz is not double baseClock ||
                clock - baseClock >= MinimumClockGainRatio * (point.ActualFmaxMhz - reference.ActualFmaxMhz))
                break;
            points[i] = point with { IsSaturated = true };
            valid.RemoveAt(valid.Count - 1);
        }
        return points;
    }

    internal static SweetSpotResult Analyze(SweetSpotSweepState sweep, SweetSpotPoint[][] measured)
    {
        var baseline = sweep.Baseline ?? measured;
        var probe = sweep.Baseline is null ? null : measured;
        if (baseline.Any(c => c.Count(Usable) < 3))
            throw new EngineEvidenceException("sweet_spot_insufficient_points");

        // Switch all CCDs together. Retain even a partial probe for the plot and report.
        SweetSpotResult? AnalyzePass(SweetSpotPoint[][] active, bool useProbe)
        {
            var curves = sweep.ReferenceCoreIds.Select((core, ccd) =>
                AnalyzeCcd(active[ccd], baseline[ccd], probe?[ccd], core, sweep.StandardFmaxMhz, useProbe)).ToArray();
            return Combine(sweep, curves, CommonFrequencies(active), useProbe);
        }

        if (probe is not null && probe.All(c => c.Count(Usable) >= 3) &&
            AnalyzePass(probe, true) is { } result)
            return result;
        return AnalyzePass(baseline, false) ?? throw new EngineEvidenceException("sweet_spot_no_common_frequency");
    }

    private static CcdSweetSpotResult AnalyzeCcd(SweetSpotPoint[] points, SweetSpotPoint[] baseline,
        SweetSpotPoint[]? probe, int core, int standard, bool useProbe)
    {
        var usable = points.Where(Usable).ToList();
        var slopes = usable.Skip(1).Select(p => p.SlopeMvPer100Mhz!.Value).Order().ToArray();
        double median = (slopes[(slopes.Length - 1) / 2] + slopes[slopes.Length / 2]) / 2;
        int? knee = FindKnee(usable);
        int baseBalanced = knee
            ?? usable.LastOrDefault(p => p.MarginalPowerCost <= BalancedMarginalCost)?.ActualFmaxMhz
            ?? usable[usable.Count / 2].ActualFmaxMhz;
        int performance = PerformanceFrequency(usable, baseBalanced, median);
        int balanced = baseBalanced;
        int gap = performance - baseBalanced;
        if (gap >= 250)
        {
            // Keep the geometric knee for the report. Only move the preset to a measured point.
            int balancedTarget = baseBalanced + (int)Math.Round(gap * 0.40);
            balanced = usable.Where(p => p.ActualFmaxMhz >= baseBalanced && p.ActualFmaxMhz <= performance
                    && p.MarginalPowerCost <= HighMarginalCost)
                .MinBy(p => Math.Abs(p.ActualFmaxMhz - balancedTarget))?.ActualFmaxMhz ?? baseBalanced;
        }
        int quiet = QuietFrequency(usable, balanced);

        SweetSpotRecommendation Pick(SweetSpotPreset preset, int frequency)
        {
            if (useProbe)
                frequency = PlateauTop(usable, frequency);
            return Recommend(preset, frequency, standard, points, baseline);
        }

        return new(points[0].CcdId, core, baseline, knee,
        [
            Pick(SweetSpotPreset.Quiet, quiet),
            Pick(SweetSpotPreset.Balanced, balanced),
            Pick(SweetSpotPreset.Performance, performance),
        ], probe);
    }

    private static int PlateauTop(List<SweetSpotPoint> usable, int frequency)
    {
        // Each candidate moves to the end of its own contiguous run, preserving order.
        int i = usable.FindIndex(p => p.ActualFmaxMhz == frequency);
        while (i + 1 < usable.Count &&
               usable[i + 1].ActualFmaxMhz - usable[i].ActualFmaxMhz == 25 &&
               usable[i + 1].VoltageMicrovolts - usable[i].VoltageMicrovolts < 3_000)
            ++i;
        return usable[i].ActualFmaxMhz;
    }

    private static int QuietFrequency(List<SweetSpotPoint> points, int balanced)
    {
        int span = balanced - points[0].ActualFmaxMhz;
        int target = balanced - (span < 300 ? span / 2 : 200);
        // Prefer low cost within two steps of the target. Break numerical ties by distance.
        return points.Where(p => p.ActualFmaxMhz < balanced && p.MarginalPowerCost.HasValue)
            .OrderBy(p => Math.Max(0, Math.Abs(p.ActualFmaxMhz - target) - 50))
            .ThenBy(p => p.MarginalPowerCost > EfficientMarginalCost)
            .ThenBy(p => Math.Round(p.MarginalPowerCost!.Value, 10))
            .ThenBy(p => Math.Abs(p.ActualFmaxMhz - target))
            .FirstOrDefault()?.ActualFmaxMhz ?? balanced;
    }

    private static int PerformanceFrequency(List<SweetSpotPoint> points, int balanced, double median)
    {
        double threshold = HighSlopeRatio * Math.Max(0, median);
        bool Expensive(SweetSpotPoint p) =>
            p.MarginalPowerCost > HighMarginalCost || p.SlopeMvPer100Mhz > threshold;

        int i = points.Count - 1;
        // A flat voltage cap can hide the last ramp even after clock saturation filtering.
        while (i > 0 && points[i].ActualFmaxMhz > balanced && !Expensive(points[i]) &&
               points[i].VoltageMicrovolts == points[i - 1].VoltageMicrovolts)
            --i;
        if (!Expensive(points[i]))
            return points[^1].ActualFmaxMhz;
        while (points[i].ActualFmaxMhz > balanced && Expensive(points[i]))
            --i;

        int performance = points[i].ActualFmaxMhz;
        int headroom = points[^1].ActualFmaxMhz - balanced;
        if (performance - balanced >= 100 || headroom < 200)
            return performance;

        // Spacing may relax the slope cutoff, but never cross a high-cost point.
        int target = balanced + Math.Min(200, headroom / 2);
        return points.Skip(i + 1).TakeWhile(p => p.MarginalPowerCost <= HighMarginalCost)
            .Prepend(points[i]).MinBy(p => Math.Abs(p.ActualFmaxMhz - target))!.ActualFmaxMhz;
    }

    private static int? FindKnee(List<SweetSpotPoint> valid)
    {
        int low = valid[0].ActualFmaxMhz;
        int span = valid[^1].ActualFmaxMhz - low;
        double minPower = valid.Min(p => p.RelativeDynamicPower);
        double powerSpan = valid.Max(p => p.RelativeDynamicPower) - minPower;
        if (powerSpan <= 0 || valid[^1].RelativeDynamicPower <= valid[0].RelativeDynamicPower)
            return null;
        double best = 0;
        int? knee = null;
        for (int i = 1; i < valid.Count - 1; ++i)
        {
            double x = (valid[i].ActualFmaxMhz - low) / (double)span;
            double y = (valid[i].RelativeDynamicPower - minPower) / powerSpan;
            if (x - y > best)
            {
                best = x - y;
                knee = valid[i].ActualFmaxMhz;
            }
        }
        return best >= MinimumKneeDistance ? knee : null;
    }

    // Manual adjustments keep the preset's limiting CCD and use its measured voltage.
    public static SweetSpotRecommendation? Preview(SweetSpotResult report, SweetSpotPreset preset, int frequency)
    {
        if (report.CcdResults.Any(c => !report.ActivePoints(c).Any(p => p.ActualFmaxMhz == frequency && !p.IsLimited)))
            return null;
        int ccd = report.Recommendations.Single(r => r.Preset == preset).LimitingCcdId;
        var curve = report.CcdResults.Single(c => c.CcdId == ccd);
        return Recommend(preset, frequency, report.StandardFmaxMhz, report.ActivePoints(curve), curve.Points);
    }

    private static SweetSpotRecommendation Recommend(SweetSpotPreset preset, int frequency,
        int standard, IReadOnlyList<SweetSpotPoint> points, IReadOnlyList<SweetSpotPoint> baselinePoints)
    {
        var target = points.Single(p => p.ActualFmaxMhz == frequency && !p.IsLimited);
        var baseline = baselinePoints.SingleOrDefault(p => p.ActualFmaxMhz == standard && !p.IsLimited);
        return new(preset, frequency, standard - frequency, 100d * (standard - frequency) / standard,
            (baseline?.VoltageMicrovolts - target.VoltageMicrovolts) / 1000d,
            100d * (1 - target.RelativeDynamicPower / baseline?.RelativeDynamicPower), target.CcdId,
            target.MarginalPowerCost);
    }

    private static SweetSpotResult? Combine(SweetSpotSweepState sweep, CcdSweetSpotResult[] curves,
        int[] common, bool useProbe)
    {
        if (common.Length == 0)
            return null;
        var recommendations = new List<SweetSpotRecommendation>();
        foreach (var preset in Enum.GetValues<SweetSpotPreset>())
        {
            var limiting = curves.Select(c => c.Recommendations.Single(r => r.Preset == preset))
                .MinBy(r => r.FmaxMhz)!;
            int frequency = common.FirstOrDefault(f => f <= limiting.FmaxMhz);
            // One CCD may lack the lowest samples. Stay within the shared
            // measured range without exceeding either CCD's balanced target.
            if (frequency == 0 && preset == SweetSpotPreset.Quiet)
                frequency = common[^1];
            if (frequency == 0)
                return null;
            var curve = curves[limiting.LimitingCcdId];
            recommendations.Add(Recommend(preset, frequency, sweep.StandardFmaxMhz,
                useProbe ? curve.ProbePoints! : curve.Points, curve.Points));
        }
        var balanced = recommendations.Single(r => r.Preset == SweetSpotPreset.Balanced);
        return new(sweep.StandardFmaxMhz, curves.Min(c => c.Points[0].ActualFmaxMhz),
            balanced.LimitingCcdId, curves, recommendations, null, sweep.StopReason, sweep.ProbeOffset, useProbe);
    }
}
