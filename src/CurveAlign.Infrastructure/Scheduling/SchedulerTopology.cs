// SPDX-License-Identifier: GPL-3.0-only
using CurveAlign.Core.Configuration;
using CurveAlign.Core.Domain;
using CurveAlign.Infrastructure.Persistence;
using CurveAlign.Infrastructure.Topology;

namespace CurveAlign.Infrastructure.Scheduling;

public sealed record CcdQuality(double Microvolts, double MeanAbsoluteCo);
public sealed record SchedulerDie(ulong Mask, int Cores, int? L3Mb, CcdQuality? Quality);
public sealed record SchedulerTopology(SchedulerDie First, SchedulerDie Second)
{
    public SchedulerDie Die(int index) => index == 0 ? First : Second;

    public (int Index, string Reason) Recommend(GameCcdChoice choice)
    {
        if (choice != GameCcdChoice.Automatic)
            return (choice == GameCcdChoice.Ccd0 ? 0 : 1, "sched_manual");
        if (First.L3Mb is int a && Second.L3Mb is int b && a != b)
            return (a > b ? 0 : 1, "sched_cache");
        if (First.Quality is { } x && Second.Quality is { } y)
        {
            double delta = x.Microvolts - y.Microvolts;
            if (Math.Abs(delta) < 3000)
                delta = x.MeanAbsoluteCo - y.MeanAbsoluteCo;
            if (delta != 0)
                return (delta < 0 ? 0 : 1, "sched_measured");
        }
        return (0, "sched_default");
    }

    public static SchedulerTopology? Detect(CoreTopology cores, CoreCcdTopology dies,
        WindowsTopologySnapshot windows, string environment)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ||
            windows.ActiveProcessorsPerGroup.Count != 1 || dies.CcdCount != 2)
            return null;
        var cache = ReadCaches(WindowsSystemProbe.ReadRelationshipBuffer(2));
        var quality = LocalHistory.LatestCcdQuality(environment, LocalHistory.TopologyKey(cores, dies), dies);
        return Create(cores, dies, windows.LogicalProcessorCount, cache, quality);
    }

    internal static SchedulerTopology? Create(CoreTopology cores, CoreCcdTopology dies, int count,
        IReadOnlyDictionary<ulong, int> cache, CcdQuality[]? quality)
    {
        if (count is < 2 or > 64 || dies.CcdCount != 2)
            return null;
        ulong seen = 0;
        var result = new SchedulerDie[2];
        for (int ccd = 0; ccd < 2; ccd++)
        {
            var ids = cores.PhysicalCoreIds.Where(id => dies.CcdFor(id) == ccd).ToArray();
            ulong mask = 0;
            foreach (int cpu in ids.SelectMany(cores.LogicalIdsFor))
            {
                if (cpu < 0 || cpu >= count || (seen & (1UL << cpu)) != 0)
                    return null;
                mask |= 1UL << cpu;
                seen |= 1UL << cpu;
            }
            if (mask == 0 || cache.Keys.Any(domain => (domain & mask) != 0 && (domain & ~mask) != 0))
                return null;
            var domains = cache.Where(kv => (kv.Key & mask) != 0).ToArray();
            int? l3 = domains.Aggregate(0UL, (bits, kv) => bits | kv.Key) == mask
                ? domains.Sum(kv => kv.Value) : null;
            result[ccd] = new(mask, ids.Length, l3, quality?[ccd]);
        }
        return seen == (ulong.MaxValue >> (64 - count)) ? new(result[0], result[1]) : null;
    }

    internal static Dictionary<ulong, int> ReadCaches(ReadOnlySpan<byte> data)
    {
        var result = new Dictionary<ulong, int>();
        // x64 SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX header + CACHE_RELATIONSHIP.
        while (!data.IsEmpty)
        {
            if (data.Length < 56 || BitConverter.ToInt32(data) != 2)
                throw new InvalidDataException();
            int length = BitConverter.ToInt32(data[4..]);
            if (length < 56 || length > data.Length)
                throw new InvalidDataException();
            if (data[8] == 3)
            {
                if (BitConverter.ToUInt16(data[38..]) > 1 || BitConverter.ToUInt16(data[48..]) != 0)
                    throw new InvalidDataException();
                ulong mask = BitConverter.ToUInt64(data[40..]);
                int mb = (int)(BitConverter.ToUInt32(data[12..]) >> 20);
                if (mask != 0 && mb > 0)
                    result[mask] = mb;
            }
            data = data[length..];
        }
        return result;
    }
}
