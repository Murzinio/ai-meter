using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AIMeter
{
    /// <summary>One graphics card: its memory, how much is in use, and how much each process uses on it alone.</summary>
    internal sealed class GpuCard
    {
        /// <summary>The PDH instance of the card ("LUID_0X…_0X…_PHYS_N"), or null for a reading that could not tell the cards apart.</summary>
        public string Key;
        public string Name;
        public long Total, Used;   // Bytes of video memory.
        public Dictionary<uint, long> ByProcess = new Dictionary<uint, long>();

        /// <summary>Whether the figures belong to this card alone, so that models can be placed on it.</summary>
        public bool Separate { get { return Key != null; } }

        /// <summary>Video memory the processes use on this card.</summary>
        public long UsageOf(IEnumerable<uint> pids)
        {
            long total = 0, v;
            foreach (var pid in pids.Distinct()) if (ByProcess.TryGetValue(pid, out v)) total += v;
            return total;
        }
    }

    /// <summary>
    /// GPU memory: how much each process uses and how much each graphics card has, from Windows (PDH) counters (the
    /// same as Task Manager) and from DXGI, which names each card by the LUID the counters use. Models in WSL are
    /// charged to the vmmemWSL process. On a PC with several cards (an integrated and a discrete one, or two discrete
    /// ones) the card shown is the one the models are on, and every figure shown is that card's.
    /// </summary>
    internal static class GpuMemory
    {
        private static IntPtr query, counter, sharedCounter, adapterCounter;
        private static DateTime readAt = DateTime.MinValue;
        private static Dictionary<uint, long> byPid = new Dictionary<uint, long>();
        private static Dictionary<uint, long> sharedByPid = new Dictionary<uint, long>();
        private static List<GpuCard> cards = new List<GpuCard>();
        private static List<DxgiCard> adapters;
        private static DateTime adaptersReadAt = DateTime.MinValue;
        private static long total = -1;

        /// <summary>Video memory in use per process over every card (bytes), read at most every 15 seconds.</summary>
        public static Dictionary<uint, long> ByProcess { get { Refresh(); return byPid; } }

        /// <summary>
        /// System memory each process shares with a graphics card (bytes): memory the card reads in place, or what did
        /// not fit in video memory. A driver can report a nonsense figure for a process: the caller bounds it.
        /// </summary>
        public static Dictionary<uint, long> SharedByProcess { get { Refresh(); return sharedByPid; } }

        /// <summary>
        /// The card to show: the one where the given processes (those holding the models) use the most video memory,
        /// otherwise the one with the most memory; null when no card is known.
        /// </summary>
        public static GpuCard CardFor(IEnumerable<uint> holders)
        {
            Refresh();
            return Choose(cards, holders);
        }

        /// <summary>How many separate cards are known, including linked physical cards; 0 when cards cannot be told apart.</summary>
        public static int CardCount { get { Refresh(); return SeparateCount(cards); } }

        internal static int SeparateCount(IEnumerable<GpuCard> list) { return list == null ? 0 : list.Count(c => c.Separate); }

        internal static GpuCard Choose(IList<GpuCard> cards, IEnumerable<uint> holders)
        {
            if (cards.Count == 0) return null;
            var pids = holders.ToList();
            GpuCard busiest = null;
            long most = 0;
            foreach (var card in cards)
            {
                long used = card.UsageOf(pids);
                if (used > most) { busiest = card; most = used; }
            }
            return busiest ?? cards.OrderByDescending(c => c.Total).First();
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQuery(string source, IntPtr user, out IntPtr q);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounter(IntPtr q, string path, IntPtr user, out IntPtr c);
        [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr q);
        [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr q);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetRawCounterArray(IntPtr c, ref uint size, out uint count, IntPtr buffer);

        [StructLayout(LayoutKind.Sequential)]
        private struct RawCounter { public uint Status; public uint TimeLow, TimeHigh; public long First, Second; public uint MultiCount; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RawItem { public IntPtr Name; public RawCounter Raw; }

        /// <summary>One instance of a PDH counter: its name, its status and its value.</summary>
        internal sealed class Sample
        {
            public string Instance;
            public uint Status;
            public long Value;

            public bool Valid { get { return Status == ValidData || Status == NewData; } }
        }

        private const uint ValidData = 0, NewData = 1;   // PDH_CSTATUS_VALID_DATA, PDH_CSTATUS_NEW_DATA

        /// <summary>
        /// Reads the counters at most every 15 seconds and pairs them with the cards. The cards come from DXGI whether or
        /// not the counters can be read, so a card stays known, with its memory, when its usage is not.
        /// </summary>
        private static void Refresh()
        {
            if ((DateTime.Now - readAt).TotalSeconds < 15) return;
            readAt = DateTime.Now;
            var processes = new List<Sample>();
            var adapterSamples = new List<Sample>();
            bool collected = false;
            try { collected = ReadCounters(processes, adapterSamples); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            if (collected) byPid = SumByProcess(processes, null);
            bool adaptersUpdated = adapters == null || (DateTime.Now - adaptersReadAt).TotalMinutes >= 10;
            if (adaptersUpdated)
            {
                adaptersReadAt = DateTime.Now;
                adapters = DxgiCards();
            }
            cards = NextCards(cards, adapters, processes, adapterSamples, collected, adaptersUpdated);
            if (cards.Count == 0) cards = new List<GpuCard> { Combined(adapterSamples) };
        }

        /// <summary>
        /// Updates the card list after a refresh. When the counters could not be read, the last reading stays, as long
        /// as the cards are the same: a re-read of the adapters that finds the same hardware keeps it too. New or
        /// removed hardware, or no reading yet, builds the cards from what is known.
        /// </summary>
        internal static List<GpuCard> NextCards(List<GpuCard> previous, IEnumerable<DxgiCard> adapters, IList<Sample> processes, IList<Sample> adapterSamples, bool collected, bool adaptersUpdated)
        {
            if (!collected && previous != null && previous.Count > 0 && (!adaptersUpdated || SameHardware(previous, adapters))) return previous;
            return Cards(adapters, processes, adapterSamples);
        }

        /// <summary>Whether the cards were built from these adapters: the same LUIDs, compared without the physical index.</summary>
        private static bool SameHardware(IEnumerable<GpuCard> cards, IEnumerable<DxgiCard> adapters)
        {
            var known = new HashSet<string>(cards.Where(c => c.Separate).Select(c => c.Key.Substring(0, c.Key.IndexOf("_PHYS_", StringComparison.Ordinal))));
            return known.SetEquals((adapters ?? Enumerable.Empty<DxgiCard>()).Select(a => a.Luid));
        }

        /// <summary>
        /// The "Dedicated Usage" counters of "GPU Process Memory" (VRAM, as in Task Manager) and "GPU Adapter Memory",
        /// through PDH: English names in every Windows language and a far lower start-up cost than reading the whole
        /// category. A query that cannot be set up or collected is closed, so the next reading tries again; returns
        /// whether the counters were collected. A counter whose values cannot be read fails the whole reading, so the
        /// cards and the processes on them always come from the same reading.
        /// </summary>
        private static bool ReadCounters(List<Sample> processes, List<Sample> adapterSamples)
        {
            if (query == IntPtr.Zero)
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) { query = IntPtr.Zero; return false; }
                if (PdhAddEnglishCounter(query, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out counter) != 0)
                {
                    PdhCloseQuery(query);
                    query = counter = sharedCounter = adapterCounter = IntPtr.Zero;
                    return false;
                }
                // Without this counter only the shared figures are missing.
                if (PdhAddEnglishCounter(query, @"\GPU Process Memory(*)\Shared Usage", IntPtr.Zero, out sharedCounter) != 0) sharedCounter = IntPtr.Zero;
                // Without this counter each card's usage falls back to the sum of its processes.
                if (PdhAddEnglishCounter(query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out adapterCounter) != 0) adapterCounter = IntPtr.Zero;
            }
            if (PdhCollectQueryData(query) != 0)
            {
                PdhCloseQuery(query);
                query = counter = sharedCounter = adapterCounter = IntPtr.Zero;
                return false;
            }
            var dedicated = ReadSamples(counter);
            var shared = sharedCounter == IntPtr.Zero ? new List<Sample>() : ReadSamples(sharedCounter);
            var onAdapters = adapterCounter == IntPtr.Zero ? new List<Sample>() : ReadSamples(adapterCounter);
            if (dedicated == null || shared == null || onAdapters == null) return false;
            processes.AddRange(dedicated);
            sharedByPid = SumByProcess(shared, null);
            adapterSamples.AddRange(onAdapters);
            return true;
        }

        /// <summary>
        /// One card per DXGI adapter, with its own usage and processes. A card without its own usage counter counts the
        /// sum of its processes, which counts memory shared between processes once per process; a card the counters do
        /// not list at all stays, with its memory and no usage, so that it is still the largest card when it is.
        /// </summary>
        internal static List<GpuCard> Cards(IEnumerable<DxgiCard> adapters, IList<Sample> processes, IList<Sample> adapterSamples)
        {
            var result = new List<GpuCard>();
            var keys = processes.Concat(adapterSamples).Select(s => CardKey(s.Instance)).Where(k => k != null).Distinct().ToList();
            foreach (var adapter in adapters)
            {
                var own = keys.Where(k => k.StartsWith(adapter.Luid + "_PHYS_", StringComparison.Ordinal)).ToList();
                if (own.Count == 0) own.Add(adapter.Luid + "_PHYS_0");
                foreach (var key in own)
                {
                    var card = new GpuCard { Key = key, Name = adapter.Name, Total = adapter.Total, ByProcess = SumByProcess(processes, key) };
                    var samples = adapterSamples.Where(s => CardKey(s.Instance) == key && s.Valid).ToList();
                    long used = samples.Count > 0 ? samples.Max(s => s.Value) : card.ByProcess.Values.Sum();
                    card.Used = Math.Min(used, card.Total);
                    result.Add(card);
                }
            }
            return result;
        }

        /// <summary>
        /// Without DXGI the cards cannot be told apart: the largest card's memory from the driver configuration, the
        /// busiest card's usage and every process's usage over all cards, as before cards were read one by one.
        /// </summary>
        private static GpuCard Combined(IList<Sample> adapterSamples)
        {
            if (total < 0) total = ReadTotal();
            long card = LargestValid(adapterSamples.Select(s => new KeyValuePair<uint, long>(s.Status, s.Value)));
            if (card < 0) card = byPid.Values.Sum();
            return new GpuCard { Total = total, Used = Math.Min(card, total > 0 ? total : long.MaxValue), ByProcess = byPid };
        }

        private const uint PdhMoreData = 0x800007D2;   // PDH_MORE_DATA: the size of the buffer the values need.

        /// <summary>Every instance of one PDH counter: empty when it has none, null when its values cannot be read.</summary>
        private static List<Sample> ReadSamples(IntPtr handle)
        {
            var samples = new List<Sample>();
            uint size = 0, count;
            uint status = PdhGetRawCounterArray(handle, ref size, out count, IntPtr.Zero);
            if (status != PdhMoreData) return status == 0 ? samples : null;   // No instances, or no answer.
            if (size == 0) return samples;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetRawCounterArray(handle, ref size, out count, buf) != 0) return null;
                int step = Marshal.SizeOf(typeof(RawItem));
                for (int k = 0; k < count; k++)
                {
                    var item = (RawItem)Marshal.PtrToStructure(buf + k * step, typeof(RawItem));
                    samples.Add(new Sample
                    {
                        Instance = Marshal.PtrToStringUni(item.Name) ?? "",
                        Status = item.Raw.Status,
                        Value = item.Raw.First,
                    });
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return samples;
        }

        /// <summary>
        /// "GPU Process Memory" instances (pid_1234_luid_0x…_phys_0[#n]) summed per process, over every card when card
        /// is null, otherwise on that card alone.
        /// </summary>
        internal static Dictionary<uint, long> SumByProcess(IEnumerable<Sample> samples, string card)
        {
            var map = new Dictionary<uint, long>();
            foreach (var sample in samples)
            {
                if (sample == null || !sample.Valid) continue;
                string name = sample.Instance;
                if (name == null || !name.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) continue;
                int us = name.IndexOf('_', 4);
                uint pid;
                if (us < 0 || !uint.TryParse(name.Substring(4, us - 4), out pid)) continue;
                if (card != null && CardKey(name) != card) continue;
                long v;
                map.TryGetValue(pid, out v);
                map[pid] = v + sample.Value;
            }
            return map;
        }

        /// <summary>
        /// The card part of a GPU counter instance, upper-case: "pid_1234_luid_0x00000000_0x0000d1c2_phys_0#1" gives
        /// "LUID_0X00000000_0X0000D1C2_PHYS_0". The physical index stays: linked cards share a LUID. Null when absent.
        /// </summary>
        internal static string CardKey(string instance)
        {
            string upper = (instance ?? "").ToUpperInvariant();
            int at = upper.IndexOf("LUID_0X", StringComparison.Ordinal);
            if (at < 0) return null;
            int phys = upper.IndexOf("_PHYS_", at, StringComparison.Ordinal);
            if (phys < 0) return null;
            int end = phys + 6;
            while (end < upper.Length && char.IsDigit(upper[end])) end++;
            return end == phys + 6 ? null : upper.Substring(at, end - at);
        }

        /// <summary>
        /// The largest of the PDH samples (status, value) whose status says the data is valid; -1 when none is. An
        /// invalid sample reads as 0 and must not hide the fallback.
        /// </summary>
        internal static long LargestValid(IEnumerable<KeyValuePair<uint, long>> samples)
        {
            long best = -1;
            foreach (var s in samples)
                if (s.Key == ValidData || s.Key == NewData) best = Math.Max(best, s.Value);
            return best;
        }

        // ================================================================ DXGI
        /// <summary>A graphics card as DXGI lists it: its LUID in the counters' form ("LUID_0X…_0X…"), name and memory.</summary>
        internal sealed class DxgiCard
        {
            public string Luid, Name;
            public long Total;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct AdapterDescription : IEquatable<AdapterDescription>
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId, DeviceId, SubSysId, Revision;
            public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow;
            public int LuidHigh;
            public uint Flags;

            public bool Equals(AdapterDescription other)
            {
                return string.Equals(Description, other.Description, StringComparison.Ordinal)
                    && VendorId == other.VendorId
                    && DeviceId == other.DeviceId
                    && SubSysId == other.SubSysId
                    && Revision == other.Revision
                    && DedicatedVideoMemory == other.DedicatedVideoMemory
                    && DedicatedSystemMemory == other.DedicatedSystemMemory
                    && SharedSystemMemory == other.SharedSystemMemory
                    && LuidLow == other.LuidLow
                    && LuidHigh == other.LuidHigh
                    && Flags == other.Flags;
            }

            public override bool Equals(object obj)
            {
                return obj is AdapterDescription && Equals((AdapterDescription)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = Description == null ? 0 : StringComparer.Ordinal.GetHashCode(Description);
                    hash = (hash * 397) ^ (int)VendorId;
                    hash = (hash * 397) ^ (int)DeviceId;
                    hash = (hash * 397) ^ (int)SubSysId;
                    hash = (hash * 397) ^ (int)Revision;
                    hash = (hash * 397) ^ DedicatedVideoMemory.GetHashCode();
                    hash = (hash * 397) ^ DedicatedSystemMemory.GetHashCode();
                    hash = (hash * 397) ^ SharedSystemMemory.GetHashCode();
                    hash = (hash * 397) ^ (int)LuidLow;
                    hash = (hash * 397) ^ LuidHigh;
                    hash = (hash * 397) ^ (int)Flags;
                    return hash;
                }
            }
        }

        // Only the methods called are declared with their signatures; the others hold their places in the table.
        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIFactory1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
            [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 adapter);
            void IsCurrent();
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIAdapter1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport();
            [PreserveSig] int GetDesc1(out AdapterDescription description);
        }

        [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1([In] ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object factory);

        /// <summary>
        /// The hardware graphics cards, without the software renderer. Listing them creates no device, so it does not
        /// wake a discrete card that is powered down. Empty when DXGI is not available.
        /// </summary>
        internal static List<DxgiCard> DxgiCards()
        {
            const int NotFound = unchecked((int)0x887A0002);   // DXGI_ERROR_NOT_FOUND: no more adapters.
            const uint Software = 2;                            // DXGI_ADAPTER_FLAG_SOFTWARE
            var result = new List<DxgiCard>();
            object created = null;
            try
            {
                var iid = typeof(IDXGIFactory1).GUID;
                if (CreateDXGIFactory1(ref iid, out created) != 0 || created == null) return result;
                var factory = (IDXGIFactory1)created;
                for (uint i = 0; ; i++)
                {
                    IDXGIAdapter1 adapter;
                    int hr = factory.EnumAdapters1(i, out adapter);
                    if (hr == NotFound || hr < 0 || adapter == null) break;
                    try
                    {
                        AdapterDescription d;
                        if (adapter.GetDesc1(out d) != 0 || (d.Flags & Software) != 0) continue;
                        long memory = (long)d.DedicatedVideoMemory.ToUInt64();
                        if (memory <= 0) continue;
                        result.Add(new DxgiCard
                        {
                            Luid = "LUID_0X" + ((uint)d.LuidHigh).ToString("X8", CultureInfo.InvariantCulture) + "_0X" + d.LuidLow.ToString("X8", CultureInfo.InvariantCulture),
                            Name = d.Description,
                            Total = memory,
                        });
                    }
                    finally { Marshal.ReleaseComObject(adapter); }
                }
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            catch (InvalidCastException) { }
            catch (COMException) { }
            finally { if (created != null) Marshal.ReleaseComObject(created); }
            return result;
        }

        /// <summary>From the video driver configuration (the same source as System Information): the largest card.</summary>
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
