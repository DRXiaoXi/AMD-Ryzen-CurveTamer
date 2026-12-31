// SPDX-License-Identifier: GPL-3.0-only
namespace CurveAlign.Calculation.Engine;

public sealed partial class CalculationEngine
{
    private static void StartSweetSpot(EngineState state, int standard)
    {
        state.SweetSpotSweep = new SweetSpotSweepState
        {
            StandardFmaxMhz = standard,
            Frequencies = SweetSpotPolicy.BuildSweetSpotSweep(standard).ToArray(),
            ReferenceCoreIds = state.Ranking.Where(c => c.Rank == 1)
                .OrderBy(c => c.CcdId).Select(c => c.PhysicalCoreId).ToArray(),
        };
        state.Stage = EngineStage.FmaxSweetSpotSweep;
    }

    private static double SweetSpotProgress(EngineState state)
    {
        var sweep = state.SweetSpotSweep!;
        double fraction = (sweep.Index + (state.CcdIndex + state.StableWindowIndex / 2d) /
            sweep.ReferenceCoreIds.Length) / sweep.Frequencies.Length;
        if (!state.Request.EnableSweetSpotUndervoltProbe)
            return fraction * 4.8;
        return (sweep.ProbeOffset.HasValue ? 1 + fraction : fraction) * 2.4;
    }

    private static CalculationTransition IssueSweetSpotMeasure(EngineState state)
    {
        var sweep = state.SweetSpotSweep!;
        return IssueMeasure(state, state.Ranking.ToDictionary(c => c.PhysicalCoreId, _ => sweep.ProbeOffset ?? 0),
            sweep.ReferenceCoreIds[state.CcdIndex], sweep.Frequencies[sweep.Index]);
    }

    private static void ConsumeSweetSpotWindow(EngineState state, VoltageWindowEvidence evidence)
    {
        var sweep = state.SweetSpotSweep!;
        if (evidence.EffectiveFrequencyMhz is double mhz && (!double.IsFinite(mhz) || mhz < 0 ||
            mhz > StandardFmaxPolicy.MaximumSupportedFmaxMhz))
            throw new EngineEvidenceException("sweet_spot_invalid_effective_frequency");
        if (!AccumulateStableWindow(state, evidence.Samples))
        {
            sweep.FirstWindowFrequencyMhz = evidence.EffectiveFrequencyMhz;
            return;
        }
        // Both windows have the same sample count. Missing telemetry stays unknown.
        double? effective = (sweep.FirstWindowFrequencyMhz + evidence.EffectiveFrequencyMhz) / 2d;
        sweep.FirstWindowFrequencyMhz = null;
        var measurement = BuildMeasurement(state, evidence.PhysicalCoreId, sweep.ProbeOffset ?? 0, 0, TakeStableSamples(state));
        int target = sweep.Frequencies[sweep.Index];
        int actual = evidence.ActualFmaxMhz!.Value;
        double volts = measurement.RepresentativeMicrovolts / 1_000_000d;
        double threshold = state.Request.SweetSpotMinimumFrequencyRatio ??
            SweetSpotPolicy.DefaultMinimumFrequencyRatio;
        sweep.Points.Add(new(state.CcdIndex, target, actual, effective,
            measurement.RepresentativeMicrovolts, null, volts * volts * actual, effective / target < threshold));

        if (++state.CcdIndex < sweep.ReferenceCoreIds.Length)
            return;
        state.CcdIndex = 0;
        if (++sweep.Index == sweep.Frequencies.Length)
            FinishSweetSpotSweep(state);
    }

    private static void ConsumeFmaxRejection(EngineState state, FmaxWriteRejectedEvidence rejection)
    {
        if (state.Stage != EngineStage.FmaxSweetSpotSweep || state.PendingMeasure is not { } pending)
            throw new EngineEvidenceException("unexpected_fmax_rejection");
        if (pending.Token != rejection.Token)
            throw new EngineEvidenceException("decision_token_mismatch");
        if (pending.PhysicalCoreId != rejection.PhysicalCoreId ||
            pending.LogicalProcessorId != rejection.LogicalProcessorId ||
            pending.FmaxMhz != rejection.RequestedFmaxMhz)
            throw new EngineEvidenceException("fmax_rejection_mismatch");
        if (!OffsetsEqual(rejection.ActualOffsets, pending.Offsets))
            throw new EngineEvidenceException("offset_readback_mismatch");
        StopAtSweetSpotFloor(state, rejection.ActualFmaxMhz, "write_rejected");
    }

    private static void StopAtSweetSpotFloor(EngineState state, int actual, string reason)
    {
        var sweep = state.SweetSpotSweep!;
        // Only a new downward step may hit a floor. A change between windows or
        // CCDs at the same target is an unexpected readback and must abort.
        if (sweep.Index == 0 || state.CcdIndex != 0 || state.StableWindowIndex != 0 ||
            actual > sweep.Frequencies[sweep.Index - 1] || actual <= sweep.Frequencies[sweep.Index] ||
            actual % 25 != 0)
            throw new EngineEvidenceException("fmax_readback_mismatch");
        state.PendingMeasure = null;
        sweep.StopReason = sweep.StopReason is null ? reason : $"{sweep.StopReason},probe_{reason}";
        FinishSweetSpotSweep(state);
    }

    private static void FinishSweetSpotSweep(EngineState state)
    {
        var sweep = state.SweetSpotSweep!;
        var measured = SweetSpotPolicy.PrepareCurves(sweep);
        if (sweep.Baseline is null && state.Request.EnableSweetSpotUndervoltProbe)
        {
            var frequencies = SweetSpotPolicy.BuildProbeSweep(measured);
            if (frequencies.Length >= 3)
            {
                state.SweetSpotSweep = new SweetSpotSweepState
                {
                    StandardFmaxMhz = sweep.StandardFmaxMhz,
                    ReferenceCoreIds = sweep.ReferenceCoreIds,
                    Frequencies = frequencies,
                    Baseline = measured,
                    ProbeOffset = SweetSpotPolicy.ProbeOffset(state.Request.Settings.MinimumOffset),
                    StopReason = sweep.StopReason,
                };
                return;
            }
        }
        state.SweetSpot = SweetSpotPolicy.Analyze(sweep, measured);
        state.SweetSpotSweep = null;
        state.Stage = EngineStage.AwaitingSweetSpotDecision;
    }

    private static CalculationTransition IssueSweetSpotDecision(EngineState state)
    {
        var report = state.SweetSpot!;
        var balanced = report.Recommendations.Single(r => r.Preset == SweetSpotPreset.Balanced);
        var token = NextToken(state);
        state.PendingUserDecision = true;
        var decision = new AwaitSweetSpotDecision(token, state.Sequence, Progress(state), report, balanced.FmaxMhz);
        return new(Serialize(state), decision);
    }

    private static void ConsumeSweetSpotSelection(EngineState state, SweetSpotSelectionEvidence selection)
    {
        if (state.Stage != EngineStage.AwaitingSweetSpotDecision || !state.PendingUserDecision)
            throw new EngineEvidenceException("unexpected_sweet_spot_selection");
        if (selection.Token != $"ca1:{state.Sequence}")
            throw new EngineEvidenceException("decision_token_mismatch");
        if (!selection.Confirmed)
            throw new EngineEvidenceException(CalculationCancellationReasons.UserCancelled);

        var report = state.SweetSpot!;
        int selected = selection.SelectedFmaxMhz ??
            report.Recommendations.Single(r => r.Preset == SweetSpotPreset.Balanced).FmaxMhz;
        if (selected > report.StandardFmaxMhz || selected % 25 != 0 ||
            report.CcdResults.Any(c => !IsSelectable(report.ActivePoints(c), selected)))
            throw new EngineEvidenceException("invalid_sweet_spot_selection");
        try
        {
            StandardFmaxPolicy.ValidateFmax(selected);
            if (state.Request.MeasureCurveSweep)
                ValidateContributionSweep(BuildSweep(selected));
        }
        catch (ArgumentException)
        {
            throw new EngineEvidenceException("invalid_sweet_spot_selection");
        }

        state.PendingUserDecision = false;
        state.SweetSpot = report with { SelectedFmaxMhz = selected };
        state.Request = state.Request with { TargetFmaxMhz = selected };
        state.EffectiveFmaxMhz = selected;
        state.RestoreFmaxMhz = selected == report.StandardFmaxMhz
            ? selected : state.Request.InitialHardware.FmaxMhz;
        state.FmaxVerified = false;
        state.CcdIndex = 0;
        state.CoreIndex = 0;
        state.Stage = EngineStage.ZeroOffsetBaseline;
    }

    private static bool IsSelectable(IReadOnlyList<SweetSpotPoint> points, int selected) =>
        points.Any(p => !p.IsLimited && p.ActualFmaxMhz <= selected) &&
        points.Any(p => !p.IsLimited && p.ActualFmaxMhz >= selected) &&
        !points.Any(p => p.IsLimited && p.ActualFmaxMhz == selected);
}
