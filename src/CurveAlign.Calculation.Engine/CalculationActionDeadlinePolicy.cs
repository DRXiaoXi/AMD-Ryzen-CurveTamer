// SPDX-License-Identifier: GPL-3.0-only
namespace CurveAlign.Calculation.Engine;

/// <summary>Only measurements have a deadline. User decisions still require evidence.</summary>
public static class CalculationActionDeadlinePolicy
{
    public const int MeasurementEvidenceGraceMilliseconds = 60_000;

    public static bool RequiresEvidence(EngineDecision decision) => decision is
        MeasureVoltageWindowDecision or AwaitUserDecisionDecision or AwaitSweetSpotDecision;

    public static DateTimeOffset? GetEvidenceDeadline(
        EngineDecision decision,
        DateTimeOffset issuedAt) => decision switch
        {
            MeasureVoltageWindowDecision measurement =>
                GetMeasurementEvidenceDeadline(measurement, issuedAt),
            AwaitUserDecisionDecision or AwaitSweetSpotDecision => null,
            _ => throw new ArgumentException(
                "The decision does not require client evidence.",
                nameof(decision)),
        };

    public static DateTimeOffset GetMeasurementEvidenceDeadline(
        MeasureVoltageWindowDecision decision,
        DateTimeOffset issuedAt)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (decision.SettleMilliseconds < 0 ||
            decision.SampleIntervalMilliseconds < 0 ||
            decision.SampleCount < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(decision),
                "Measurement timing values must be non-negative and include at least one sample.");
        }

        var samplingMilliseconds = checked(
            (long)(decision.SampleCount - 1) *
            decision.SampleIntervalMilliseconds);
        var lifetimeMilliseconds = checked(
            (long)decision.SettleMilliseconds +
            samplingMilliseconds +
            MeasurementEvidenceGraceMilliseconds);
        return issuedAt.AddMilliseconds(lifetimeMilliseconds);
    }
}
