using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Native
{
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetPackageFamilyName(IntPtr process, ref int length, System.Text.StringBuilder name);

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        internal uint Type;
        internal InputData Data;
    }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] internal MouseInput Mouse;
        [FieldOffset(0)] internal KeyInput Key;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        internal int X, Y;
        internal uint Data, Flags, Time;
        internal UIntPtr Extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInput
    {
        internal ushort Key, Scan;
        internal uint Flags, Time;
        internal UIntPtr Extra;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        internal uint Size, Usage, Pid;
        internal UIntPtr Heap;
        internal uint Module, Threads, Parent;
        internal int Priority;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Name;
    }

    private static uint WindowPid(IntPtr window)
    {
        uint pid;
        GetWindowThreadProcessId(window, out pid);
        return pid;
    }

    private static bool IsWhatsApp(uint pid)
    {
        try
        {
            using (var process = Process.GetProcessById((int)pid))
            {
                var name = new System.Text.StringBuilder(128);
                int capacity = name.Capacity;
                return GetPackageFamilyName(process.Handle, ref capacity, name) == 0 &&
                    name.ToString().Equals("5319275A.WhatsAppDesktop_cv1g1gvanyjgm", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch (ArgumentException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static bool IsCopyOwner(uint owner, uint target)
    {
        if (owner == target) return true;
        if (owner == 0) return false;
        IntPtr snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == new IntPtr(-1)) return false;
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
            for (bool found = Process32First(snapshot, ref entry); found; found = Process32Next(snapshot, ref entry))
                if (entry.Pid == owner)
                    return entry.Parent == target && entry.Name.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase);
            return false;
        }
        finally { CloseHandle(snapshot); }
    }

    private static Input Key(ushort key, bool up)
    {
        return new Input { Type = 1, Data = new InputData { Key = new KeyInput { Key = key, Flags = up ? 2u : 0u } } };
    }

    private static bool ModifierHeld()
    {
        return GetAsyncKeyState(0x10) < 0 || GetAsyncKeyState(0x11) < 0 || GetAsyncKeyState(0x12) < 0 ||
            GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0;
    }

    internal static async Task<string> CaptureSelection(IntPtr panel, IntPtr previous)
    {
        IntPtr target = GetForegroundWindow();
        if (target == panel && IsWhatsApp(WindowPid(previous)))
        {
            SetForegroundWindow(previous);
            target = GetForegroundWindow();
        }
        uint pid = WindowPid(target);
        if (!IsWhatsApp(pid)) throw new ToolError("请先在 WhatsApp Desktop 中拖选消息文字，再点击「翻译选区」。");

        var timer = Stopwatch.StartNew();
        while (ModifierHeld())
        {
            if (timer.ElapsedMilliseconds > 1800) throw new ToolError("请松开键盘上的修饰键后重试。");
            await Task.Delay(20);
        }
        if (GetForegroundWindow() != target) throw new ToolError("前台窗口已切换，请回到 WhatsApp 重试。");
        uint before = GetClipboardSequenceNumber();
        var keys = new[] { Key(0x11, false), Key(0x43, false), Key(0x43, true), Key(0x11, true) };
        if (before == 0 || SendInput((uint)keys.Length, keys, Marshal.SizeOf(typeof(Input))) != keys.Length)
            throw new ToolError("Windows 未能完成 Ctrl+C。请用 WhatsApp 的复制菜单，再点「翻译剪贴板」。");

        timer.Restart();
        while (timer.ElapsedMilliseconds < 950 && GetForegroundWindow() == target)
        {
            if (GetClipboardSequenceNumber() != before && OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    if (GetClipboardSequenceNumber() != before && IsCopyOwner(WindowPid(GetClipboardOwner()), pid))
                    {
                        IntPtr data = GetClipboardData(13); // CF_UNICODETEXT
                        IntPtr address = data == IntPtr.Zero ? IntPtr.Zero : GlobalLock(data);
                        if (address != IntPtr.Zero)
                        {
                            try { return Marshal.PtrToStringUni(address); }
                            finally { GlobalUnlock(data); }
                        }
                    }
                }
                finally { CloseClipboard(); }
            }
            await Task.Delay(25);
        }
        throw new ToolError("没有收到本次 Ctrl+C 复制的文字。请拖选消息后重试，或用 WhatsApp 的复制菜单，再点「翻译剪贴板」。");
    }
}
