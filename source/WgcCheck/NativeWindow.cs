using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MesetaOverlayProbe;

internal static class NativeWindow
{
    private const int ExtendedStyle = -20;
    private const long Layered = 0x00080000;
    private const long Transparent = 0x00000020;
    private const long NoActivate = 0x08000000;
    private const long ToolWindow = 0x00000080;
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoZOrder = 0x0004;
    private const uint NoActivatePosition = 0x0010;
    private const uint FrameChanged = 0x0020;
    private const uint NoOwnerZOrder = 0x0200;
    private static readonly nint Topmost = -1;
    private const uint CloakedAttribute = 14;
    private const uint OwnerWindow = 4;
    private const uint QueryLimitedInformation = 0x1000;

    private static List<WindowTarget> ListWindows()
    {
        var result = new List<WindowTarget>();
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle) || IsCloaked(handle))
                return true;

            uint thread = GetWindowThreadProcessId(handle, out uint process);
            if (thread == 0 || process == (uint)Environment.ProcessId)
                return true;

            var buffer = new StringBuilder(512);
            if (GetWindowText(handle, buffer, buffer.Capacity) > 0)
                result.Add(new WindowTarget(handle, process, thread, buffer.ToString()));

            return true;
        }, 0);
        return result;
    }

    internal static NgsWindowCandidate[] EnumerateNgsCandidates()
    {
        var result = new List<NgsWindowCandidate>();
        var processes = new Dictionary<uint, (string? Executable, long Start)>();
        foreach (WindowTarget window in ListWindows())
        {
            if (GetWindow(window.Handle, OwnerWindow) != 0
                || (GetWindowLongPtr(window.Handle, ExtendedStyle).ToInt64() & ToolWindow) != 0)
                continue;

            if (!processes.TryGetValue(window.ProcessId, out var process))
            {
                process = ReadProcessIdentity(window.ProcessId);
                processes.Add(window.ProcessId, process);
            }
            if (!NgsWindowSelection.IsGameExecutable(process.Executable) || process.Start <= 0)
                continue;

            bool minimized = IsIconic(window.Handle);
            GetClientRect(window.Handle, out PixelRect bounds);
            result.Add(new NgsWindowCandidate(window with
            {
                ProcessStart = process.Start,
                ExecutableName = process.Executable
            }, bounds.Width, bounds.Height, minimized));
        }
        return result.ToArray();
    }

    private static (string? Executable, long Start) ReadProcessIdentity(uint process)
    {
        using SafeProcessHandle handle = OpenProcess(QueryLimitedInformation, false, process);
        if (handle.IsInvalid)
            return default;

        var path = new StringBuilder(1024);
        uint length = (uint)path.Capacity;
        string? executable = QueryFullProcessImageName(handle, 0, path, ref length)
            ? Path.GetFileName(path.ToString()) : null;
        return (executable, ReadProcessStart(handle));
    }

    private static long ReadProcessStart(SafeProcessHandle handle) =>
        GetProcessTimes(handle, out long start, out _, out _, out _) ? start : 0;

    internal static WindowTarget? Describe(nint handle, string title)
    {
        uint thread = GetWindowThreadProcessId(handle, out uint process);
        return thread == 0 ? null : new WindowTarget(handle, process, thread, title);
    }

    internal static bool IsSameTarget(WindowTarget target)
    {
        uint thread = GetWindowThreadProcessId(target.Handle, out uint process);
        if (thread == 0 || thread != target.ThreadId || process != target.ProcessId)
            return false;
        if (target.ProcessStart == 0)
            return true;

        using SafeProcessHandle handle = OpenProcess(QueryLimitedInformation, false, process);
        return !handle.IsInvalid && ReadProcessStart(handle) == target.ProcessStart;
    }

    internal static bool IsCloaked(nint handle) =>
        DwmGetWindowAttribute(handle, CloakedAttribute, out uint cloaked, sizeof(uint)) == 0 && cloaked != 0;

    internal static bool TryGetClientBounds(nint handle, out PixelRect bounds)
    {
        bounds = default;
        if (!GetClientRect(handle, out PixelRect client) || client.Width <= 0 || client.Height <= 0)
            return false;

        var origin = new PixelPoint();
        if (!ClientToScreen(handle, ref origin))
            return false;

        bounds = new PixelRect(origin.X, origin.Y, origin.X + client.Width, origin.Y + client.Height);
        return true;
    }

    internal static bool TryGetCursor(out PixelPoint cursor) => GetCursorPos(out cursor);

    internal static void SetOverlayStyles(nint handle, bool editing)
    {
        long styles = GetWindowLongPtr(handle, ExtendedStyle).ToInt64();
        int readError = Marshal.GetLastPInvokeError();
        if (styles == 0 && readError != 0)
            throw new Win32Exception(readError);

        long updated = styles | Layered | ToolWindow;
        updated = editing ? (updated & ~Transparent) | NoActivate : updated | Transparent | NoActivate;
        if (updated == styles)
            return;

        nint previousStyles = SetWindowLongPtr(handle, ExtendedStyle, (nint)updated);
        int writeError = Marshal.GetLastPInvokeError();
        if (previousStyles == 0 && writeError != 0)
            throw new Win32Exception(writeError);
        if (!SetWindowPos(handle, 0, 0, 0, 0, 0,
                          NoSize | NoMove | NoZOrder | NoActivatePosition | FrameChanged))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    internal static void MoveOverlay(nint handle, int x, int y)
    {
        if (!SetWindowPos(handle, Topmost, x, y, 0, 0, NoSize | NoActivatePosition | NoOwnerZOrder))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumWindowCallback(nint handle, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowCallback callback, nint parameter);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetWindowText(nint handle, StringBuilder text, int length);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint handle, out uint process);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetWindow(nint handle, uint command);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder name, ref uint length);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited,
        out long kernelTime, out long userTime);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowVisible(nint handle);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsIconic(nint handle);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint handle, out PixelRect bounds);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint handle, ref PixelPoint point);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(nint handle, out PixelRect bounds);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PixelPoint cursor);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(nint handle, uint attribute, out uint value, uint size);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true, ExactSpelling = true)]
    private static extern nint GetWindowLongPtr(nint handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true, ExactSpelling = true)]
    private static extern nint SetWindowLongPtr(nint handle, int index, nint value);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint handle, nint after, int x, int y, int width, int height, uint flags);
}

[StructLayout(LayoutKind.Sequential)]
internal struct PixelPoint
{
    public int X;
    public int Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PixelRect(int left, int top, int right, int bottom)
{
    public int Left = left;
    public int Top = top;
    public int Right = right;
    public int Bottom = bottom;
    public readonly int Width => Right - Left;
    public readonly int Height => Bottom - Top;
}

