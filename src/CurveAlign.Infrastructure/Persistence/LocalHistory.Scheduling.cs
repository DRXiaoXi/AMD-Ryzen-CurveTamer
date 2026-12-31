// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using CurveAlign.Core.Domain;
using CurveAlign.Infrastructure.Scheduling;
using Microsoft.Data.Sqlite;

namespace CurveAlign.Infrastructure.Persistence;

public sealed partial class LocalHistory
{
    internal static CcdQuality[]? LatestCcdQuality(string environment, string topology, CoreCcdTopology dies)
    {
        if (!LocalPaths.ValidKey(environment) || !File.Exists(Path.Combine(LocalPaths.Root, "history.sqlite3")))
            return null;
        try
        {
            string file = Path.Combine(LocalPaths.Root, "history.sqlite3");
            foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
                MachineOnlyFileAcl.RejectReparsePoints(file + suffix);
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2
            }.ToString());
            db.Open();
            return ReadCcdQuality(db, environment, topology, dies);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidDataException)
        {
            SchedulerLog.Write(ex);
            return null;
        }
    }

    internal static CcdQuality[]? ReadCcdQuality(SqliteConnection db, string environment, string topology,
        CoreCcdTopology dies)
    {
        using var cmd = db.CreateCommand();
        // Project just the alignment fields. The full result may contain thousands of raw samples.
        cmd.CommandText = """
            SELECT json_extract(result,'$.CcdResults'),
                (SELECT json_group_array(json_array(json_extract(value,'$.PhysicalCoreId'),
                    json_extract(value,'$.CcdId'),json_extract(value,'$.Offset')))
                 FROM json_each(result,'$.AlignmentResults'))
            FROM sessions WHERE environment=$e AND topology=$t AND status='complete'
                AND finished IS NOT NULL AND restored IS NOT NULL AND json_valid(result)
                AND json_extract(result,'$.ResultCode') IS NULL
                AND json_array_length(result,'$.CcdResults')=2
            ORDER BY finished DESC
            """;
        cmd.Parameters.AddWithValue("$e", environment);
        cmd.Parameters.AddWithValue("$t", topology);
        using var rows = cmd.ExecuteReader();
        while (rows.Read())
        {
            try
            {
                using var refs = JsonDocument.Parse(rows.GetString(0));
                var voltage = refs.RootElement.EnumerateArray().ToDictionary(
                    c => c.GetProperty("CcdId").GetInt32(), c => c.GetProperty("ReferenceMicrovolts").GetDouble());
                var co = JsonSerializer.Deserialize<int[][]>(rows.GetString(1))!;
                if (co.Length != dies.PhysicalCoreToCcd.Count || co.Select(c => c[0]).Distinct().Count() != co.Length ||
                    co.Any(c => !dies.PhysicalCoreToCcd.TryGetValue(c[0], out int die) || c[1] != die ||
                        c[2] is < -50 or > 0) || co.All(c => c[2] == 0) ||
                    voltage.Values.Any(v => !double.IsFinite(v) || v <= 0))
                    continue;
                return Enumerable.Range(0, 2).Select(i => new CcdQuality(voltage[i],
                    co.Where(c => c[1] == i).Average(c => Math.Abs(c[2])))).ToArray();
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException
                or KeyNotFoundException or FormatException)
            {
                // Skip incomplete legacy rows.
            }
        }
        return null;
    }
}
