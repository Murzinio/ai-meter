using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AIMeter
{
    /// <summary>
    /// GPU memory: how much each process uses and how much the graphics card has, from Windows (PDH) counters
    /// (the same as Task Manager). Models in WSL are charged to the vmmemWSL process.
    /// </summary>
    internal static class GpuMemory
    {
        private static IntPtr query, counter, sharedCounter, adapterCounter;
        private static DateTime readAt = DateTime.MinValue;
        private static Dictionary<uint, long> byPid = new Dictionary<uint, long>();
        private static Dictionary<uint, long> sharedByPid = new Dictionary<uint, long>();
        private static long used;
        private static long total = -1;

        /// <summary>Video memory in use per process (bytes), read at most every 15 seconds.</summary>
        public static Dictionary<uint, long> ByProcess { get { Refresh(); return byPid; } }

        /// <summary>
        /// System memory each process shares with a graphics card (bytes): memory the card reads in place, or what did
        /// not fit in video memory. A driver can report a nonsense figure for a process: the caller bounds it.
        /// </summary>
        public static Dictionary<uint, long> SharedByProcess { get { Refresh(); return sharedByPid; } }

        /// <summary>Video memory in use on the busiest card (bytes), as Task Manager shows it.</summary>
        public static long Used { get { Refresh(); return used; } }

        /// <summary>Video memory of the largest card (bytes), 0 if unknown.</summary>
        public static long Total
        {
            get
            {
                if (total < 0) total = ReadTotal();
                return total;
            }
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQuery(string source, IntPtr user, out IntPtr q);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounter(IntPtr q, string path, IntPtr user, out IntPtr c);
        [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr q);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetRawCounterArray(IntPtr c, ref uint size, out uint count, IntPtr buffer);

        [StructLayout(LayoutKind.Sequential)]
        private struct RawCounter { public uint Status; public uint TimeLow, TimeHigh; public long First, Second; public uint MultiCount; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RawItem { public IntPtr Name; public RawCounter Raw; }

        /// <summary>
        /// The "Dedicated Usage" counter of "GPU Process Memory" (VRAM, as in Task Manager), through PDH: English names
        /// in every Windows language and a far lower start-up cost than reading the whole category.
        /// </summary>
        private static void Refresh()
        {
            if ((DateTime.Now - readAt).TotalSeconds < 15) return;
            readAt = DateTime.Now;
            var map = new Dictionary<uint, long>();
            try
            {
                if (query == IntPtr.Zero)
                {
                    if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) { query = IntPtr.Zero; return; }
                    if (PdhAddEnglishCounter(query, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out counter) != 0) return;
                    // Without this counter only the shared figures are missing.
                    if (PdhAddEnglishCounter(query, @"\GPU Process Memory(*)\Shared Usage", IntPtr.Zero, out sharedCounter) != 0) sharedCounter = IntPtr.Zero;
                    // Without this counter the card usage falls back to the sum of the processes.
                    if (PdhAddEnglishCounter(query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out adapterCounter) != 0) adapterCounter = IntPtr.Zero;
                }
                if (PdhCollectQueryData(query) != 0) return;
                map = ReadByProcess(counter);
                sharedByPid = sharedCounter == IntPtr.Zero ? new Dictionary<uint, long>() : ReadByProcess(sharedCounter);
                // Card usage from the adapter counter, as Task Manager shows it. The sum of the processes counts memory
                // shared between processes once per process (the desktop window manager alone can report most of the
                // card), so it is only the fallback.
                long card = adapterCounter == IntPtr.Zero ? -1 : ReadLargestAdapter(adapterCounter);
                if (card < 0 && map.Count > 0) card = map.Values.Sum();
                if (card >= 0) used = Math.Min(card, Total > 0 ? Total : long.MaxValue);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            finally { if (map.Count > 0) byPid = map; }
        }

        /// <summary>One counter of "GPU Process Memory" summed per process over its cards; empty when it cannot be read.</summary>
        private static Dictionary<uint, long> ReadByProcess(IntPtr handle)
        {
            var map = new Dictionary<uint, long>();
            uint size = 0, count;
            PdhGetRawCounterArray(handle, ref size, out count, IntPtr.Zero);
            if (size == 0) return map;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetRawCounterArray(handle, ref size, out count, buf) != 0) return map;
                int step = Marshal.SizeOf(typeof(RawItem));
                for (int k = 0; k < count; k++)
                {
                    var item = (RawItem)Marshal.PtrToStructure(buf + k * step, typeof(RawItem));
                    string name = Marshal.PtrToStringUni(item.Name) ?? "";   // pid_1234_luid_0x…_phys_0[#n]
                    int us = name.IndexOf('_', 4);
                    uint pid;
                    if (!name.StartsWith("pid_", StringComparison.OrdinalIgnoreCase) || us < 0 || !uint.TryParse(name.Substring(4, us - 4), out pid)) continue;
                    long v;
                    map.TryGetValue(pid, out v);
                    map[pid] = v + item.Raw.First;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return map;
        }

        /// <summary>
        /// "GPU Adapter Memory" per card (luid_0x…_phys_0): the busiest card, which is the one with the models; -1 when
        /// it cannot be read.
        /// </summary>
        private static long ReadLargestAdapter(IntPtr handle)
        {
            uint size = 0, count;
            PdhGetRawCounterArray(handle, ref size, out count, IntPtr.Zero);
            if (size == 0) return -1;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetRawCounterArray(handle, ref size, out count, buf) != 0) return -1;
                int step = Marshal.SizeOf(typeof(RawItem));
                var samples = new List<KeyValuePair<uint, long>>();
                for (int k = 0; k < count; k++)
                {
                    var item = (RawItem)Marshal.PtrToStructure(buf + k * step, typeof(RawItem));
                    samples.Add(new KeyValuePair<uint, long>(item.Raw.Status, item.Raw.First));
                }
                return LargestValid(samples);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        /// <summary>
        /// The largest of the PDH samples (status, value) whose status says the data is valid; -1 when none is. An
        /// invalid sample reads as 0 and must not hide the fallback.
        /// </summary>
        internal static long LargestValid(IEnumerable<KeyValuePair<uint, long>> samples)
        {
            const uint ValidData = 0, NewData = 1;   // PDH_CSTATUS_VALID_DATA, PDH_CSTATUS_NEW_DATA
            long best = -1;
            foreach (var s in samples)
                if (s.Key == ValidData || s.Key == NewData) best = Math.Max(best, s.Value);
            return best;
        }

        /// <summary>From the video driver configuration (the same source as System Information).</summary>
        private static long ReadTotal()
        {
            long best = 0;
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (cls == null) return 0;
                    foreach (var sub in cls.GetSubKeyNames())
                    {
                        if (sub.Length != 4) continue;
                        using (var k = cls.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            object v = k.GetValue("HardwareInformation.qwMemorySize") ?? k.GetValue("HardwareInformation.MemorySize");
                            long size = 0;
                            if (v is long) size = (long)v;
                            else if (v is int) size = (uint)(int)v;
                            else if (v is byte[] && ((byte[])v).Length >= 8) size = BitConverter.ToInt64((byte[])v, 0);
                            else if (v is byte[] && ((byte[])v).Length >= 4) size = BitConverter.ToUInt32((byte[])v, 0);
                            best = Math.Max(best, size);
                        }
                    }
                }
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            return best;
        }

        public static string Format(long bytes)
        {
            double gb = bytes / 1073741824.0;
            return gb >= 10 ? L.F("{0:0} GB", gb) : gb >= 1 ? L.F("{0:0.0} GB", gb) : L.F("{0:0} MB", bytes / 1048576.0);
        }

        /// <summary>A part of the memory and its total in the total's unit, such as "1.7/16 GB", for the narrow taskbar pill.</summary>
        public static string Pair(long part, long total)
        {
            bool gb = total >= 1073741824L;
            double unit = gb ? 1073741824.0 : 1048576.0;
            Func<double, string> number = v => v.ToString(gb && v < 10 ? "0.0" : "0", L.Culture);
            return number(part / unit) + "/" + number(total / unit) + (gb ? " GB" : " MB");
        }

        /// <summary>
        /// Video memory as the limits read (Settings → Where to see it): what is free by default, or what is in use,
        /// with the total in <see cref="Ui.ValueStyle.Long"/> style; the pill shows the pair alone.
        /// </summary>
        public static string Value(long used, long total, Ui.ValueStyle style)
        {
            long part = Ui.ShowUsed ? used : Math.Max(0, total - used);
            if (style == Ui.ValueStyle.Number) return Pair(part, total);
            return L.F(Ui.ShowUsed ? "{0} in use of {1}" : "{0} free of {1}", Format(part), Format(total));
        }
    }
}
