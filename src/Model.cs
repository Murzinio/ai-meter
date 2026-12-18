using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace AIMeter
{
    internal sealed class UsageWindow
    {
        // Language-neutral Short codes for the main window of each length. They select the default pill limit and
        // the weekly display, and give the length of windows without known boundaries.
        public const string ShortFiveHours = "5h", ShortWeek = "7d", ShortMonth = "month", ShortDay = "1d";

        public string Label;      // English translation key, resolved by Ui.LabelOf when displayed.
        public string DisplayLabel; // Optional caption that preserves Label as the metric identity.
        public string Suffix;     // Untranslated suffix, such as a model name.
        public string Short;      // Window kind: ShortFiveHours, ShortWeek, ShortMonth, ShortDay, "m" for a secondary limit or "$".
        public double Used;       // Percentage used, from 0 to 100.
        public DateTime? ResetsAt; // Local time.
        public DateTime? StartedAt; // Window start, when known or inferred from its duration.
        public Money Spent;       // Amount spent and monetary limit.
        public string RightText;  // Text or a translation key replacing the percentage, such as "unlimited".
        public Func<string> Detail; // Tooltip details resolved in the active language.
        public bool NoBar;        // A standalone value, without a percentage or bar.
        public DateTime? RunsOutAt; // Forecast exhaustion time, when earlier than the reset.
        public double? PacePerHour; // Estimated percentage points used per hour, when enough samples exist.
        public bool Budget;       // A user spending budget; unused funds do not expire.
        public bool Hidden;       // Pill-only metric; the card presents these values in its spending summary.
        public DateTime? CachedAt; // Last successful extra response, when a later request failed.
        public DateTime? MeasuredAt; // Original response time for an independently fetched extra metric.
        /// <summary>
        /// Optional account scope for this window, overriding Usage.Identity; null uses Usage.Identity.
        /// Unidentified marks a window whose account cannot be known, so history and forecasts must not attribute it.
        /// </summary>
        public string Account;
        public bool Unidentified;
        public double? Amount;    // Numeric standalone value, such as a balance or a count; never parse a translated caption.
        public string AmountUnit; // A currency, "credits", "percent", or CountPrefix and what is counted.

        /// <summary>Marks a unit that counts something, such as requests or tokens, rather than money.</summary>
        public const string CountPrefix = "count:";

        /// <summary>Whether an amount's unit is money: a currency or a service's credits, not a count or a share.</summary>
        public static bool IsMoneyUnit(string unit) { return unit != null && unit != "percent" && !unit.StartsWith(CountPrefix, StringComparison.Ordinal); }

        /// <summary>A unit as shown to people and apps, without the marker of a count.</summary>
        public static string UnitName(string unit)
        {
            return unit != null && unit.StartsWith(CountPrefix, StringComparison.Ordinal) ? unit.Substring(CountPrefix.Length) : unit;
        }
        public bool IsEstimated;
        public double Remaining { get { return Math.Max(0, Math.Min(100, 100 - Used)); } }

        /// <summary>Stable identity within a service for preferences, notifications and forecasts.</summary>
        public string Key { get { return Label + "|" + Suffix; } }

        /// <summary>Window duration from its boundaries or known limit type; null if unknown.</summary>
        public TimeSpan? Length
        {
            get
            {
                if (StartedAt.HasValue && ResetsAt.HasValue && ResetsAt.Value > StartedAt.Value) return ResetsAt.Value - StartedAt.Value;
                if (Short == ShortFiveHours || Label == "Session 5 h") return TimeSpan.FromHours(5);
                if (Short == ShortWeek || Label == "Week") return TimeSpan.FromDays(7);
                if (Short == ShortMonth) return TimeSpan.FromDays(30);
                if (Short == ShortDay) return TimeSpan.FromDays(1);
                return null;
            }
        }

        /// <summary>
        /// Map the Italian codes used by earlier service definitions ("7g", "mese", "1g") to the current ones,
        /// so user-written definitions keep their window length. Other values are returned unchanged.
        /// </summary>
        public static string NormaliseShort(string code)
        {
            if (code == "7g") return ShortWeek;
            if (code == "mese") return ShortMonth;
            if (code == "1g") return ShortDay;
            return code;
        }

        /// <summary>Whether a current percentage is available for bars, alerts and forecasts.</summary>
        public bool HasPercent { get { return !NoBar && RightText == null && !CachedAt.HasValue; } }
    }

    /// <summary>Today's model usage reported by a local agent, including its computed cost and tokens.</summary>
    internal sealed class ModelCost
    {
        public string Model;
        public double Cost;
        public long Tokens;
        public int Replies;
    }

    /// <summary>A service tip displayed in its card and notified once per window.</summary>
    internal sealed class Tip
    {
        public string Key;        // Provider and limit identity for notification deduplication.
        public string Kind;       // "unused" or "wait".
        public string Title, Text;
        public string Line;       // Short text for the service card.
    }

    /// <summary>Spending against a limit, expressed in the service's currency.</summary>
    internal sealed class Money
    {
        public double Used;
        public double Limit;
        public string Currency;   // "USD", "EUR"…

        public string Format(double v)
        {
            string sym = Currency == "EUR" ? "€" : Currency == "USD" ? "$" : Currency == "GBP" ? "£" : Currency == "CNY" ? "¥" : Currency;
            // Use the active locale's currency formatting with the service's currency symbol.
            var nf = (NumberFormatInfo)L.Culture.NumberFormat.Clone();
            nf.CurrencySymbol = sym;
            return v.ToString("C2", nf);
        }
    }

    internal sealed class Usage
    {
        public List<UsageWindow> Windows = new List<UsageWindow>();
        public string Source;     // "live", "cache", "log"
        public bool Idle;          // The answer left limits out because nothing is being used ("keepLast").
        public DateTime At;       // Time the data was collected.
        public string Identity;   // Opaque credential identity for forecast and alert isolation.
        /// <summary>Weekly usage breakdown, such as Claude Code versus Cowork.</summary>
        public List<KeyValuePair<string, double>> Breakdown = new List<KeyValuePair<string, double>>();
        /// <summary>Extra-credit or pay-as-you-go status resolved in the active language.</summary>
        public Func<string> CreditsNote;
        /// <summary>Whether paid usage beyond the plan's limits is enabled.</summary>
        public bool ExtraActive;
        /// <summary>
        /// Codex: whether purchased credits would be spent once the plan's limits are reached (a balance that is not
        /// clearly zero, or unlimited credits). Claude's counterpart is ExtraActive.
        /// </summary>
        public bool CreditsAvailable;
        /// <summary>
        /// How the account behind these windows is signed in, from a reading that also states paid usage beyond the
        /// plan: "plan" for Claude's usage endpoint, "chatgpt" or "apikey" for Codex's account/read; null when the
        /// reading does not say (logs, the Claude app's cache). Plan delegation needs it (Candidates.PlanRoom).
        /// </summary>
        public string SignIn;
        /// <summary>Today's, this week's and this month's spending in the active language.</summary>
        public Func<string> SpendNote;
        /// <summary>Today's models used through this service, as reported by OpenCode, Pi, Kilo and Hermes.</summary>
        public List<ModelCost> TodayModels;
        /// <summary>Copy usage with additional windows, preserving the original provider response.</summary>
        public Usage With(IEnumerable<UsageWindow> extra)
        {
            var u = new Usage { Source = Source, At = At, Identity = Identity, Breakdown = Breakdown, CreditsNote = CreditsNote, ExtraActive = ExtraActive, CreditsAvailable = CreditsAvailable, SignIn = SignIn, SpendNote = SpendNote, TodayModels = TodayModels };
            u.Windows.AddRange(Windows);
            u.Windows.AddRange(extra);
            return u;
        }

        /// <summary>
        /// Find the enclosing limit with the same label and no model or group suffix.
        /// Model usage also consumes that limit, so available room is the smaller of the two.
        /// </summary>
        public UsageWindow ParentOf(UsageWindow w)
        {
            if (w.Suffix == null) return null;
            foreach (var x in Windows) if (x != w && x.Suffix == null && x.Label == w.Label && x.HasPercent && x.Spent == null) return x;
            return null;
        }

        /// <summary>Effective room, capped by the enclosing limit when necessary.</summary>
        public double Room(UsageWindow w)
        {
            var p = ParentOf(w);
            return p == null ? w.Remaining : Math.Min(w.Remaining, p.Remaining);
        }

        /// <summary>Return the same data marked as cached.</summary>
        public Usage AsCache()
        {
            return new Usage { Windows = Windows, Idle = Idle, Source = "cache", At = At, Identity = Identity, Breakdown = Breakdown, CreditsNote = CreditsNote, ExtraActive = ExtraActive, CreditsAvailable = CreditsAvailable, SignIn = SignIn, SpendNote = SpendNote, TodayModels = TodayModels };
        }
    }

    internal sealed class Session
    {
        public string Kind;       // "Code · Desktop", "Cowork", "Codex · CLI", "Chat"…
        public string Title;
        public string Status;     // "busy", "idle", "app"
        public string Model;
        public string Provider;   // Provider id recorded by a coding agent ("openrouter"), used to place the session on its service card.
        public DateTime Updated;
        public string Note;       // Additional row details, such as context usage.
    }

    internal sealed class ProviderState
    {
        public string Id;         // "claude", "openai"
        public string Name;
        public string Plan;
        public bool Running;
        public List<Session> Sessions = new List<Session>();
        public Usage Usage;
        /// <summary>
        /// Free models the service offers. Read on its own, longer timer and kept apart from Usage, so a service
        /// without a readable usage endpoint can still list its free models. Null when it offers no list or none was read.
        /// </summary>
        public Catalogue Catalogue;
        public string Notice;     // Connection status message, when needed.
        public string Hint;       // Note about a secondary read that is not running, while the main usage still shows.
        /// <summary>A slow read of this service is running in the background (BackgroundRead): a refresh waits for it.</summary>
        public bool Refreshing;
        public bool NeedsLogin;
        public bool CanSignIn;    // Whether the notice offers a sign-in action managed by AI Meter.
        /// <summary>
        /// What that action opens for a definition-based service: null for its API key, "slot:" and the name of an
        /// extra value the request lacks (a "keys" entry, such as Cloudflare's account ID), or "settings" when the
        /// service turned down a request made with everything it needs, so the key and values are checked there.
        /// </summary>
        public string Fix;
        public List<LocalModel> Models;   // Loaded models, for local providers only.
        public long GpuUsed, GpuTotal;    // GPU memory in bytes of the card shown, for local providers only.
        public long GpuModels;            // The models' part of GpuUsed, on that card alone.
        public long RamUsed, RamTotal;    // System memory of this PC in bytes, for local providers only.
        /// <summary>
        /// Memory of the WSL virtual machine: what it holds on Windows and, while the distribution runs, what is in
        /// use and the total (its ceiling) as Linux sees them. Bytes; zero means unknown.
        /// </summary>
        public long WslUsed, WslTotal, WslHeld;
        public long WslTouched;                 // Memory Linux has asked Windows for: its total less what it never used.
        public long WslSwapUsed, WslSwapTotal;   // Swap inside WSL.

        /// <summary>
        /// An estimate of the memory WSL uses that Windows no longer keeps in RAM, compressed or paged out: what Linux
        /// has asked for, less what the virtual machine holds. Zero when either is unknown.
        /// </summary>
        public long WslOutside { get { return WslTouched > 0 && WslHeld > 0 ? Math.Max(0, WslTouched - WslHeld) : 0; } }
        public Tip Tip;           // Active tip, evaluated for each snapshot.
        public OffPeakStatus OffPeak;   // Off-peak pricing, for services whose definition states its hours.
        /// <summary>Lists models only, with no readable usage or limits (ServiceDefinition.CatalogueOnly): for AI apps, not for surfaces.</summary>
        public bool CatalogueOnly;

        public int Active { get { int n = 0; foreach (var s in Sessions) if (s.Status != "app") n++; return n; } }
        public int Busy { get { int n = 0; foreach (var s in Sessions) if (s.Status == "busy") n++; return n; } }

        /// <summary>A local-model service with no running server and no sessions: its card has nothing to show.</summary>
        public bool IsIdleLocal { get { return Models != null && !Running && Sessions.Count == 0; } }
    }

    /// <summary>A model loaded by a local server on Windows or WSL.</summary>
    /// <summary>
    /// How a memory figure is known (ADR 0006): what the server says of itself, what the system counts for its process,
    /// or an estimate of AI Meter's own.
    /// </summary>
    internal enum MemoryOrigin { Unknown, Reported, Measured, Estimated }

    /// <summary>
    /// What an engine says of the inside of a loaded model (ADR 0006, decision 7): its speed, its key-value cache and,
    /// for a mixture of experts, where the experts are. Every part is optional: what the engine does not report stays
    /// at its unknown value and is not shown.
    /// </summary>
    internal sealed class ModelSegments
    {
        public string Engine;                // The engine's name when it is not the server the model was found on; else null.
        public double TokensPerSecond;       // Average generation speed since the server started; zero means unknown.
        public int KvCapacity;               // Tokens the key-value cache can hold; zero means unknown.
        public long KvBytes;                 // An estimate of the cache's size from the model file's header; zero means unknown.
        public int Experts, ExpertsUsed;     // Experts of a mixture of experts and how many each token uses, from the file's header; zero means unknown.
        public string KvType;                // How the cache stores them, as the engine names it; null means unknown.
        public string ExpertsIn;             // "device", "host" or "disk"; null when unknown or not a mixture of experts.
        public int ExpertSlots;              // Experts kept in video memory; zero means none or unknown.
        public double ExpertHitRatio = -1;   // Share of routed experts found in video memory since the server started; -1 means unknown.
        public long ExpertBytesPerSecond;    // Experts moved to the card over the last interval; zero means none or unknown.

        /// <summary>Changes when what the card shows of these figures changes.</summary>
        public string Signature
        {
            get { return Engine + "|" + Math.Round(TokensPerSecond) + "|" + KvCapacity + KvType + ExpertsIn + ExpertSlots + "|" + (KvBytes >> 24) + "|" + Experts + "|" + Math.Round(ExpertHitRatio * 100) + "|" + (ExpertBytesPerSecond >> 24); }
        }
    }

    internal sealed class LocalModel
    {
        public string Name;
        public string Server;      // "Ollama", "LM Studio", "llama.cpp"…
        public string Where;       // "Windows" or "WSL".
        public string Detail;      // Parameter count and quantisation, when known.
        public long Vram, Ram;     // GPU and system memory in bytes; zero means unknown.
        public MemoryOrigin VramOrigin, RamOrigin;   // For video memory, known with Vram at zero means none, not unknown.
        public long RamMapped;     // The part of Ram mapped from files, such as a model file its server maps; zero means none or unknown.
        public long Swapped;       // Memory of its process moved to swap; zero means none or unknown.
        public long GpuShared;     // System memory its process shares with the graphics card; zero means none or unknown.
        /// <summary>The processes holding the model, to find the card it is on; null when unknown. Not shown.</summary>
        internal List<uint> GpuHolders;
        public long FileSize;      // Size of the model file; zero means unknown.
        public int Context;        // Loaded context size in tokens; zero means unknown.
        public int ContextUsed;    // Tokens in the largest active request; zero means unknown.
        public int? Busy;          // Active requests; null when the server does not report activity.
        public int Slots;          // Configured slot capacity; zero means unknown.
        public int Port;           // Port of the process that holds the model; zero means unknown.
        public string File;        // The model file as its server names it, when known.
        public string MonitoringNotice;
        public string Build;       // The build string of a llama-server interface that is awake: it names the engine behind it.
        public string Makes;       // "image", "audio" or "video" when the server states that is what the model gives; null for text or unknown.
        /// <summary>
        /// Found only by the interface every OpenAI-compatible server has, which a proxy to a cloud service has too:
        /// it counts as a local model only while its process holds memory worth one (ADR 0006, decision 6).
        /// </summary>
        public bool Generic;
        public ModelSegments Segments;   // What the engine says of the model's inside; null when it says nothing.
        public List<Session> Sessions = new List<Session>();   // CLI sessions using this model.

        public string Key { get { return Server + "|" + Where + "|" + Name; } }

        /// <summary>
        /// Whether what is on disk can be estimated: the file's size, some memory, and video memory that was read, be
        /// it zero. Among several models in WSL the video memory of each is not known, and the whole file less the
        /// system memory alone would call "on disk" what is on the card.
        /// </summary>
        public bool PlacementKnown { get { return FileSize > 0 && Vram + Ram > 0 && VramOrigin != MemoryOrigin.Unknown; } }

        /// <summary>
        /// An estimate of what is still only on disk: the model file less what is in video and system memory. Zero when
        /// it cannot be estimated, and for a server that keeps more than one copy of the weights in memory.
        /// </summary>
        public long OnDisk { get { return PlacementKnown ? Math.Max(0, FileSize - Vram - Ram) : 0; } }
    }

    internal sealed class Snapshot
    {
        public DateTime Taken = DateTime.Now;
        /// <summary>Every service read, including catalogue-only ones; MCP tools use them all.</summary>
        public List<ProviderState> Providers = new List<ProviderState>();

        /// <summary>The services the taskbar, panel, widget and tooltips show: all but catalogue-only ones, in the order Settings asks for.</summary>
        public List<ProviderState> Shown { get { return Ordered(Providers.Where(p => !p.CatalogueOnly)); } }

        /// <summary>
        /// The same services in the order Settings asks for: "name" (A to Z) / "nameDesc" (Z to A), "usage" (most used first)
        /// / "usageLeft" (least used first), "manual" (the stored ProviderOrder, then the rest), or the default order.
        /// </summary>
        internal static List<ProviderState> Ordered(IEnumerable<ProviderState> services)
        {
            var list = services.ToList();
            var s = Settings.Current;
            if (s == null) return list;
            switch (s.ProviderSort)
            {
                case "name":
                    return list.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                case "nameDesc":
                    return list.OrderByDescending(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                case "usage":
                    return list.OrderBy(p => UsageSortKey(p, false)).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                case "usageLeft":
                    return list.OrderBy(p => UsageSortKey(p, true)).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                case "manual":
                    if (s.ProviderOrder == null || s.ProviderOrder.Count == 0) return list;
                    var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < s.ProviderOrder.Count; i++) if (!string.IsNullOrEmpty(s.ProviderOrder[i]) && !rank.ContainsKey(s.ProviderOrder[i])) rank[s.ProviderOrder[i]] = i;
                    var manual = new List<ProviderState>();
                    var rest = new List<ProviderState>();
                    foreach (var p in list) if (rank.ContainsKey(p.Id)) manual.Add(p); else rest.Add(p);
                    manual.Sort((a, b) => rank[a.Id].CompareTo(rank[b.Id]));
                    manual.AddRange(rest);
                    return manual;
                default:
                    return list;
            }
        }

        /// <summary>Whether the provider has a readable usage percentage, and its remaining share (0..100) when it does.</summary>
        internal static bool TryUsageRank(ProviderState p, out double remaining)
        {
            remaining = 0;
            if (p.Usage == null) return false;
            var w = Ui.Primary(p);
            if (w == null || !w.HasPercent) w = p.Usage.Windows.FirstOrDefault(x => x.HasPercent);
            if (w == null) return false;
            remaining = w.Remaining;
            return !double.IsNaN(remaining) && !double.IsInfinity(remaining);
        }

        /// <summary>The ordering key for a provider by usage: remaining, negated for "most remaining first"; unreadable usage sorts last.</summary>
        internal static double UsageSortKey(ProviderState p, bool mostRemainingFirst)
        {
            double remaining;
            return TryUsageRank(p, out remaining) ? (mostRemainingFirst ? -remaining : remaining) : double.MaxValue;
        }

        /// <summary>Compact render signature, including the current minute for time-sensitive text.</summary>
        public string Signature()
        {
            var sb = new StringBuilder();
            sb.Append(DateTime.Now.ToString("HHmm"));
            foreach (var p in Providers)
            {
                sb.Append('|').Append(p.Id).Append(p.Running).Append(p.Plan).Append(p.Notice).Append(p.Hint).Append(p.NeedsLogin).Append(p.Tip != null ? p.Tip.Line : "");
                if (p.OffPeak != null)
                {
                    sb.Append(p.OffPeak.Active ? '1' : '0').Append(p.OffPeak.SummaryLine());
                    foreach (var line in p.OffPeak.LocalLines) sb.Append('\x1f').Append(line);
                }
                if (p.Usage != null)
                {
                    sb.Append(p.Usage.Source);
                    foreach (var w in p.Usage.Windows)
                    {
                        sb.Append(w.Key).Append((int)w.Used).Append(w.RightText).Append(w.CachedAt).Append(w.ResetsAt);
                        if (w.Spent != null) sb.Append(w.Spent.Used.ToString("R", CultureInfo.InvariantCulture)).Append('/').Append(w.Spent.Limit.ToString("R", CultureInfo.InvariantCulture));
                        sb.Append(w.RunsOutAt.HasValue ? w.RunsOutAt.Value.Ticks / TimeSpan.TicksPerMinute / 5 : 0);
                    }
                    if (p.Usage.TodayModels != null) foreach (var m in p.Usage.TodayModels) sb.Append(m.Model).Append((int)(m.Cost * 100)).Append(m.Tokens >> 10);
                }
                if (p.Catalogue != null) foreach (var m in p.Catalogue.Models) sb.Append(m.Id).Append(m.Expires);
                foreach (var s in p.Sessions) sb.Append(s.Kind).Append(s.Title).Append(s.Status).Append(s.Model).Append(s.Note);
                if (p.Models != null) sb.Append(p.GpuUsed >> 28).Append(p.GpuTotal >> 28).Append(p.GpuModels >> 28).Append(p.RamUsed >> 28).Append(p.WslUsed >> 28).Append(p.WslHeld >> 28).Append(p.WslSwapUsed >> 28);
                if (p.Models != null)
                    foreach (var m in p.Models)
                    {
                        sb.Append(m.Key).Append(m.Vram >> 26).Append(m.Ram >> 26).Append(m.Swapped >> 26).Append(m.FileSize >> 26).Append(m.Makes).Append(m.Segments == null ? "" : m.Segments.Signature).Append(m.Context);
                        sb.Append('|').Append(m.ContextUsed > 0 ? 1 + (m.ContextUsed >> 10) : 0);
                        sb.Append('|').Append(m.Detail).Append('|').Append(m.MonitoringNotice).Append('|').Append(m.Slots).Append('|').Append(m.Busy);
                        foreach (var s in m.Sessions) sb.Append(s.Title).Append(s.Status);
                    }
            }
            return sb.ToString();
        }
    }

    internal static class Json
    {
        private static readonly JavaScriptSerializer Ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 };

        public static Dictionary<string, object> Parse(string text)
        {
            try { return Ser.DeserializeObject(text) as Dictionary<string, object>; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        /// <summary>Bytes read since the last memory compaction.</summary>
        public static long BytesRead;

        public static Dictionary<string, object> ParseFile(string path)
        {
            try { string text = File.ReadAllText(path, Encoding.UTF8); BytesRead += text.Length; return Parse(text); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        /// <summary>Parse any JSON value; return null for invalid input.</summary>
        public static object ParseAny(string text)
        {
            try { return Ser.DeserializeObject(text); }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        public static string Serialize(object o) { return Ser.Serialize(o); }
        public static T Deserialize<T>(string s) { return Ser.Deserialize<T>(s); }

        public static Dictionary<string, object> Obj(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }

        public static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;
        }

        public static double? Num(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return null;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); }
            catch (FormatException) { return null; }
            catch (InvalidCastException) { return null; }
        }

        public static bool Bool(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v is bool && (bool)v;
        }

        public static DateTime? FromUnixMs(double? ms)
        {
            if (ms == null || ms <= 0) return null;
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms.Value).ToLocalTime();
        }

        public static DateTime? FromUnix(double? s) { return s == null ? null : FromUnixMs(s * 1000); }

        /// <summary>The objects in the array at key; empty when it is missing or not an array.</summary>
        public static IEnumerable<Dictionary<string, object>> Items(Dictionary<string, object> d, string key)
        {
            object v;
            var list = d != null && d.TryGetValue(key, out v) ? v as System.Collections.IList : null;
            return list == null ? new Dictionary<string, object>[0] : list.OfType<Dictionary<string, object>>().ToArray();
        }

        /// <summary>
        /// "2026-10-31" as that calendar day, whatever the local time zone; other ISO forms through FromIso. A plain
        /// date must not go through FromIso, which reads it as UTC midnight and moves it to the previous day west of UTC.
        /// </summary>
        public static DateTime? Day(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            DateTime d;
            if (DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return d.Date;
            var t = FromIso(s);
            return t.HasValue ? t.Value.Date : (DateTime?)null;
        }

        public static DateTime? FromIso(string s)
        {
            DateTime t;
            if (string.IsNullOrEmpty(s)) return null;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t))
                return DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime();
            return null;
        }
    }
}
