// SPDX-License-Identifier: GPL-3.0-only
using CurveAlign.Calculation.Engine;
using Xunit;
using static CurveAlign.Tests.SweetSpotFixture;

namespace CurveAlign.Tests;

public sealed class VoltageFloorTests
{
    private const string Floor = "voltage_floor_reached";

    // Alignment at CO 0 / -2. Inject the test response only for active search cores.
    private static CalculationTransition Search(int baseline, Func<int, int, int, int> voltage,
        int continueRounds = 0, bool sweep = false)
    {
        var seed = Request();
        var step = Engine.Start(seed with
        {
            Cpu = seed.Cpu with { Model = "Ryzen 9 7940HX" },
            Mode = CalculationMode.VoltageLimit,
            EnableFmaxSweetSpotSweep = false,
            MeasureCurveSweep = sweep,
            Settings = seed.Settings with { MinimumOffset = -20 }
        });
        int round = 1;
        while (true)
        {
            if (step.Decision is AwaitUserDecisionDecision prompt && round <= continueRounds)
            {
                step = Engine.Advance(step.State, new UserDecisionEvidence(prompt.Token, true));
                round++;
                continue;
            }
            if (step.Decision is not MeasureVoltageWindowDecision m || m.Progress.StageCode == "curve_sweep")
                return step;
            Assert.InRange(m.Sequence, 1, 200);
            int core = m.PhysicalCoreId;
            int co = m.Offsets[core];
            int uv = m.Progress.StageCode == "voltage_limit"
                ? voltage(round, core, co)
                : baseline + 10_000 * core + 5_000 * co;
            step = Engine.Advance(step.State, Evidence(m, uv));
        }
    }

    private static VoltageLimitProfileResult CompletedProfile(CalculationTransition step, int round = 1)
    {
        var done = Assert.IsType<CompleteDecision>(step.Decision);
        Assert.Null(done.Result.ResultCode);
        Assert.Equal(Request().InitialHardware.Offsets, done.RestoreOffsets);
        var profile = done.Result.VoltageLimitProfiles!.Single(p => p.Round == round);
        var saved = done.Result.Configurations.Single(c => c.ConfigurationId == $"voltage-limit-{round}");
        Assert.All(profile.Results, r => Assert.Equal(r.Offset, saved.Offsets[r.PhysicalCoreId]));
        return profile;
    }

    [Fact]
    public void Flat7940HxRollsBackBothCoresAndFinishesWithoutPrompt()
    {
        var step = Search(1_075_000, (_, _, co) => 1_075_000 + co % 3 * 200);
        var profile = CompletedProfile(step);
        Assert.Equal(1_050_000, profile.TargetMicrovolts);
        Assert.Equal([0, -2], profile.Results.Select(r => r.Offset));
        Assert.All(profile.Results, r =>
        {
            Assert.Equal(Floor, r.Status);
            Assert.Equal(1_075_000, r.MeasuredMicrovolts);
            Assert.Equal(5, r.Measurements.Count);
            Assert.DoesNotContain(r.Measurements, m => m.Offset == -20);
        });
    }

    [Fact]
    public void UsefulDropIsKeptAtTheStartOfTheFirstFlatWindow()
    {
        var profile = CompletedProfile(Search(1_090_000, (_, _, co) =>
            Math.Max(1_075_000, 1_090_000 + co * 5_000)));
        Assert.All(profile.Results, r =>
        {
            Assert.Equal(Floor, r.Status);
            Assert.Equal(-3, r.Offset);
            Assert.Equal(1_075_000, r.MeasuredMicrovolts);
            Assert.Equal(-7, r.Measurements[^1].Offset);
        });
    }

    [Fact]
    public void RejectedInheritedJumpIsArchivedButCannotStartTheWindow()
    {
        bool jump = true;
        var step = Search(1_075_000, (_, core, co) =>
        {
            if (core == 0)
                return 1_075_000 + 5_000 * co;
            if (!jump)
                return 1_075_000;
            jump = false;
            return 1_040_000;
        });
        var prompt = Assert.IsType<AwaitUserDecisionDecision>(step.Decision);
        var profile = CompletedProfile(Engine.Advance(step.State, new UserDecisionEvidence(prompt.Token, false)));
        var second = profile.Results[1];
        Assert.Equal([-5, -2, -3, -4, -5, -6], second.Measurements.Select(m => m.Offset));
        Assert.Equal(Floor, second.Status);
        Assert.Equal(-2, second.Offset);
    }

    [Fact]
    public void MatchingOnTheFifthSampleTakesPriorityOverFloorDetection()
    {
        var step = Search(1_075_000, (_, _, co) => 1_054_000 + co * 200);
        var prompt = Assert.IsType<AwaitUserDecisionDecision>(step.Decision);
        var profile = CompletedProfile(Engine.Advance(step.State, new UserDecisionEvidence(prompt.Token, false)));
        Assert.Equal(5, profile.Results[0].Measurements.Count);
        Assert.Equal(-5, profile.Results[0].Offset);
        Assert.Equal("matched", profile.Results[0].Status);
    }

    [Fact]
    public void ExactMillivoltStillDescendsAndMixedLimitsExhaustRound()
    {
        var profile = CompletedProfile(Search(1_075_000, (_, core, co) =>
            core == 0 ? 1_075_000 : 1_075_000 + co * 250));
        Assert.Equal(Floor, profile.Results[0].Status);
        Assert.Equal("limit_reached", profile.Results[1].Status);
        Assert.Equal(-20, profile.Results[1].Offset);
    }

    [Fact]
    public void MixedRoundRetainsFlooredCoreAndUsesLastRoundsActualVoltage()
    {
        var step = Search(1_075_000, (round, core, co) =>
        {
            if (round == 2)
            {
                Assert.Equal(1, core);
                return 1_050_000;
            }
            return core == 0 ? 1_075_000 : 1_085_000 + co * 5_000;
        }, continueRounds: 1);
        var profile = CompletedProfile(step, 2);
        Assert.Empty(profile.Results[0].Measurements);
        Assert.Equal([0, -7], profile.Results.Select(r => r.Offset));
        Assert.Equal(1_050_000, profile.Results[1].MeasuredMicrovolts);
        Assert.All(profile.Results, r => Assert.Equal(Floor, r.Status));
    }

    [Fact]
    public void ContinuousDropMatchesTargetsAndStillOffersFurtherRounds()
    {
        var step = Search(1_075_000, (_, core, co) => 1_075_000 + 10_000 * core + 5_000 * co,
            continueRounds: 1);
        var prompt = Assert.IsType<AwaitUserDecisionDecision>(step.Decision);
        Assert.Equal(1_030_000, prompt.CompletedTargetMicrovolts);
        Assert.Equal(1_010_000, prompt.NextTargetMicrovolts);
        var profile = CompletedProfile(Engine.Advance(step.State, new UserDecisionEvidence(prompt.Token, false)), 2);
        Assert.Equal([-9, -11], profile.Results.Select(r => r.Offset));
        Assert.All(profile.Results, r => Assert.Equal("matched", r.Status));
    }

    [Fact]
    public void ExhaustionStillEntersRequestedContributionSweep()
    {
        var step = Search(1_075_000, (_, _, _) => 1_075_000, sweep: true);
        Assert.Equal("curve_sweep", Assert.IsType<MeasureVoltageWindowDecision>(step.Decision).Progress.StageCode);
    }
}
