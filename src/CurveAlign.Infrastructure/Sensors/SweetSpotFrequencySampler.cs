// SPDX-License-Identifier: GPL-3.0-only
using CurveAlign.Core.Domain;

namespace CurveAlign.Infrastructure.Sensors;

/// <summary>Read APERF/MPERF only during the selected core's voltage window.</summary>
public sealed class SweetSpotFrequencySampler(
    string executable, IReadOnlyDictionary<int, ProcessorCoordinate[]> targets, string? dotnetRoot)
{
    internal Window Begin(int physicalCore, CancellationToken token) =>
        new(executable, targets[physicalCore], dotnetRoot, token);

    internal sealed class Window : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop;
        private readonly Task<double?> _reading;

        internal Window(string executable, ProcessorCoordinate[] siblings, string? root, CancellationToken token)
        {
            _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            _reading = CollectAsync(executable, siblings, root, _stop.Token);
        }

        internal Task<double?> FinishAsync()
        {
            _stop.Cancel();
            return _reading;
        }

        public async ValueTask DisposeAsync()
        {
            try { await FinishAsync().ConfigureAwait(false); }
            finally { _stop.Dispose(); }
        }

        private static async Task<double?> CollectAsync(
            string executable, ProcessorCoordinate[] siblings, string? root, CancellationToken token)
        {
            await using var stream = new ArcaSystemTelemetryProvider(executable, siblings, root);
            try
            {
                await stream.StartAsync(token).ConfigureAwait(false);
                return await AverageAsync(stream.ReadAsync, token).ConfigureAwait(false);
            }
            catch (SensorException)
            {
                return null;
            }
        }

        internal static async Task<double?> AverageAsync(
            Func<CancellationToken, Task<SystemTelemetrySample>> read, CancellationToken token)
        {
            double total = 0;
            long elapsed = 0;
            try
            {
                while (true)
                {
                    var sample = await read(token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    // Same physical-core convention as TuningCheckupAnalysis.
                    total += sample.Targets.Max(t => t.EffectiveMhz) * sample.MeasurementIntervalMilliseconds;
                    elapsed += sample.MeasurementIntervalMilliseconds;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return elapsed == 0 ? null : total / elapsed;
            }
            catch (SensorException)
            {
                // Optional telemetry only. Voltage, workload and hardware checks still fail closed.
                return null;
            }
        }
    }
}
