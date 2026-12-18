using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AIMeter
{
    /// <summary>Win32 calls used by the app. Anything expensive is avoided or cached.</summary>
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr h, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr h, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder buf, ref uint size);

        /// <summary>One process as Windows lists it. The working set is -1 when the listing did not carry it.</summary>
        internal sealed class ProcessEntry
        {
            public string Name;       // Executable name, lower-case.
            public uint Parent;
            public long WorkingSet;   // Bytes held in RAM.
        }

        [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int informationClass, IntPtr buffer, int length, out int needed);
        private const int SystemProcessInformation = 5;
        private static readonly object ProcessTableLock = new object();
        private static IntPtr processBuffer = IntPtr.Zero;
        private static int processBufferSize = 1 << 20;

        /// <summary>
        /// Every process with its name, parent and working set, from one system query. It is what every collection
        /// starts with, so its cost is the app's floor: on a PC with 618 processes it took 5.8 ms against 11.5 ms for
        /// a Toolhelp snapshot, which gives neither the working sets (10 ms more for each process asked through the
        /// Process class) nor, for protected processes such as the WSL virtual machine, a handle to ask them.
        /// The layout read is the documented one of 64-bit Windows; anywhere else, or if the query fails, the
        /// Toolhelp snapshot stands in, without working sets.
        /// </summary>
        public static Dictionary<uint, ProcessEntry> ProcessTable()
        {
            return (IntPtr.Size == 8 ? QueryProcessTable() : null) ?? ToolhelpProcessTable();
        }

        /// <summary>SYSTEM_PROCESS_INFORMATION entries, each followed by its threads and chained by NextEntryOffset.</summary>
        internal static Dictionary<uint, ProcessEntry> QueryProcessTable()
        {
            const int NextEntry = 0x00, NameLength = 0x38, NameBuffer = 0x40, ProcessId = 0x50, ParentId = 0x58, WorkingSetSize = 0x90, EntrySize = 0x100;
            lock (ProcessTableLock)
            {
                int length = 0;
                for (int attempt = 0; ; attempt++)
                {
                    if (processBuffer == IntPtr.Zero) processBuffer = Marshal.AllocHGlobal(processBufferSize);
                    int needed;
                    if (NtQuerySystemInformation(SystemProcessInformation, processBuffer, processBufferSize, out needed) == 0) { length = needed > 0 ? Math.Min(needed, processBufferSize) : processBufferSize; break; }
                    // Too small (processes start between two calls): grow past what was asked for, a few times at most.
                    Marshal.FreeHGlobal(processBuffer);
                    processBuffer = IntPtr.Zero;
                    if (attempt == 3 || needed <= 0 || needed > (256 << 20)) return null;
                    processBufferSize = needed + (256 << 10);
                }
                var map = new Dictionary<uint, ProcessEntry>();
                long start = processBuffer.ToInt64(), offset = 0;
                while (offset + EntrySize <= length)
                {
                    IntPtr entry = new IntPtr(start + offset);
                    int next = Marshal.ReadInt32(entry, NextEntry);
                    int nameBytes = (ushort)Marshal.ReadInt16(entry, NameLength);
                    long name = Marshal.ReadIntPtr(entry, NameBuffer).ToInt64();
                    // The name lies inside the same buffer; one that does not is not read.
                    bool inside = name >= start && name + nameBytes <= start + length;
                    map[(uint)Marshal.ReadIntPtr(entry, ProcessId).ToInt64()] = new ProcessEntry
                    {
                        Name = inside ? Marshal.PtrToStringUni(new IntPtr(name), nameBytes / 2).ToLowerInvariant() : "",
                        Parent = (uint)Marshal.ReadIntPtr(entry, ParentId).ToInt64(),
                        WorkingSet = Marshal.ReadIntPtr(entry, WorkingSetSize).ToInt64(),
                    };
                    if (next <= 0) break;
                    offset += next;
                }
                return map.Count == 0 ? null : map;
            }
        }

        /// <summary>The same table from a Toolhelp snapshot, which carries no working sets.</summary>
        internal static Dictionary<uint, ProcessEntry> ToolhelpProcessTable()
        {
            var map = new Dictionary<uint, ProcessEntry>();
            IntPtr snap = CreateToolhelp32Snapshot(0x2, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
            try
            {
                var e = new PROCESSENTRY32();
                e.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                bool ok = Process32FirstW(snap, ref e);
                while (ok)
                {
                    map[e.th32ProcessID] = new ProcessEntry { Name = (e.szExeFile ?? "").ToLowerInvariant(), Parent = e.th32ParentProcessID, WorkingSet = -1 };
                    ok = Process32NextW(snap, ref e);
                }
            }
            finally { CloseHandle(snap); }
            return map;
        }

        /// <summary>PROCESS_MEMORY_COUNTERS. A class, filled in place by Windows, so that it is never compared or copied by value.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private sealed class ProcessMemoryCounters
        {
            public uint Size = (uint)Marshal.SizeOf(typeof(ProcessMemoryCounters));
            public uint PageFaultCount;
            public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
        }

        [DllImport("psapi.dll")] private static extern bool GetProcessMemoryInfo(IntPtr process, [In, Out] ProcessMemoryCounters counters, uint size);

        /// <summary>
        /// The working set of one process, asked of the process itself: for a listing that carried none. Zero for a
        /// process that has ended or that gives no handle (a protected one).
        /// </summary>
        public static long WorkingSet(uint pid)
        {
            IntPtr handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (handle == IntPtr.Zero) return 0;
            try
            {
                var counters = new ProcessMemoryCounters();
                return GetProcessMemoryInfo(handle, counters, counters.Size) ? (long)counters.WorkingSetSize.ToUInt64() : 0;
            }
            finally { CloseHandle(handle); }
        }

        // --- job objects: a program and every process it starts, ended together -------------------
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);
        [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

        /// <summary>
        /// A new job holding the given process, so that EndJob ends it together with every process it starts after
        /// this call; IntPtr.Zero when Windows refuses. The job does not end its processes when closed: a program
        /// that finishes normally may leave behind a process it meant to keep, such as a background server.
        /// </summary>
        public static IntPtr JobFor(Process process)
        {
            IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero) return IntPtr.Zero;
            if (AssignProcessToJobObject(job, process.Handle)) return job;
            CloseHandle(job);
            return IntPtr.Zero;
        }

        /// <summary>Ends every process in the job.</summary>
        public static void EndJob(IntPtr job) { TerminateJobObject(job, 1); }

        public static void CloseJob(IntPtr job) { if (job != IntPtr.Zero) CloseHandle(job); }

        // --- listening TCP ports with their owning process (IPv4 and IPv6) -------------------
        [DllImport("iphlpapi.dll")] private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int af, int tableClass, uint reserved);

        /// <summary>TCP ports listening on this PC: port → owning process PID.</summary>
        public static Dictionary<int, uint> ListeningPorts()
        {
            var map = new Dictionary<int, uint>();
            foreach (int af in new[] { 2, 23 })   // AF_INET, AF_INET6
            {
                int rowSize = af == 2 ? 24 : 56, portOffset = af == 2 ? 8 : 20, pidOffset = af == 2 ? 20 : 52;
                int size = 0;
                GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, 3 /* TCP_TABLE_OWNER_PID_LISTENER */, 0);
                if (size <= 0) continue;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    if (GetExtendedTcpTable(buf, ref size, false, af, 3, 0) != 0) continue;
                    int n = Marshal.ReadInt32(buf);
                    for (int i = 0; i < n; i++)
                    {
                        IntPtr row = buf + 4 + i * rowSize;
                        int raw = Marshal.ReadInt32(row, portOffset);
                        int port = ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);   // Network byte order.
                        if (!map.ContainsKey(port)) map[port] = (uint)Marshal.ReadInt32(row, pidOffset);
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return map;
        }

        public static string ProcessPath(uint pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(1024);
                uint size = 1024;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : "";
            }
            finally { CloseHandle(h); }
        }

        [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr info, int size, out int returned);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CommandLineToArgvW(string line, out int count);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr h);

        /// <summary>A process's arguments, split as the C runtime does, or null if it cannot be read (other users, protected processes).</summary>
        public static string[] ProcessArguments(uint pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return null;
            IntPtr buf = IntPtr.Zero;
            try
            {
                // ProcessCommandLineInformation (60, Windows 8.1 and later) returns a UNICODE_STRING followed by its text.
                int size = 4096, returned;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    buf = Marshal.AllocHGlobal(size);
                    int status = NtQueryInformationProcess(h, 60, buf, size, out returned);
                    if (status == 0) break;
                    Marshal.FreeHGlobal(buf);
                    buf = IntPtr.Zero;
                    if (returned <= size || returned > 1 << 20) return null;
                    size = returned;
                }
                if (buf == IntPtr.Zero) return null;
                int length = Marshal.ReadInt16(buf) & 0xFFFF;
                IntPtr text = Marshal.ReadIntPtr(buf, IntPtr.Size);
                if (length == 0 || text == IntPtr.Zero) return null;
                return SplitArguments(Marshal.PtrToStringUni(text, length / 2));
            }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                CloseHandle(h);
            }
        }

        private static string[] SplitArguments(string line)
        {
            int count;
            IntPtr argv = CommandLineToArgvW(line, out count);
            if (argv == IntPtr.Zero) return null;
            try
            {
                var args = new string[count];
                for (int i = 0; i < count; i++) args[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                return args;
            }
            finally { LocalFree(argv); }
        }

        // --- power saving ------------------------------------------------
        [StructLayout(LayoutKind.Sequential)]
        private struct POWER_THROTTLING_STATE { public uint Version, ControlMask, StateMask; }

        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] private static extern bool SetThreadInformation(IntPtr h, int cls, ref POWER_THROTTLING_STATE info, int size);

        /// <summary>EcoQoS on the current thread: Windows runs it on the efficient, low-frequency cores.</summary>
        public static void EnableEcoQoSForCurrentThread()
        {
            try
            {
                var s = new POWER_THROTTLING_STATE { Version = 1, ControlMask = 1, StateMask = 1 };
                SetThreadInformation(GetCurrentThread(), 3 /* ThreadPowerThrottling */, ref s, Marshal.SizeOf(s));
            }
            catch (EntryPointNotFoundException) { }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
        [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);

        /// <summary>True if the PC is on battery or Battery Saver is on.</summary>
        public static bool SavingPower()
        {
            SYSTEM_POWER_STATUS s;
            if (!GetSystemPowerStatus(out s)) return false;
            return s.SystemStatusFlag == 1 || s.ACLineStatus == 0;
        }

        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        /// <summary>Per-monitor DPI (V2). Needed when the executable manifest is missing, i.e. when launched from PowerShell.</summary>
        public static void EnablePerMonitorDpi()
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch (EntryPointNotFoundException) { }
        }

        // --- windows and DWM -------------------------------------------------------
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWA_BORDER_COLOR = 34;
        public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

        public static bool SetDwm(IntPtr hwnd, int attr, int value)
        {
            try { return DwmSetWindowAttribute(hwnd, attr, ref value, 4) == 0; }
            catch (DllNotFoundException) { return false; }
        }

        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] public static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] public static extern int SetWindowLong(IntPtr h, int idx, int val);
        public const int WM_NCCALCSIZE = 0x0083;
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr DefWindowProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetDesktopWindow();

        public const int GWL_EXSTYLE = -20;
        public const int GWL_STYLE = -16;
        public const int WS_SYSMENU = 0x80000, WS_MINIMIZEBOX = 0x20000, WS_MAXIMIZEBOX = 0x10000;
        public const int WS_EX_TOOLWINDOW = 0x80;
        public const int WS_EX_TOPMOST = 0x8;
        public const int WS_EX_APPWINDOW = 0x40000;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;
        public const int WM_WINDOWPOSCHANGING = 0x46;

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

        public static void AddExStyle(IntPtr hwnd, int add, int remove)
        {
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, (ex | add) & ~remove);
        }

        // --- full screen and presentations -------------------------------------
        [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);

        /// <summary>True when the user is gaming, presenting or watching a video full screen.</summary>
        public static bool UserIsBusyFullscreen()
        {
            int st;
            if (SHQueryUserNotificationState(out st) != 0) return false;
            return st == 2 || st == 3 || st == 4; // BUSY, RUNNING_D3D_FULL_SCREEN, PRESENTATION_MODE
        }

        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder name, int size);
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        private const int WS_CAPTION = 0x00C00000;

        /// <summary>
        /// Whether a full-screen app covers the monitor of the given window (the taskbar): an exclusive-mode game or a
        /// presentation, or a foreground window without a title bar that covers the whole monitor, as a video player,
        /// a browser in full screen or a borderless game does. A maximised window keeps its title bar, so it is not
        /// full screen even when it covers an auto-hiding taskbar. The desktop and the taskbar themselves never count.
        /// </summary>
        public static bool FullScreenOver(IntPtr reference)
        {
            int st;
            if (SHQueryUserNotificationState(out st) == 0 && (st == 3 || st == 4)) return true;   // D3D full screen, presentation
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || reference == IntPtr.Zero || IsOwnWindow(fg)) return false;
            var name = new StringBuilder(64);
            GetClassName(fg, name, name.Capacity);
            if (IsShellSurface(name.ToString())) return false;
            IntPtr monitor = MonitorFromWindow(reference, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (MonitorFromWindow(fg, 2) != monitor) return false;
            var info = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            RECT r;
            if (!GetMonitorInfo(monitor, ref info) || !GetWindowRect(fg, out r)) return false;
            return CoversMonitor(r, info.rcMonitor, (GetWindowLong(fg, GWL_STYLE) & WS_CAPTION) == WS_CAPTION);
        }

        /// <summary>The desktop and the taskbars, which are in the foreground when nothing else is.</summary>
        internal static bool IsShellSurface(string windowClass)
        {
            return windowClass == "Progman" || windowClass == "WorkerW" || windowClass == "Shell_TrayWnd" || windowClass == "Shell_SecondaryTrayWnd";
        }

        /// <summary>A window covers a monitor in full screen when it has no title bar and reaches every edge.</summary>
        internal static bool CoversMonitor(RECT window, RECT monitor, bool hasTitleBar)
        {
            return !hasTitleBar && window.Left <= monitor.Left && window.Top <= monitor.Top && window.Right >= monitor.Right && window.Bottom >= monitor.Bottom;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        private const uint GW_HWNDPREV = 3;

        /// <summary>
        /// Put a window just above another when it has ended up beneath it in the z-order, leaving it where it is
        /// otherwise and every window above the other where they are: the taskbar pill above the taskbar, which
        /// File Explorer raises over it when a full-screen app closes, but never above what covers the taskbar.
        /// Returns whether it moved the window.
        /// </summary>
        public static bool KeepJustAbove(IntPtr window, IntPtr other)
        {
            if (window == IntPtr.Zero || other == IntPtr.Zero) return false;
            bool beneath = false;
            for (IntPtr h = GetWindow(window, GW_HWNDPREV); h != IntPtr.Zero; h = GetWindow(h, GW_HWNDPREV))
                if (h == other) { beneath = true; break; }
            if (!beneath) return false;
            // Placed after the window that is just above the other one, that is, between the two.
            IntPtr above = GetWindow(other, GW_HWNDPREV);
            SetWindowPos(window, above != IntPtr.Zero ? above : HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            return true;
        }

        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);

        /// <summary>
        /// The top-level window that holds the desktop icons: Progman, or the WorkerW that Windows moves them into
        /// (with a slideshow wallpaper, for one). "Show desktop" (Win + D) raises this window above every other, so
        /// what belongs to the desktop stays just above it rather than at the bottom of the z-order. Falls back to
        /// Progman without its icons; zero when File Explorer is not running.
        /// </summary>
        public static IntPtr FindDesktopIconsHost()
        {
            IntPtr shell = GetShellWindow();
            if (shell != IntPtr.Zero && FindWindowExW(shell, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return shell;
            for (IntPtr w = FindWindowExW(IntPtr.Zero, IntPtr.Zero, "WorkerW", null); w != IntPtr.Zero; w = FindWindowExW(IntPtr.Zero, w, "WorkerW", null))
                if (FindWindowExW(w, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return w;
            return shell;
        }

        /// <summary>Whether Windows keeps the window above every normal one ("always on top").</summary>
        public static bool IsTopmost(IntPtr hwnd) { return (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0; }

        /// <summary>
        /// Where a normal window goes in the z-order to sit just above another normal one, wherever that one is now:
        /// gives the window to insert it after and returns true, or returns false when it is already there. Hidden
        /// windows may stand between the two, as nothing of them is seen: the hidden owner that WPF gives the widget
        /// and Windows keeps beneath it, or a thread's input method window, which Windows moves about on its own.
        /// The answer is the nearest visible window above the other, unless that one is always on top: the other is
        /// then the highest normal window, and the answer is the lowest always-on-top window, hidden or not. That is
        /// the only safe one: a normal window inserted after an always-on-top window stays normal only when no
        /// other always-on-top window is beneath it, and becomes always on top itself otherwise, over full-screen
        /// apps too. HWND_TOP would not do: from a program that is not in the foreground it stops beneath the
        /// foreground window. Should the z-order change between this answer and the move, the window can still be
        /// promoted, so the caller looks again after moving it.
        /// </summary>
        internal static bool SlotJustAbove(IntPtr window, IntPtr other, out IntPtr insertAfter)
        {
            IntPtr above = GetWindow(other, GW_HWNDPREV), lowestOnTop = IntPtr.Zero;
            while (above != IntPtr.Zero && above != window && !IsWindowVisible(above))
            {
                if (lowestOnTop == IntPtr.Zero && IsTopmost(above)) lowestOnTop = above;
                above = GetWindow(above, GW_HWNDPREV);
            }
            bool onTop = above == IntPtr.Zero || IsTopmost(above);
            insertAfter = onTop && lowestOnTop != IntPtr.Zero ? lowestOnTop : above;
            return above != window;
        }

        // Application desktop toolbars ("appbars"): a registered window is told when a full-screen app opens or closes.
        public const int ABN_FULLSCREENAPP = 2;

        /// <summary>Register a window as an appbar that reserves no space, to receive ABN_FULLSCREENAPP as the given message.</summary>
        public static bool RegisterAppBar(IntPtr hwnd, uint callback)
        {
            var d = new APPBARDATA { hWnd = hwnd, uCallbackMessage = callback };
            d.cbSize = Marshal.SizeOf(d);
            return SHAppBarMessage(0 /* ABM_NEW */, ref d) != IntPtr.Zero;
        }

        /// <summary>Remove an appbar registration; Windows asks for it before the window is destroyed.</summary>
        public static void RemoveAppBar(IntPtr hwnd)
        {
            var d = new APPBARDATA { hWnd = hwnd };
            d.cbSize = Marshal.SizeOf(d);
            SHAppBarMessage(1 /* ABM_REMOVE */, ref d);
        }

        public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
        public const uint EVENT_SYSTEM_FOREGROUND = 3, EVENT_OBJECT_LOCATIONCHANGE = 0x800B;

        // --- notification area ----------------------------------------------------
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage, uEdge; public RECT rc; public IntPtr lParam; }
        [DllImport("shell32.dll")] private static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);

        /// <summary>Rectangle (physical pixels), edge and auto-hide state of the primary monitor's taskbar.</summary>
        public static void TaskbarPos(out RECT rect, out int edge, out bool autoHide)
        {
            var d = new APPBARDATA();
            d.cbSize = Marshal.SizeOf(d);
            SHAppBarMessage(5 /* ABM_GETTASKBARPOS */, ref d);
            rect = d.rc;
            edge = (int)d.uEdge;
            var s = new APPBARDATA();
            s.cbSize = Marshal.SizeOf(s);
            autoHide = ((long)SHAppBarMessage(4 /* ABM_GETSTATE */, ref s) & 1) != 0;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(string cls, string title);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        public const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPSIBLINGS = 0x04000000;
        public const int WS_POPUP = unchecked((int)0x80000000);

        /// <summary>The primary monitor's taskbar.</summary>
        public static IntPtr FindTaskbar() { return FindWindowW("Shell_TrayWnd", null); }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SetCurrentProcessExplicitAppUserModelID(string id);

        // --- window identity in the taskbar (System.AppUserModel.* properties) ------------------
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

        [StructLayout(LayoutKind.Explicit)]
        private struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; [FieldOffset(16)] public IntPtr pad; }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            void GetCount(out uint c);
            void GetAt(uint i, out PROPERTYKEY k);
            void GetValue(ref PROPERTYKEY k, out PROPVARIANT v);
            void SetValue(ref PROPERTYKEY k, ref PROPVARIANT v);
            void Commit();
        }

        [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

        /// <summary>
        /// Gives the window AI Meter's identity in the taskbar: its own button and icon instead of those of the host
        /// process (PowerShell, when launched from source). icon = "path,index" of the icon to show.
        /// </summary>
        public static void SetWindowAppId(IntPtr hwnd, string id, string icon, string name, string command)
        {
            try
            {
                var iid = new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
                IPropertyStore store;
                if (SHGetPropertyStoreForWindow(hwnd, ref iid, out store) != 0 || store == null) return;
                var fmt = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
                // Relaunch command, name and icon first, the identity last (as the documentation recommends).
                SetString(store, fmt, 2, command);
                SetString(store, fmt, 4, name);
                SetString(store, fmt, 3, icon);
                SetString(store, fmt, 5, id);
                store.Commit();
                Marshal.ReleaseComObject(store);
            }
            catch (COMException) { }
            catch (EntryPointNotFoundException) { }
        }

        private static void SetString(IPropertyStore store, Guid fmt, uint pid, string value)
        {
            if (value == null) return;
            var key = new PROPERTYKEY { fmtid = fmt, pid = pid };
            var v = new PROPVARIANT { vt = 31 /* VT_LPWSTR */, p = Marshal.StringToCoTaskMemUni(value) };
            try { store.SetValue(ref key, ref v); }
            finally { Marshal.FreeCoTaskMem(v.p); }
        }

        /// <summary>App identity for the taskbar: AI Meter windows group under its name and icon, not under PowerShell.</summary>
        public static void SetAppId(string id)
        {
            if (IsPackaged) return;   // In the MSIX package the identity is already the package's.
            try { SetCurrentProcessExplicitAppUserModelID(id); }
            catch (EntryPointNotFoundException) { }
        }

        /// <summary>
        /// Name and icon Windows uses for the app's notifications (per-user registry, as for unpackaged apps):
        /// without them, notifications started from PowerShell would appear as "Windows PowerShell".
        /// </summary>
        public static void RegisterAppIdentity(string id, string name, string iconPath)
        {
            if (IsPackaged) return;
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + id))
                {
                    if (k == null) return;
                    k.SetValue("DisplayName", name);
                    if (iconPath != null) k.SetValue("IconUri", iconPath);
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
        }

        // --- Start menu shortcut carrying the app identity (notification name and icon) -----------
        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr fd, uint flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int cmd);
            void SetShowCmd(int cmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr hwnd, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        [ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistFileW
        {
            void GetClassID(out Guid clsid);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string file, bool remember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
        }

        /// <summary>
        /// Creates (or updates) the Start menu shortcut carrying the app identity: Windows takes the name and icon of
        /// notifications and taskbar buttons from it. Without it, notifications show the technical identifier and no icon.
        /// </summary>
        public static void EnsureStartShortcut(string lnk, string target, string args, string workDir, string icon, int iconIndex, string appId)
        {
            if (IsPackaged) return;
            try
            {
                var link = (IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046")));
                bool exists = System.IO.File.Exists(lnk);
                if (exists) ((IPersistFileW)link).Load(lnk, 2 /* STGM_READWRITE */);
                else
                {
                    link.SetPath(target);
                    link.SetArguments(args ?? "");
                    link.SetWorkingDirectory(workDir ?? "");
                    link.SetIconLocation(icon, iconIndex);
                    link.SetDescription("AI Meter");
                }
                var store = (IPropertyStore)link;
                var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
                PROPVARIANT current;
                store.GetValue(ref key, out current);
                string have = current.vt == 31 ? Marshal.PtrToStringUni(current.p) : null;
                if (exists && have == appId) { Marshal.ReleaseComObject(link); return; }
                SetString(store, key.fmtid, 5, appId);
                store.Commit();
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(lnk));
                ((IPersistFileW)link).Save(lnk, true);
                Marshal.ReleaseComObject(link);
            }
            catch (COMException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.IO.IOException) { }
            catch (InvalidCastException) { }
        }

        /// <summary>Rewrites a plain shortcut from scratch, without an identity (Startup folder).</summary>
        public static void SaveShortcut(string lnk, string target, string args, string workDir, string icon, int iconIndex)
        {
            if (IsPackaged) return;
            try
            {
                var link = (IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046")));
                link.SetPath(target);
                link.SetArguments(args ?? "");
                link.SetWorkingDirectory(workDir ?? "");
                link.SetIconLocation(icon, iconIndex);
                link.SetDescription("AI Meter");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(lnk));
                ((IPersistFileW)link).Save(lnk, true);
                Marshal.ReleaseComObject(link);
            }
            catch (COMException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.IO.IOException) { }
            catch (InvalidCastException) { }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetCurrentPackagePath(ref int length, StringBuilder path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetCurrentPackageFamilyName(ref int length, StringBuilder name);

        /// <summary>The package family name of this process, such as Publisher.App_hash; null outside a package.</summary>
        public static string PackageFamilyName
        {
            get
            {
                try
                {
                    int n = 0;
                    if (GetCurrentPackageFamilyName(ref n, null) != 122 /* ERROR_INSUFFICIENT_BUFFER */) return null;
                    var name = new StringBuilder(n);
                    return GetCurrentPackageFamilyName(ref n, name) == 0 ? name.ToString() : null;
                }
                catch (EntryPointNotFoundException) { return null; }
            }
        }

        private const int NoPackage = 0, OwnPackage = 1, ForeignPackage = 2;
        private static int packageIdentity = -1;

#if AIMETER_TEST
        /// <summary>Test seam: when set, replaces the package-identity check so tests can exercise the packaged branches.</summary>
        internal static bool? PackagedOverride;
#endif

        private const int RESTART_NO_CRASH = 1, RESTART_NO_HANG = 2, RESTART_NO_REBOOT = 8;
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterApplicationRestart(string commandLine, int flags);

        /// <summary>
        /// Ask Windows to start the app again, quietly as at sign-in, after an update closed it: the Store closes a
        /// running app to install its update and does not bring it back. Not after a crash, a hang or a reboot, where
        /// the startup task already applies and a second start would open the panel.
        /// </summary>
        public static void RegisterRestartAfterUpdate()
        {
            RegisterApplicationRestart("--startup", RESTART_NO_CRASH | RESTART_NO_HANG | RESTART_NO_REBOOT);
        }

        /// <summary>True if the app runs from its own MSIX package (Microsoft Store).</summary>
        public static bool IsPackaged
        {
            get
            {
#if AIMETER_TEST
                if (PackagedOverride.HasValue) return PackagedOverride.Value;
#endif
                return PackageIdentity == OwnPackage;
            }
        }

        /// <summary>
        /// True if this copy of AI Meter, installed outside any package, was started inside another app's package, such
        /// as the Claude app's. It then has that package's identity and file-system virtualisation.
        /// </summary>
        public static bool InForeignPackage
        {
            get
            {
#if AIMETER_TEST
                if (PackagedOverride.HasValue) return false;
#endif
                return PackageIdentity == ForeignPackage;
            }
        }

        /// <summary>
        /// The package identity of this process. A process has one when it runs from a package, or when a packaged app
        /// started it inside its package; only in the first case is AI Meter's own code in the package's folder.
        /// </summary>
        private static int PackageIdentity
        {
            get
            {
                if (packageIdentity >= 0) return packageIdentity;
                try
                {
                    int n = 0;
                    if (GetCurrentPackagePath(ref n, null) == 15700 /* APPMODEL_ERROR_NO_PACKAGE */) return packageIdentity = NoPackage;
                    var path = new StringBuilder(n);
                    if (GetCurrentPackagePath(ref n, path) != 0) return packageIdentity = ForeignPackage;
                    string folder = path.ToString().TrimEnd('\\') + "\\";
                    return packageIdentity = AppDomain.CurrentDomain.BaseDirectory.StartsWith(folder, StringComparison.OrdinalIgnoreCase) ? OwnPackage : ForeignPackage;
                }
                catch (EntryPointNotFoundException) { return packageIdentity = NoPackage; }
            }
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);

        /// <summary>Screen rectangle of a window (physical pixels), empty if it cannot be read.</summary>
        public static RECT WindowRect(IntPtr h)
        {
            RECT r;
            return GetWindowRect(h, out r) ? r : default(RECT);
        }

        /// <summary>The thread that created a window, and its process.</summary>
        public static uint WindowThread(IntPtr h, out uint pid) { return GetWindowThreadProcessId(h, out pid); }

        /// <summary>Position and size of a window as text, to detect whether it has changed.</summary>
        public static string RectKey(IntPtr h)
        {
            RECT r;
            return GetWindowRect(h, out r) ? r.Left + "," + r.Top + "," + r.Right + "," + r.Bottom : "";
        }

        /// <summary>Left edge of the primary taskbar's notification area (physical pixels), 0 if it cannot be found.</summary>
        public static int TrayLeft()
        {
            IntPtr bar = FindWindowW("Shell_TrayWnd", null);
            IntPtr tray = bar == IntPtr.Zero ? IntPtr.Zero : FindWindowExW(bar, IntPtr.Zero, "TrayNotifyWnd", null);
            RECT r;
            return tray != IntPtr.Zero && GetWindowRect(tray, out r) && r.Right > r.Left ? r.Left : 0;
        }

        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

        /// <summary>True if the window belongs to this process.</summary>
        public static bool IsOwnWindow(IntPtr hwnd)
        {
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            return pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        }

        /// <summary>Taskbar edge: 0 left, 1 top, 2 right, 3 bottom.</summary>
        public static int TaskbarEdge()
        {
            var d = new APPBARDATA();
            d.cbSize = Marshal.SizeOf(d);
            SHAppBarMessage(5 /* ABM_GETTASKBARPOS */, ref d);
            return (int)d.uEdge;
        }
    }
}
