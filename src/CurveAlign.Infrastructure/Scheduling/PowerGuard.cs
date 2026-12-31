// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using CurveAlign.Infrastructure.Persistence;

namespace CurveAlign.Infrastructure.Scheduling;

internal static class SchedulerLog
{
    private static readonly Lock Gate = new();

    internal static void Write(Exception error)
    {
        try
        {
            lock (Gate)
            {
                var path = Path.Combine(LocalPaths.Root, "ccd-scheduler.log");
                MachineOnlyFileAcl.RejectReparsePoints(path);
                File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {error.Message}{Environment.NewLine}");
            }
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
    }
}

internal interface IPowerPort
{
    Guid ActiveScheme();
    uint Read(Guid scheme, Guid setting, bool dc);
    void Write(Guid scheme, Guid setting, bool dc, uint value);
    void Refresh(Guid scheme);
}

internal sealed class PowerGuard(IPowerPort port, string path, Action<Exception> log) : ISchedulePower
{
    private static readonly (Guid Setting, uint Value)[] Policies =
    [
        (new("7f2f5cfa-f10c-4823-b5e1-e93ae85f46b5"), 4),
        (new("93b8b6dc-0698-4d1c-9ee4-0644e900c85d"), 0),
        (new("bae08b81-2d5e-4688-ad6a-13243356654b"), 0)
    ];
    private sealed record Backup(Guid Scheme, uint[] Ac, uint[] Dc);

    internal static PowerGuard Windows() => new(new WindowsPower(),
        Path.Combine(LocalPaths.Root, "ccd-power.pending"), SchedulerLog.Write);

    public void Activate()
    {
        if (!Restore())
            return;
        try
        {
            Guid scheme = port.ActiveScheme();
            var saved = new Backup(scheme, Policies.Select(p => port.Read(scheme, p.Setting, false)).ToArray(),
                Policies.Select(p => port.Read(scheme, p.Setting, true)).ToArray());
            string temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, saved);
                    stream.Flush(true);
                }
                File.Move(temp, path);
            }
            finally { File.Delete(temp); }

            foreach (var (setting, value) in Policies)
            {
                port.Write(scheme, setting, false, value);
                port.Write(scheme, setting, true, value);
                if (port.Read(scheme, setting, false) != value || port.Read(scheme, setting, true) != value)
                    throw new InvalidDataException("CCD power policy readback mismatch.");
            }
            port.Refresh(scheme);
        }
        catch (Exception ex)
        {
            log(ex);
            Restore();
        }
    }

    public bool Restore()
    {
        try
        {
            MachineOnlyFileAcl.RejectReparsePoints(path);
            if (!File.Exists(path))
                return true;
            var backup = JsonSerializer.Deserialize<Backup>(LocalExchange.ReadBounded(path, 4096));
            if (backup is null || backup.Scheme == Guid.Empty || backup.Ac?.Length != Policies.Length ||
                backup.Dc?.Length != Policies.Length)
                throw new InvalidDataException("Invalid CCD power backup.");
            bool complete = true;
            for (int i = 0; i < Policies.Length; i++)
            {
                foreach (bool dc in new[] { false, true })
                {
                    try
                    {
                        var value = dc ? backup.Dc[i] : backup.Ac[i];
                        port.Write(backup.Scheme, Policies[i].Setting, dc, value);
                        if (port.Read(backup.Scheme, Policies[i].Setting, dc) != value)
                            throw new InvalidDataException("CCD power restoration readback mismatch.");
                    }
                    catch (Exception ex) { log(ex); complete = false; }
                }
            }
            port.Refresh(backup.Scheme);
            if (complete)
                File.Delete(path);
            return complete;
        }
        catch (Exception ex) { log(ex); return false; }
    }
}

internal sealed partial class WindowsPower : IPowerPort
{
    private static readonly Guid Processor = new("54533251-82be-4824-96c1-47b60b740d00");
    private static void Check(uint result)
    {
        if (result != 0)
            throw new Win32Exception((int)result);
    }

    public Guid ActiveScheme()
    {
        Check(PowerGetActiveScheme(0, out var pointer));
        try { return Marshal.PtrToStructure<Guid>(pointer); }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    public uint Read(Guid scheme, Guid setting, bool dc)
    {
        uint value;
        Check(dc ? PowerReadDCValueIndex(0, in scheme, in Processor, in setting, out value)
                 : PowerReadACValueIndex(0, in scheme, in Processor, in setting, out value));
        return value;
    }

    public void Write(Guid scheme, Guid setting, bool dc, uint value) =>
        Check(dc ? PowerWriteDCValueIndex(0, in scheme, in Processor, in setting, value)
                 : PowerWriteACValueIndex(0, in scheme, in Processor, in setting, value));

    public void Refresh(Guid scheme)
    {
        if (ActiveScheme() == scheme)
            Check(PowerSetActiveScheme(0, in scheme));
    }

    private const string Power = "powrprof.dll";
    [LibraryImport(Power)] private static partial uint PowerGetActiveScheme(nint root, out nint scheme);
    [LibraryImport(Power)] private static partial uint PowerSetActiveScheme(nint root, in Guid scheme);
    [LibraryImport(Power)] private static partial uint PowerReadACValueIndex(nint root, in Guid scheme, in Guid group, in Guid setting, out uint value);
    [LibraryImport(Power)] private static partial uint PowerReadDCValueIndex(nint root, in Guid scheme, in Guid group, in Guid setting, out uint value);
    [LibraryImport(Power)] private static partial uint PowerWriteACValueIndex(nint root, in Guid scheme, in Guid group, in Guid setting, uint value);
    [LibraryImport(Power)] private static partial uint PowerWriteDCValueIndex(nint root, in Guid scheme, in Guid group, in Guid setting, uint value);
}
