// SPDX-License-Identifier: GPL-3.0-only
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using CurveAlign.App.Presentation;
using CurveAlign.Core;

namespace CurveAlign.App.Views;

internal enum TrayCommand { Open = 1, Scheduler, Toggle, Exit }

internal sealed class SchedulerTrayIcon : IDisposable
{
    private const int Callback = 0x8000 + 113;
    private const uint Add = 0, Modify = 1, Delete = 2, SetVersion = 4;
    private readonly HwndSource _source;
    private readonly uint _taskbarCreated;
    private readonly Func<TrayCommand, string> _label;
    private readonly Action<TrayCommand> _execute;
    private readonly Action _refresh;
    private bool _supportsScheduling;
    private bool _version4;
    private IconData _data;
    private bool _added;
    private bool _disposed;

    internal static bool IsAvailable(TrayCommand command, bool supported) =>
        supported || command is TrayCommand.Open or TrayCommand.Exit;

    internal static string Tooltip(Localizer localizer, bool supported, bool enabled, bool active, bool paused)
    {
        if (!supported)
            return ProductInfo.DisplayName;
        string status = enabled ? (active ? "tray_active" : "tray_idle") : (paused ? "tray_paused" : "tray_off");
        return "CurveTamer · " + localizer[status];
    }

    internal SchedulerTrayIcon(Window owner, Func<TrayCommand, string> label, Action<TrayCommand> execute,
        Action refresh)
    {
        _label = label;
        _execute = execute;
        _refresh = refresh;
        var handle = new WindowInteropHelper(owner).EnsureHandle();
        _source = HwndSource.FromHwnd(handle) ?? throw new InvalidOperationException();
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        _data = new IconData
        {
            Size = Marshal.SizeOf<IconData>(), Window = handle, Id = 1, Flags = 1 | 2 | 4 | 0x80,
            CallbackMessage = Callback, Tip = "", Info = "", InfoTitle = "", Icon = LoadIcon()
        };
        _source.AddHook(WndProc);
        AppDomain.CurrentDomain.ProcessExit += ProcessExit;
    }

    private static nint LoadIcon()
    {
        try
        {
            return LoadResourceIcon();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
            or InvalidOperationException or NotSupportedException)
        {
            System.Diagnostics.Trace.WriteLine(ex);
            // The published single-file host also carries the native ApplicationIcon.
            if (Environment.ProcessPath is { } path &&
                ExtractIconExW(path, 0, 0, out var small, 1) == 1 && small != 0)
                return small;
            throw;
        }
    }

    private static nint LoadResourceIcon()
    {
        using var stream = Application.GetResourceStream(new Uri("/Assets/logo.ico", UriKind.Relative))?.Stream
            ?? throw new FileNotFoundException("Assets/logo.ico");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        byte[] ico = buffer.ToArray();
        int count = BitConverter.ToUInt16(ico, 4);
        if (count == 0 || 6 + 16 * count > ico.Length)
            throw new InvalidDataException("Invalid ICO directory.");
        int size = Math.Max(GetSystemMetrics(49), 16); // SM_CXSMICON
        int best = Enumerable.Range(0, count).Select(i => 6 + 16 * i)
            .MinBy(i => Math.Abs((ico[i] == 0 ? 256 : ico[i]) - size));
        int length = BitConverter.ToInt32(ico, best + 8);
        int offset = BitConverter.ToInt32(ico, best + 12);
        var icon = CreateIconFromResourceEx(ico.AsSpan(offset, length).ToArray(), length, true,
            0x00030000, size, size, 0);
        if (icon == 0)
            throw new InvalidDataException("CreateIconFromResourceEx failed.");
        return icon;
    }

    internal bool Show(string tip, bool supportsScheduling)
    {
        if (_disposed)
            return false;
        _supportsScheduling = supportsScheduling;
        _data.Tip = tip;
        if (_added && Shell_NotifyIconW(Modify, ref _data))
            return true;
        _added = Shell_NotifyIconW(Add, ref _data);
        if (_added)
        {
            _data.Version = 4;
            _version4 = Shell_NotifyIconW(SetVersion, ref _data);
        }
        return _added;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (_disposed)
            return 0;
        if (_taskbarCreated != 0 && msg == _taskbarCreated)
        {
            _added = false;
            _source.Dispatcher.BeginInvoke(_refresh);
        }
        if (msg == Callback)
        {
            handled = true;
            int notification = (int)(lParam & 0xffff);
            if (notification is 0x0203 or 0x0401) // WM_LBUTTONDBLCLK, NIN_KEYSELECT
                _source.Dispatcher.BeginInvoke(() => _execute(TrayCommand.Open));
            else if (notification == 0x007B || (!_version4 && notification == 0x0205)) // WM_CONTEXTMENU / WM_RBUTTONUP
                _source.Dispatcher.BeginInvoke(OpenMenu);
        }
        return 0;
    }

    private void OpenMenu()
    {
        if (_disposed || !GetCursorPos(out var point))
            return;
        nint menu = CreatePopupMenu();
        if (menu == 0)
            return;
        try
        {
            foreach (var command in Enum.GetValues<TrayCommand>())
            {
                if (!IsAvailable(command, _supportsScheduling))
                    continue;
                if (command == TrayCommand.Exit)
                    AppendMenuW(menu, 0x0800, 0, "");
                AppendMenuW(menu, 0, (nuint)command, _label(command));
            }
            SetForegroundWindow(_data.Window);
            int selected = TrackPopupMenu(menu, 0x0102, point.X, point.Y, 0, _data.Window, 0);
            PostMessageW(_data.Window, 0, 0, 0);
            if (selected != 0 && !_disposed)
                _execute((TrayCommand)selected);
        }
        finally { DestroyMenu(menu); }
    }

    private void ProcessExit(object? sender, EventArgs e) => Shell_NotifyIconW(Delete, ref _data);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        AppDomain.CurrentDomain.ProcessExit -= ProcessExit;
        Shell_NotifyIconW(Delete, ref _data);
        if (!_source.IsDisposed)
            _source.RemoveHook(WndProc);
        DestroyIcon(_data.Icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public int Size;
        public nint Window;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint Balloon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint { public int X, Y; }

    private const string User = "user32.dll";
    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string file, int index, nint large, out nint small, uint count);
    [DllImport("shell32.dll", ExactSpelling = true)] private static extern bool Shell_NotifyIconW(uint message, ref IconData data);
    [DllImport(User, ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string message);
    [DllImport(User)] private static extern int GetSystemMetrics(int index);
    [DllImport(User)] private static extern nint CreateIconFromResourceEx(byte[] data, int length, bool icon, uint version, int width, int height, int flags);
    [DllImport(User)] private static extern bool DestroyIcon(nint icon);
    [DllImport(User)] private static extern bool GetCursorPos(out CursorPoint point);
    [DllImport(User)] private static extern nint CreatePopupMenu();
    [DllImport(User, ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(nint menu, uint flags, nuint id, string text);
    [DllImport(User)] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport(User)] private static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);
    [DllImport(User)] private static extern bool DestroyMenu(nint menu);
    [DllImport(User, ExactSpelling = true)] private static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
}
