// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using CurveAlign.Core.Configuration;
using Microsoft.Win32.SafeHandles;

namespace CurveAlign.Infrastructure.Scheduling;

internal sealed unsafe partial class WindowsProcesses : ISchedulePort
{
    private const uint QueryLimited = 0x1000;
    private const uint SetLimited = 0x2000;
    private const uint SetInformation = 0x0200;

    public IReadOnlyList<ProcessEntry> Snapshot(bool details, IReadOnlyList<ProcessRule> rules)
    {
        var rows = new List<ProcessEntry>();
        var names = rules.Select(r => Path.GetFileName(r.Executable)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                string name;
                try { name = process.ProcessName + ".exe"; }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { continue; }
                int pid = process.Id;
                string title = "", path = "";
                DateTime started = default;
                using var handle = OpenProcess(QueryLimited, 0, pid);
                if (!handle.IsInvalid && GetProcessTimes(handle, out long created, out _, out _, out _) != 0)
                {
                    started = DateTime.FromFileTimeUtc(created);
                    if (details || names.Contains(name))
                        path = ImagePath(handle);
                }
                if (details)
                {
                    try { title = process.MainWindowTitle; }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
                }
                rows.Add(new(new(pid, started), name, path, title));
            }
        }
        return rows;
    }

    private static string ImagePath(SafeProcessHandle handle)
    {
        int size = 1024;
        char* buffer = stackalloc char[size];
        return QueryFullProcessImageNameW(handle, 0, buffer, ref size) != 0
            ? new string(buffer, 0, size) : "";
    }

    public IProcessSession? Open(ProcessKey key, bool hard)
    {
        var handle = OpenProcess(QueryLimited | (hard ? SetInformation : SetLimited), 0, key.Pid);
        if (!handle.IsInvalid && GetProcessTimes(handle, out long created, out _, out _, out _) != 0 &&
            DateTime.FromFileTimeUtc(created) == key.StartTimeUtc)
            return new Session(handle, key.Pid);
        handle.Dispose();
        return null;
    }

    [StructLayout(LayoutKind.Sequential, Size = 16)]
    private struct GroupMask
    {
        internal ulong Mask;
        internal ushort Group;
    }

    private sealed class Session(SafeProcessHandle process, int pid) : IProcessSession
    {
        public void Dispose() => process.Dispose();

        public bool Read(out ulong affinity, out ulong defaultSets)
        {
            defaultSets = 0;
            GroupMask mask = default;
            if (GetProcessAffinityMask(process, out affinity, out _) == 0 || affinity == 0 ||
                GetProcessDefaultCpuSetMasks(process, &mask, 1, out ushort count) == 0 ||
                count > 1 || mask.Group != 0)
                return false;
            defaultSets = count == 0 ? 0 : mask.Mask;
            return true;
        }

        public bool SetAffinity(ulong mask) => SetProcessAffinityMask(process, mask) != 0;
        public bool SetDefault(ulong mask)
        {
            var group = new GroupMask { Mask = mask };
            return SetProcessDefaultCpuSetMasks(process, mask == 0 ? null : &group,
                mask == 0 ? (ushort)0 : (ushort)1) != 0;
        }

        public IReadOnlyList<int> Threads()
        {
            try
            {
                using var owner = Process.GetProcessById(pid);
                var ids = new List<int>();
                foreach (ProcessThread thread in owner.Threads)
                {
                    using (thread) ids.Add(thread.Id);
                }
                return ids;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
            {
                return [];
            }
        }

        private static SafeWaitHandle OpenWritableThread(int tid)
        {
            const uint limited = 0x0800 | 0x0400; // THREAD_QUERY_LIMITED_INFORMATION | THREAD_SET_LIMITED_INFORMATION
            var handle = OpenThread(limited | 0x0020, 0, tid);
            if (!handle.IsInvalid)
                return handle;
            handle.Dispose();
            return OpenThread(limited, 0, tid);
        }

        private bool Owns(SafeWaitHandle thread) =>
            GetProcessIdOfThread(thread) == pid && GetExitCodeProcess(process, out uint code) != 0 && code == 259;

        public bool ChangeThread(int tid, ulong mask, out ThreadKey key, out ulong prior)
        {
            key = default;
            prior = 0;
            using var thread = OpenWritableThread(tid);
            GroupMask previous = default;
            if (thread.IsInvalid || !Owns(thread) ||
                GetThreadTimes(thread, out long created, out _, out _, out _) == 0 ||
                GetThreadSelectedCpuSetMasks(thread, &previous, 1, out ushort count) == 0 ||
                count > 1 || previous.Group != 0)
                return false;
            key = new(tid, created);
            prior = count == 0 ? 0 : previous.Mask;
            return prior != mask && SetThread(thread, mask);
        }

        public bool RestoreThread(ThreadKey key, ulong prior)
        {
            using var thread = OpenWritableThread(key.Tid);
            if (thread.IsInvalid)
                return Marshal.GetLastPInvokeError() == 87; // TID no longer exists.
            if (GetThreadTimes(thread, out long created, out _, out _, out _) == 0)
                return false;
            return created != key.Created || GetProcessIdOfThread(thread) != pid || SetThread(thread, prior);
        }

        private bool SetThread(SafeWaitHandle thread, ulong mask)
        {
            var group = new GroupMask { Mask = mask };
            return Owns(thread) && SetThreadSelectedCpuSetMasks(thread, mask == 0 ? null : &group,
                mask == 0 ? (ushort)0 : (ushort)1) != 0;
        }
    }

    private const string Kernel = "kernel32.dll";
    [LibraryImport(Kernel)] private static partial SafeProcessHandle OpenProcess(uint access, int inherit, int pid);
    [LibraryImport(Kernel, SetLastError = true)] private static partial SafeWaitHandle OpenThread(uint access, int inherit, int tid);
    [LibraryImport(Kernel)] private static partial int GetProcessIdOfThread(SafeWaitHandle thread);
    [LibraryImport(Kernel)] private static partial int GetExitCodeProcess(SafeProcessHandle process, out uint code);
    [LibraryImport(Kernel)] private static partial int QueryFullProcessImageNameW(SafeProcessHandle process, int flags, char* path, ref int size);
    [LibraryImport(Kernel)] private static partial int GetProcessTimes(SafeProcessHandle process, out long created, out long exit, out long kernel, out long user);
    [LibraryImport(Kernel)] private static partial int GetThreadTimes(SafeWaitHandle thread, out long created, out long exit, out long kernel, out long user);
    [LibraryImport(Kernel)] private static partial int GetProcessAffinityMask(SafeProcessHandle process, out ulong affinity, out ulong system);
    [LibraryImport(Kernel)] private static partial int SetProcessAffinityMask(SafeProcessHandle process, ulong mask);
    [LibraryImport(Kernel)] private static partial int GetProcessDefaultCpuSetMasks(SafeProcessHandle process, GroupMask* mask, ushort size, out ushort count);
    [LibraryImport(Kernel)] private static partial int SetProcessDefaultCpuSetMasks(SafeProcessHandle process, GroupMask* mask, ushort size);
    [LibraryImport(Kernel)] private static partial int GetThreadSelectedCpuSetMasks(SafeWaitHandle thread, GroupMask* mask, ushort size, out ushort count);
    [LibraryImport(Kernel)] private static partial int SetThreadSelectedCpuSetMasks(SafeWaitHandle thread, GroupMask* mask, ushort size);
}
