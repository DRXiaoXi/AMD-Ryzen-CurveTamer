// SPDX-License-Identifier: GPL-3.0-only
using CurveAlign.Core.Domain;
using CurveAlign.Infrastructure.Processes;
using CurveAlign.Infrastructure.Sensors;
using CurveAlign.Infrastructure.Smu;
using Xunit;

namespace CurveAlign.Tests;

public sealed class SweetSpotIntegrationTests
{
    [Theory]
    [InlineData(6, 4325, true)]
    [InlineData(6, 4350, false)]
    [InlineData(1, 4325, false)]
    public async Task OnlyExactArcaRejectionIsClassified(int code, int frequency, bool rejected)
    {
        var topology = CoreTopology.Create(new Dictionary<int, IEnumerable<int>> { [0] = [0, 1] });
        var backend = new RyzenSmuCliBackend(Environment.ProcessPath!, topology, hardwareWritesEnabled: true)
        {
            CommandInvoker = (_, _, _, _, _) => throw new BackendException("fixture",
                new CommandExitException(code, $"The SMU rejected the {frequency} MHz maximum boost-frequency limit."))
        };
        var error = await Assert.ThrowsAsync<BackendException>(() =>
            backend.ApplyAndReadHardwareStateAsync(null, 4325, CancellationToken.None));
        Assert.Equal(rejected, error.InnerException is FmaxRejectedException { RequestedMhz: 4325 });
    }

    [Fact]
    public async Task EffectiveClockUsesPhysicalCoreAndElapsedTime()
    {
        using var end = new CancellationTokenSource();
        int index = 0;
        Task<SystemTelemetrySample> Read(CancellationToken token)
        {
            if (++index > 2)
            {
                end.Cancel();
                token.ThrowIfCancellationRequested();
            }
            int interval = index == 1 ? 400 : 600;
            return Task.FromResult(new SystemTelemetrySample(index, 0, DateTimeOffset.UnixEpoch,
                interval, 0, 1, 60, "test", 0, "test",
                [new(0, 0, 0, 0, interval, index == 1 ? 4200 : 3700),
                 new(0, 1, 0, 0, interval, index == 1 ? 3850 : 4700)]));
        }
        Assert.Equal(4500d, await SweetSpotFrequencySampler.Window.AverageAsync(Read, end.Token));
    }

    [Fact]
    public async Task MissingTelemetryDoesNotInventFrequency()
    {
        Assert.Null(await SweetSpotFrequencySampler.Window.AverageAsync(
            _ => throw new SensorException("missing"), CancellationToken.None));
        using var end = new CancellationTokenSource();
        end.Cancel();
        Assert.Null(await SweetSpotFrequencySampler.Window.AverageAsync(
            token => Task.FromCanceled<SystemTelemetrySample>(token), end.Token));
    }
}
