// SPDX-License-Identifier: GPL-3.0-only
using CurveAlign.App.Presentation;
using Xunit;

namespace CurveAlign.Tests;

public sealed class CompactStatusTests
{
    [Theory]
    [InlineData("completed", "completed")]
    [InlineData("cancelled", "stopped")]
    [InlineData("sweet_stopped", "sweet_stopped")]
    [InlineData("failed", "failed")]
    [InlineData("restore_failed", "restore_failed")]
    public async Task IdleViewKeepsOutcomeUntilDetectionOrNextRun(string state, string key)
    {
        // Screenshot mode initializes a ready device without hardware or interaction.
        await using var model = new MainViewModel(null!, isScreenshotMode: true);
        await model.InitializeAsync();
        void Report(string code) => model.ApplyEngineEvent(new UiCalculationEvent(
            "state_changed", new Dictionary<string, object?> { ["state"] = code }));

        Assert.True(model.IsIdle);
        Assert.Equal(model.L["ready"], model.CompactStatusText);
        Report(state);
        Assert.Equal(model.L[key], model.CompactStatusText);
        Assert.Equal(model.PhaseText, model.CompactStatusText);
        Assert.Equal(model.L["ready"], model.SmuStatus);

        Report("detecting");
        Report("idle");
        Assert.Equal(model.SmuStatus, model.CompactStatusText);
        Report(state);
        Report("running");
        Assert.Equal(model.SmuStatus, model.CompactStatusText);
    }
}
