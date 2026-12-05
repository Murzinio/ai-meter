using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Microsoft.Win32;

namespace AIMeter
{
    /// <summary>UI components shared by the widget, panel and taskbar pill.</summary>
    internal static partial class Ui
    {
        private static CultureInfo It { get { return L.Culture; } }

        // ------------------------------------------------------------ text and icons
        public static TextBlock Text(string text, double size, string brush, FontWeight? weight = null)
        {
            var t = new TextBlock { Text = text, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            if (weight.HasValue) t.FontWeight = weight.Value;
            return t;
        }

        public static TextBlock Glyph(string code, double size, string brush)
        {
            var t = new TextBlock { Text = code, FontFamily = Theme.Icons, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }

        public static Button IconButton(string glyph, string tip, RoutedEventHandler click)
        {
            var b = new Button { Content = glyph, ToolTip = tip };
            b.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
            b.Click += click;
            return b;
        }

        // ------------------------------------------------------------ touch
        /// <summary>
        /// Let a finger scroll the content vertically, as the wheel does: a ScrollViewer ignores touch unless panning
        /// is turned on. At either end the window stays still instead of shifting to show the boundary, which
        /// WPF windows do by default.
        /// </summary>
        public static ScrollViewer TouchScroll(ScrollViewer scroll)
        {
            scroll.PanningMode = PanningMode.VerticalOnly;
            scroll.ManipulationBoundaryFeedback += (o, e) => e.Handled = true;
            scroll.PreviewMouseWheel += (o, e) =>
            {
                if (e.Handled || ScrollsInside(e.OriginalSource as DependencyObject, scroll)) return;
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset - WheelDistance(e.Delta));
                e.Handled = true;
            };
            return scroll;
        }

        /// <summary>Pixels per wheel notch, the step WPF itself uses for a whole notch.</summary>
        private const double WheelNotchPixels = 48;

        /// <summary>
        /// Distance for a wheel message, in proportion to its delta. WPF scrolls a whole notch for every message
        /// whatever its delta, so a precision touchpad, which sends many small ones, scrolls several times too far.
        /// </summary>
        internal static double WheelDistance(int delta)
        {
            return delta * WheelNotchPixels / Mouse.MouseWheelDeltaForOneLine;
        }

        /// <summary>Whether the wheel belongs to a scrollable list between the source and the outer viewer.</summary>
        private static bool ScrollsInside(DependencyObject source, ScrollViewer outer)
        {
            for (var d = source; d != null && d != outer; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                var inner = d as ScrollViewer;
                if (inner != null && inner.ScrollableHeight > 0) return true;
            }
            return false;
        }

        /// <summary>
        /// Touch has no hover, so WPF never shows tooltips to a finger. In this window a press and hold on an element
        /// with a tooltip opens it above the element, until the next touch or until the window hides.
        /// </summary>
        public static void ToolTipsOnHold(Window w)
        {
            ToolTip open = null;
            Action close = () => { if (open != null) { open.IsOpen = false; open = null; } };
            w.AddHandler(Stylus.StylusSystemGestureEvent, new StylusSystemGestureEventHandler((o, e) =>
            {
                if (e.SystemGesture != SystemGesture.HoldEnter) return;
                var owner = ToolTipOwner(e.OriginalSource as DependencyObject);
                if (owner == null) return;
                close();
                open = owner.ToolTip as ToolTip ?? new ToolTip { Content = owner.ToolTip };
                open.PlacementTarget = owner;
                open.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
                open.IsOpen = true;
            }), true);
            w.PreviewStylusDown += (o, e) => close();
            w.IsVisibleChanged += (o, e) => close();
            w.Deactivated += (o, e) => close();
        }

        /// <summary>The nearest element, from the touched one outwards, that has a tooltip.</summary>
        internal static FrameworkElement ToolTipOwner(DependencyObject d)
        {
            while (d != null && !(d is Window))
            {
                var fe = d as FrameworkElement;
                if (fe != null && fe.ToolTip != null) return fe;
                d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        /// <summary>
        /// Default to the five-hour session, then a main non-monetary limit, then a monetary service limit,
        /// then a secondary limit.
        /// </summary>
        public static UsageWindow Primary(Usage u)
        {
            if (u == null) return null;
            return u.Windows.FirstOrDefault(w => w.Short == UsageWindow.ShortFiveHours) ?? u.Windows.FirstOrDefault(w => w.Spent == null && w.HasPercent && w.Short != "m")
                   // Use the service's monetary limit by default; a user budget requires an explicit choice.
                   ?? u.Windows.FirstOrDefault(w => w.HasPercent && !w.Budget && !w.Hidden && w.Short != "m")
                   ?? u.Windows.FirstOrDefault(w => w.HasPercent && !w.Budget && !w.Hidden);
        }

        /// <summary>Resolve the service's chosen limit for the pill, icon and tooltips.</summary>
        public static UsageWindow Primary(ProviderState p)
        {
            var shown = Shown(p, "5h");
            return shown.Length > 0 ? shown[0] : null;
        }

        /// <summary>
        /// Use the explicit limit choice, or select the tightest limit in automatic mode.
        /// Otherwise follow the global five-hour, weekly or combined display setting.
        /// </summary>
        public static UsageWindow[] Shown(ProviderState p, string metric)
        {
            if (p.Usage == null) return new UsageWindow[0];
            var s = Settings.Current;
            string choice;
            if (s != null && s.PillLimits.TryGetValue(p.Id, out choice) && !string.IsNullOrEmpty(choice))
            {
                var w = choice == "auto" ? Tightest(p.Usage) : p.Usage.Windows.FirstOrDefault(x => x.Key == choice);
                if (w != null) return new[] { w };
            }
            var five = Primary(p.Usage);
            var week = p.Usage.Windows.FirstOrDefault(w => w.Short == UsageWindow.ShortWeek);
            var list = metric == "week" ? new[] { week ?? five } : metric == "both" ? new[] { five, week } : new[] { five };
            return list.Where(x => x != null).Distinct().ToArray();
        }

        /// <summary>
        /// Select the smallest remaining percentage. A forecast only breaks ties: a five-hour session forecast to
        /// run out must not hide a weekly limit with less room left. Then prefer the longest window, which blocks work for longer.
        /// </summary>
        public static UsageWindow Tightest(Usage u)
        {
            var list = u.Windows.Where(w => w.HasPercent).ToList();
            if (list.Count == 0) return null;
            return list.OrderBy(w => Math.Round(w.Remaining)).ThenBy(w => w.RunsOutAt ?? DateTime.MaxValue)
                       .ThenByDescending(w => w.Length ?? TimeSpan.Zero).First();
        }

        /// <summary>Warn about forecast exhaustion even when the current remaining percentage is high.</summary>
        public static string LevelBrush(UsageWindow w, string brand)
        {
            string level = LevelBrush(w.Remaining, brand);
            return level == brand && w.RunsOutAt.HasValue ? "Caution" : level;
        }

        public static string LevelBrush(double remaining, string brand)
        {
            if (remaining <= 15) return "Critical";
            if (remaining <= 40) return "Caution";
            return brand;
        }

        // ------------------------------------------------------------ formatting
        public static string Ago(DateTime t)
        {
            if (t == DateTime.MinValue) return "";
            var s = (DateTime.Now - t).TotalSeconds;
            if (s < 60) return L.T("now");
            if (s < 3600) return L.F("{0} min", (int)(s / 60));
            if (s < 86400) return L.F("{0} h", (int)(s / 3600));
            return L.F("{0} d", (int)(s / 86400));
        }

        /// <summary>Format the age of a reading, such as "now" or "5 min ago".</summary>
        public static string AgoPhrase(DateTime t)
        {
            return (DateTime.Now - t).TotalSeconds < 60 ? L.T("just now") : L.F("{0} ago", Ago(t));
        }

        public static string Until(DateTime t)
        {
            var span = t - DateTime.Now;
            if (span.TotalSeconds < 0) span = TimeSpan.Zero;
            if (span.TotalDays >= 1) return L.F("{0} d {1} h", (int)span.TotalDays, span.Hours);
            if (span.TotalHours >= 1) return L.F("{0} h {1} min", (int)span.TotalHours, span.Minutes.ToString("00"));
            return L.F("{0} min", Math.Max(1, (int)span.TotalMinutes));
        }

        public static string ResetText(UsageWindow w, Usage u)
        {
            if (w.ResetsAt.HasValue && w.StartedAt.HasValue && (w.ResetsAt.Value - w.StartedAt.Value).TotalHours < 24)
            {
                // For sessions shorter than a day, show the start, end and remaining time. A whole day would read
                // as "01:00 → 01:00", so daily counters fall through to the reset phrase.
                var r = w.ResetsAt.Value;
                string span = w.StartedAt.Value.ToString("HH:mm", It) + " → " + r.ToString("HH:mm", It);
                return r > DateTime.Now ? L.F("{0}, in {1}", span, Until(r)) : span;
            }
            if (w.ResetsAt.HasValue)
            {
                var r = w.ResetsAt.Value;
                // "Tue 01:00" names a weekday. Past a week that weekday comes around again, so a calendar month
                // states the date, the same way a money limit does ("renews 1 Dec").
                bool longWindow = w.Length.HasValue && w.Length.Value.TotalDays >= 8;
                if (w.Spent != null || longWindow || (r - DateTime.Now).TotalDays >= 8)
                    return L.F("renews {0}", r.ToString("d MMM", It));
                if ((r - DateTime.Now).TotalHours < 24 && r.Date == DateTime.Today) return L.F("resets in {0}", Until(r));
                if ((r - DateTime.Now).TotalHours < 24) return L.F("resets tomorrow {0}", r.ToString("HH:mm", It));
                return L.F("resets {0}", r.ToString("ddd HH:mm", It));
            }
            if (u != null && u.Source == "cache") return L.F("updated {0}", AgoPhrase(u.At));
            return "";
        }

        /// <summary>Translate the limit label while preserving an optional model suffix.</summary>
        public static string LabelOf(UsageWindow w)
        {
            return w.Suffix == null ? L.T(w.Label) : L.T(w.Label) + " · " + w.Suffix;
        }

        public static string PrettyModel(string m)
        {
            if (string.IsNullOrEmpty(m)) return null;
            var c = Regex.Match(m, @"^claude-(opus|sonnet|haiku|fable)-(\d+)(?:-(\d{1,2}))?(?:-\d{8})?", RegexOptions.IgnoreCase);
            if (c.Success)
                return char.ToUpper(c.Groups[1].Value[0]) + c.Groups[1].Value.Substring(1) + " " + c.Groups[2].Value + (c.Groups[3].Success ? "." + c.Groups[3].Value : "");
            if (m.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase))
            {
                // Ids come from logs and remote lists: an empty part ("gpt-5-", "gpt--x") is skipped, not indexed.
                var parts = m.Substring(4).Split(new[] { '-' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) return m;
                return "GPT-" + parts[0] + string.Concat(parts.Skip(1).Select(p => " " + char.ToUpper(p[0]) + p.Substring(1)));
            }
            return m;
        }

        public static string PlanLabel(string plan)
        {
            if (string.IsNullOrEmpty(plan)) return null;
            return plan.ToUpperInvariant();
        }

        // ------------------------------------------------------------ components
        public static Border Card(UIElement child, Thickness padding)
        {
            var b = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = padding, Child = child };
            b.SetResourceReference(Border.BackgroundProperty, "Card");
            b.SetResourceReference(Border.BorderBrushProperty, "CardStroke");
            return b;
        }

        /// <summary>Summarise local models for tooltips.</summary>
        public static string LocalSummary(ProviderState p)
        {
            if (p.Models == null || p.Models.Count == 0) return L.T("Local models: none loaded");
            var lines = new List<string> { L.N(p.Models.Count, "{0} local model loaded", "{0} local models loaded") };
            foreach (var m in p.Models)
            {
                // A server shown under its own name (ComfyUI) is not named twice.
                var facts = LocalFacts(m);
                if (facts.Count > 0 && facts[0] == m.Name) facts.RemoveAt(0);
                lines.Add("• " + string.Join(" · ", new[] { m.Name }.Concat(facts)));
            }
            lines.AddRange(LocalMemoryLines(p));
            return string.Join("\n", lines);
        }

        /// <summary>The memories local models live in, one line each: the card, this PC and the WSL virtual machine.</summary>
        public static List<string> LocalMemoryLines(ProviderState p)
        {
            var lines = new List<string>();
            if (p.GpuTotal > 0) lines.Add(L.F("Video memory: {0}", GpuMemory.Value(p.GpuUsed, p.GpuTotal, ValueStyle.Long)));
            if (p.RamTotal > 0) lines.Add(SystemMemoryLines(p)[0]);
            if (p.WslTotal > 0) lines.Add(WslMemoryLines(p)[0]);
            return lines;
        }

        /// <summary>System memory of this PC, then how much of it the local models hold, wherever they run.</summary>
        public static List<string> SystemMemoryLines(ProviderState p)
        {
            var lines = new List<string> { L.F("System memory: {0}", GpuMemory.Value(p.RamUsed, p.RamTotal, ValueStyle.Long)) };
            long models = p.Models.Sum(m => m.Ram);
            if (models > 0) lines.Add(L.F("Local models: {0}", GpuMemory.Format(models)));
            return lines;
        }

        /// <summary>
        /// What WSL uses that is not in RAM: the part Windows compressed or paged out (an estimate) and the swap used
        /// inside WSL. Empty when neither is worth stating, which is the usual case.
        /// </summary>
        public static List<string> WslOutsideNotes(ProviderState p)
        {
            var notes = new List<string>();
            string pagedOut = WslPagedOutNote(p);
            if (pagedOut != null) notes.Add(pagedOut);
            if (p.WslSwapUsed >= WorthStating) notes.Add(L.F("{0} in swap", GpuMemory.Format(p.WslSwapUsed)));
            return notes;
        }

        /// <summary>What Windows compressed or paged out of WSL's memory (an estimate); null when not worth stating.</summary>
        public static string WslPagedOutNote(ProviderState p)
        {
            // The estimate is the difference of two readings taken apart, and the two disagree by some hundreds of megabytes
            // with nothing paged out (476 MB seen on an idle machine): below a gigabyte it says nothing.
            return p.WslOutside >= 4 * WorthStating ? L.F("~{0} compressed or paged out by Windows", GpuMemory.Format(p.WslOutside)) : null;
        }

        /// <summary>
        /// The tooltip of WSL's line under the PC's bar: why Linux's figure and the PC's differ, then its models and
        /// what it uses outside RAM.
        /// </summary>
        public static List<string> WslBranchLines(ProviderState p)
        {
            var lines = new List<string>();
            if (p.WslHeld > 0)
                lines.Add(L.F("WSL already uses {0} of the PC's physical memory. What Linux sees as available includes reusable cache and the room up to the virtual machine's limit. If WSL needs to grow, it takes the same memory available to Windows apps.", GpuMemory.Format(Math.Min(p.WslHeld, p.RamUsed))));
            long models = p.Models.Where(m => m.Where == "WSL").Sum(m => m.Ram);
            if (models > 0) lines.Add(L.F("Local models: {0}", GpuMemory.Format(models)));
            lines.AddRange(WslOutsideNotes(p));
            return lines;
        }

        /// <summary>Memory inside WSL, then what its models hold and what the virtual machine holds on Windows.</summary>
        public static List<string> WslMemoryLines(ProviderState p)
        {
            var lines = new List<string> { L.F("WSL memory: {0}", GpuMemory.Value(p.WslUsed, p.WslTotal, ValueStyle.Long)) };
            long models = p.Models.Where(m => m.Where == "WSL").Sum(m => m.Ram);
            if (models > 0) lines.Add(L.F("Local models: {0}", GpuMemory.Format(models)));
            if (p.WslHeld > 0) lines.Add(L.F("Held on Windows: {0}", GpuMemory.Format(p.WslHeld)));
            lines.AddRange(WslOutsideNotes(p));
            return lines;
        }

        /// <summary>Below this a part of a model's memory is noise (a rounding of the estimate, a few pages swapped) and is not stated.</summary>
        internal const long WorthStating = 256L << 20;

        /// <summary>
        /// Where a model is, one line per figure with how it is known (ADR 0006): reported by its server, measured
        /// from its process or estimated. For the tooltip, where there is room to say it.
        /// </summary>
        public static List<string> LocalPlacement(LocalModel m)
        {
            var lines = new List<string>();
            if (m.Vram > 0) lines.Add(L.F("Video memory: {0}", Sourced(m.Vram, m.VramOrigin)));
            if (m.Ram > 0) lines.Add(L.F("System memory: {0}", Sourced(m.Ram, m.RamOrigin)));
            if (m.RamMapped >= WorthStating) lines.Add(L.F("Mapped from files: {0}", GpuMemory.Format(m.RamMapped)));
            if (m.GpuShared >= WorthStating) lines.Add(L.F("Shared with the graphics card: {0}", GpuMemory.Format(m.GpuShared)));
            if (m.Swapped >= WorthStating) lines.Add(L.F("In swap: {0}", GpuMemory.Format(m.Swapped)));
            if (m.FileSize > 0) lines.Add(L.F("Model file: {0}", GpuMemory.Format(m.FileSize)));
            if (m.OnDisk >= WorthStating) lines.Add(L.F("Still on disk: about {0} (estimate)", GpuMemory.Format(m.OnDisk)));
            return lines;
        }

        /// <summary>
        /// The inside of a model as its engine reports it, one line per segment: the experts of a mixture of experts
        /// (where they are, how many the card keeps, how often a routed one is found there, what is being moved to
        /// the card) and the key-value cache. Empty for an engine that reports none of it.
        /// </summary>
        public static List<string> SegmentLines(LocalModel m)
        {
            var lines = new List<string>();
            var s = m.Segments;
            if (s == null) return lines;
            var experts = new List<string>();
            if (s.Experts > 0) experts.Add(s.ExpertsUsed > 0 ? L.F("{0} experts, {1} per token", s.Experts, s.ExpertsUsed) : L.F("{0} experts", s.Experts));
            if (s.ExpertsIn != null) experts.Add(L.T(s.ExpertsIn == "host" ? "in system memory" : s.ExpertsIn == "disk" ? "on disk" : "in video memory"));
            if (s.ExpertSlots > 0) experts.Add(L.F("{0} kept on the card", s.ExpertSlots));
            if (s.ExpertHitRatio >= 0) experts.Add(L.F("{0}% found there", Math.Round(s.ExpertHitRatio * 100)));
            if (s.ExpertBytesPerSecond >= (1L << 20)) experts.Add(L.F("{0}/s to the card", GpuMemory.Format(s.ExpertBytesPerSecond)));
            if (experts.Count > 0) lines.Add(L.F("MoE experts: {0}", string.Join(" · ", experts)));
            var cache = new List<string>();
            if (s.KvBytes >= WorthStating) cache.Add("~" + GpuMemory.Format(s.KvBytes));
            if (s.KvCapacity > 0) cache.Add(L.F("up to {0} tokens", Tokens(s.KvCapacity)));
            if (!string.IsNullOrEmpty(s.KvType)) cache.Add(s.KvType);
            if (cache.Count > 0) lines.Add(L.F("KV cache: {0}", string.Join(" · ", cache)));
            return lines;
        }

        /// <summary>Where a model is, in short: video memory, system memory, then what is on disk or in swap, when worth stating.</summary>
        public static List<string> MemoryFacts(LocalModel m)
        {
            var f = new List<string>();
            if (m.Vram > 0) f.Add(L.F("{0} VRAM", GpuMemory.Format(m.Vram)));
            if (m.Ram > 0) f.Add(L.F("{0} RAM", GpuMemory.Format(m.Ram)));
            if (m.OnDisk >= WorthStating) f.Add(L.F("~{0} on disk", GpuMemory.Format(m.OnDisk)));
            if (m.Swapped >= WorthStating) f.Add(L.F("{0} in swap", GpuMemory.Format(m.Swapped)));
            return f;
        }

        private static string Sourced(long bytes, MemoryOrigin origin)
        {
            string size = GpuMemory.Format(bytes);
            return origin == MemoryOrigin.Reported ? L.F("{0}, reported by the server", size)
                 : origin == MemoryOrigin.Measured ? L.F("{0}, measured from the process", size) : size;
        }

        /// <summary>
        /// Format a local model's server, location, memory and context for compact card text. Without the memory where
        /// the card draws it as the model's own bar, with these figures as its legend.
        /// </summary>
        public static List<string> LocalFacts(LocalModel m, bool memory = true)
        {
            var f = new List<string> { m.Where == "WSL" ? m.Server + " (WSL)" : m.Server };
            if (m.Segments != null && m.Segments.Engine != null) f.Add(m.Segments.Engine);
            if (m.Makes != null) f.Add(L.T(m.Makes == "image" ? "images" : m.Makes == "audio" ? "audio" : "video"));
            if (memory) f.AddRange(MemoryFacts(m));
            if (m.Context > 0) f.Add(L.F("{0} context", Tokens(m.Context)));
            if (m.Segments != null && m.Segments.TokensPerSecond >= 0.05) f.Add(L.F("{0} tok/s", m.Segments.TokensPerSecond.ToString("0.#", L.Culture)));
            if (m.Busy > 0) f.Add(L.T("working"));
            return f;
        }

        /// <summary>Shorten a model name by removing its provider prefix.</summary>
        public static string ShortModel(string model)
        {
            if (string.IsNullOrEmpty(model)) return model;
            int slash = model.LastIndexOf('/');
            return slash >= 0 && slash < model.Length - 1 ? model.Substring(slash + 1) : model;
        }

        /// <summary>Format token counts compactly: 32768 becomes 32K, 40000 becomes 40K.</summary>
        public static string Tokens(int n)
        {
            if (n < 1000) return n.ToString(It);
            double k = n % 1024 == 0 ? n / 1024.0 : n / 1000.0;
            return (k >= 10 ? Math.Round(k).ToString(It) : k.ToString("0.#", It)) + "K";
        }

        /// <summary>Summarise the limit each service shows, or its balance when it has no limit, for tooltips.</summary>
        public static string Summary(Snapshot s)
        {
            return string.Join("\n", s.Shown.Select(p =>
            {
                if (p.Models != null) return LocalSummary(p);
                var w = Primary(p) ?? Balance(p);
                string n = p.Name;
                string offPeak = p.OffPeak != null && p.OffPeak.Active ? " · " + L.T("Off-peak") : "";
                if (w == null) return L.F("{0}: no data", n) + offPeak;
                return L.F("{0}: {1} ({2})", n, Value(w, p.Usage, ValueStyle.Long), LabelOf(w)) +
                       (w.ResetsAt.HasValue ? L.F(", resets {0}", Alerts.When(w.ResetsAt.Value)) : "") +
                       (w.RunsOutAt.HasValue ? " · " + L.F("runs out {0}", Alerts.When(w.RunsOutAt.Value)) : "") + offPeak;
            }));
        }

        // ------------------------------------------------------------ limit values
        // Every surface states a limit the same way: what is left (or, if chosen in Settings, what is used), as a
        // percentage for quotas and as money for credit limits (or as a percentage, if chosen). A balance or a value the
        // service states as text is shown as it is. Notifications always say what is left: they warn that it runs out.

        /// <summary>How much a value says: the number alone (pill, tray), with "left" or "used" (cards), or also the total (tooltips, notifications).</summary>
        internal enum ValueStyle { Number, Short, Long }

        /// <summary>Whether limits show what is used instead of what is left (Settings → Where to see it).</summary>
        internal static bool ShowUsed { get { return Settings.Current != null && Settings.Current.LimitValues == "used"; } }

        /// <summary>Whether limits in money show a percentage instead of the amount.</summary>
        internal static bool MoneyAsPercent { get { return Settings.Current != null && Settings.Current.MoneyValues == "percent"; } }

        /// <summary>
        /// A limit's value as every surface shows it. Percentages use the effective room, capped by an enclosing limit,
        /// when <paramref name="u"/> is given. <paramref name="left"/> forces what is left, whatever the setting.
        /// </summary>
        public static string Value(UsageWindow w, Usage u, ValueStyle style, bool left = false)
        {
            if (w.RightText != null) return L.T(w.RightText);
            bool used = ShowUsed && !left;
            if (w.Spent != null && !MoneyAsPercent)
            {
                string amount = w.Spent.Format(used ? w.Spent.Used : Math.Max(0, w.Spent.Limit - w.Spent.Used));
                if (style == ValueStyle.Number) return amount;
                if (style == ValueStyle.Short) return L.F(used ? "{0} used" : "{0} left", amount);
                return L.F(used ? "{0} used of {1}" : "{0} left of {1}", amount, w.Spent.Format(w.Spent.Limit));
            }
            double room = u == null ? w.Remaining : u.Room(w);
            string percent = Math.Round(used ? 100 - room : room).ToString(It);
            if (style == ValueStyle.Number) return L.F("{0}%", percent);
            return L.F(used ? "{0}% used" : "{0}% left", percent);
        }

        /// <summary>
        /// A standalone value, shown where a service has no limit with a percentage: a balance or spending value before a
        /// count.
        /// </summary>
        public static UsageWindow Balance(ProviderState p)
        {
            if (p.Usage == null) return null;
            var values = p.Usage.Windows.Where(w => w.NoBar && w.RightText != null && !w.Hidden).ToList();
            return values.FirstOrDefault(w => w.AmountUnit == null || UsageWindow.IsMoneyUnit(w.AmountUnit)) ?? values.FirstOrDefault();
        }

        /// <summary>
        /// A limit's bar, drawn as its value reads: what is left, or what is used when that is chosen. The colour always
        /// follows what is left. A faint fill shows a model's own quota behind an enclosing limit that caps it.
        /// </summary>
        public static FrameworkElement LimitBar(double room, string brush, double height, double ghost = -1)
        {
            return ShowUsed ? Bar(100 - room, brush, height) : Bar(room, brush, height, ghost);
        }

        /// <summary>
        /// Draw remaining quota with an optional faint fill behind the effective room.
        /// The faint fill shows a model's own quota when an enclosing limit constrains it.
        /// </summary>
        public static FrameworkElement Bar(double remaining, string brush, double height, double ghost = -1)
        {
            var g = new Grid { Height = height, VerticalAlignment = VerticalAlignment.Center };
            var track = new Border { CornerRadius = new CornerRadius(height / 2) };
            track.SetResourceReference(Border.BackgroundProperty, "Track");
            g.Children.Add(track);
            if (ghost > remaining) g.Children.Add(Fill(ghost, brush, height, 0.3));
            g.Children.Add(Fill(remaining, brush, height, 1));
            return g;
        }

        private static FrameworkElement Fill(double value, string brush, double height, double opacity)
        {
            var host = new Grid();
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, value), GridUnitType.Star) });
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 100 - value), GridUnitType.Star) });
            var fill = new Border { CornerRadius = new CornerRadius(height / 2), MinWidth = value > 0 ? height : 0, Opacity = opacity };
            fill.SetResourceReference(Border.BackgroundProperty, brush);
            host.Children.Add(fill);
            return host;
        }
    }
}
