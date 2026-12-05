using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace AIMeter
{
    /// <summary>
    /// Off-peak pricing: a definition states its weekly hours in its own time zone; the app says whether it is
    /// off-peak now, when that changes, and what the week looks like in local time.
    /// </summary>
    internal static class OffPeakTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("DeepSeek's and Z.ai's definitions state their off-peak hours", Definitions);
            test("An off-peak schedule that cannot be fully read is ignored", Invalid);
            test("Off-peak windows may run past midnight or the week's end, and time zones may be offsets or Windows IDs", WindowsAndZones);
            test("Off-peak starts are included and ends are not, on weekdays and weekends", ActiveHours);
            test("Off-peak hours are shown in local time, also across midnight and with half-hour offsets", LocalLines);
            test("The next off-peak change runs on past midnight and from Sunday into Monday", NextChange);
            test("Source-zone daylight saving transitions report the exact UTC change", SourceDst);
            test("Crossing an off-peak boundary or changing its schedule redraws the surfaces", Signature);
            test("Off-peak hours show on the card only once turned on, and never in the pill or its tooltip", Surfaces);
            test("A tight header never clips the off-peak badge", HeaderLayout);
            test("Every supported language words the off-peak hours", Translations);
        }

        private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

        private static ServiceDefinition Definition(string file)
        {
            string repository = Environment.GetEnvironmentVariable("AIMETER_REPOSITORY") ?? Environment.CurrentDirectory;
            return ServiceDefinition.FromJson(File.ReadAllText(Path.Combine(repository, "providers", file), Encoding.UTF8), "built-in");
        }

        private static OffPeakSchedule DeepSeek() { return Definition("deepseek.json").OffPeak; }
        private static OffPeakSchedule Zai() { return Definition("zai.json").OffPeak; }

        private static OffPeakSchedule Parse(string json) { return OffPeakSchedule.Parse(Json.Parse(json)); }

        /// <summary>A moment in December 2026, UTC: the 7th is a Monday.</summary>
        private static DateTime At(int day, int hour, int minute = 0, int second = 0)
        {
            return new DateTime(2026, 12, day, hour, minute, second, DateTimeKind.Utc);
        }

        private static TimeZoneInfo Offset(int minutes)
        {
            string id = "test " + minutes;
            return TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.FromMinutes(minutes), id, id);
        }

        private static string Intervals(OffPeakSchedule s) { return string.Join(" ", s.Week.Select(i => i.Start + "-" + i.End)); }

        private static void Definitions()
        {
            var deepSeek = DeepSeek();
            Assert(deepSeek != null && deepSeek.Discount == "50% off" && deepSeek.Note == "Chinese public holidays are also off-peak all day.", "DeepSeek's off-peak pricing was not read.");
            // Monday to Friday 00-01, 04-06 and 10-24, running on into each following day; the weekend all day.
            Assert(Intervals(deepSeek) == "0-60 240-360 600-1500 1680-1800 2040-2940 3120-3240 3480-4380 4560-4680 4920-5820 6000-6120 6360-10080",
                "DeepSeek's week is wrong: " + Intervals(deepSeek));
            var zai = Zai();
            Assert(zai != null && zai.Discount == "50% fewer model credits" && zai.Note == null, "Z.ai's off-peak pricing was not read.");
            Assert(Intervals(zai) == "0-360 600-1800 2040-3240 3480-4680 4920-6120 6360-10080", "Z.ai's week is wrong: " + Intervals(zai));
        }

        private static void Invalid()
        {
            Assert(OffPeakSchedule.Parse(null) == null, "A missing schedule was read.");
            foreach (var json in new[]
            {
                "{}", "{\"windows\":[]}", "{\"windows\":\"all\"}", "{\"windows\":[1]}",
                "{\"windows\":[{\"start\":\"00:00\"}]}",
                "{\"windows\":[{\"start\":\"25:00\",\"end\":\"26:00\"}]}",
                "{\"windows\":[{\"start\":\"24:00\",\"end\":\"01:00\"}]}",
                "{\"windows\":[{\"start\":\"1:00\",\"end\":\"02:00\"}]}",
                "{\"windows\":[{\"start\":\"00:00\",\"end\":\"24:01\"}]}",
                "{\"windows\":[{\"days\":[\"monday\"],\"start\":\"00:00\",\"end\":\"01:00\"}]}",
                "{\"windows\":[{\"days\":[],\"start\":\"00:00\",\"end\":\"01:00\"}]}",
                "{\"windows\":[{\"days\":[\"mon\",2],\"start\":\"00:00\",\"end\":\"01:00\"}]}",
                "{\"windows\":[{\"days\":[\"all\",\"monday\"],\"start\":\"00:00\",\"end\":\"01:00\"}]}",
                "{\"timezone\":123,\"windows\":[{\"start\":\"00:00\",\"end\":\"01:00\"}]}",
                "{\"timezone\":\"Nowhere\",\"windows\":[{\"start\":\"00:00\",\"end\":\"01:00\"}]}",
            })
                Assert(Parse(json) == null, "An unreadable schedule was accepted: " + json);
        }

        private static void WindowsAndZones()
        {
            var night = Parse("{\"windows\":[{\"days\":[\"sun\"],\"start\":\"22:00\",\"end\":\"02:00\"}]}");
            Assert(Intervals(night) == "0-120 9960-10080", "A window past Sunday midnight was not wrapped: " + Intervals(night));
            Assert(night.Evaluate(At(13, 23), TimeZoneInfo.Utc).NextChangeLocal == At(14, 2), "A wrapped window ends at the wrong time.");

            var always = Parse("{\"windows\":[{\"days\":\"all\",\"start\":\"00:00\",\"end\":\"24:00\"}]}");
            var status = always.Evaluate(At(9, 12), TimeZoneInfo.Utc);
            Assert(status.Active && !status.NextChangeLocal.HasValue, "A schedule that never changes announced a change.");
            Assert(status.LocalLines.SequenceEqual(new[] { "Mon–Sun: All day" }) && status.SummaryLine() == "Off-peak now", "A schedule that never changes is worded wrongly.");

            foreach (var zone in new[] { "+08:00", "UTC+8" })
                Assert(OffPeakSchedule.ParseZone(zone).BaseUtcOffset == TimeSpan.FromHours(8), "Wrong offset for " + zone);
            Assert(OffPeakSchedule.ParseZone("-08:00").BaseUtcOffset == TimeSpan.FromHours(-8), "Wrong offset for -08:00");
            Assert(OffPeakSchedule.ParseZone("UTC-5").BaseUtcOffset == TimeSpan.FromHours(-5), "Wrong offset for UTC-5");
            Assert(OffPeakSchedule.ParseZone("China Standard Time").BaseUtcOffset == TimeSpan.FromHours(8), "A Windows time zone ID was not found.");

            // Equal endpoints span all 24 hours; duplicate days and overlapping or touching windows merge.
            var fullDay = Parse("{\"windows\":[{\"days\":[\"mon\",\"mon\"],\"start\":\"00:00\",\"end\":\"00:00\"}]}");
            Assert(Intervals(fullDay) == "0-1440", "Equal endpoints did not span a full day: " + Intervals(fullDay));
            var merged = Parse("{\"windows\":[{\"days\":[\"tue\",\"tue\"],\"start\":\"01:00\",\"end\":\"03:00\"},{\"days\":[\"tue\"],\"start\":\"02:00\",\"end\":\"04:00\"},{\"days\":[\"tue\"],\"start\":\"04:00\",\"end\":\"05:00\"}]}");
            Assert(Intervals(merged) == "1500-1740", "Overlapping and touching windows did not merge: " + Intervals(merged));

            // Z.ai's hours as it states them, in UTC+8: the same moments.
            var china = Parse("{\"timezone\":\"+08:00\",\"windows\":[{\"days\":[\"mon\"],\"start\":\"18:00\",\"end\":\"24:00\"}]}");
            var at = china.Evaluate(At(7, 11), TimeZoneInfo.Utc);
            Assert(at.Active && at.NextChangeLocal == At(7, 16), "A schedule in UTC+8 was evaluated in the wrong zone.");
            Assert(at.LocalLines.SequenceEqual(new[] { "Mon: 10:00–16:00" }), "A schedule in UTC+8 was converted wrongly: " + string.Join("; ", at.LocalLines));
        }

        private static void ActiveHours()
        {
            var s = DeepSeek();
            Func<DateTime, bool> active = t => s.Evaluate(t, TimeZoneInfo.Utc).Active;
            Assert(!active(At(7, 2)) && !active(At(9, 8)), "Weekday peak hours count as off-peak.");
            Assert(active(At(7, 5)), "The weekday gap between the peaks is not off-peak.");
            Assert(active(At(7, 20)), "The weekday evening is not off-peak.");
            Assert(active(At(12, 2)) && active(At(13, 8)), "The weekend is not off-peak all day.");
            Assert(active(At(7, 0, 59, 59)) && !active(At(7, 1)), "The end of a window is included.");
            Assert(!active(At(7, 3, 59, 59)) && active(At(7, 4)), "The start of a window is not included.");

            var zai = Zai();
            Assert(!zai.Evaluate(At(7, 6), TimeZoneInfo.Utc).Active && zai.Evaluate(At(7, 10), TimeZoneInfo.Utc).Active
                && zai.Evaluate(At(12, 8), TimeZoneInfo.Utc).Active, "Z.ai's peak hours are wrong.");
        }

        private static void Lines(TimeZoneInfo zone, params string[] expected)
        {
            var lines = DeepSeek().Evaluate(At(9, 12), zone).LocalLines;
            Assert(lines.SequenceEqual(expected), "Wrong hours in " + zone.Id + ": " + string.Join("; ", lines));
        }

        private static void LocalLines()
        {
            Lines(TimeZoneInfo.Utc, "Mon–Fri: 00:00–01:00, 04:00–06:00, 10:00–24:00", "Sat–Sun: All day");
            Lines(Offset(60), "Mon–Fri: 00:00–02:00, 05:00–07:00, 11:00–24:00", "Sat–Sun: All day");
            Lines(Offset(-480), "Mon–Thu: 02:00–17:00, 20:00–22:00", "Fri: 02:00–24:00", "Sat: All day", "Sun: 00:00–17:00, 20:00–22:00");
            Lines(Offset(330), "Mon–Fri: 00:00–06:30, 09:30–11:30, 15:30–24:00", "Sat–Sun: All day");
        }

        private static void NextChange()
        {
            var s = DeepSeek();
            var peak = s.Evaluate(At(7, 2), TimeZoneInfo.Utc);
            Assert(peak.NextChangeLocal == At(7, 4) && peak.SummaryLine() == "Off-peak (50% off) · starts 04:00", "Wrong next start: " + peak.SummaryLine());

            var evening = s.Evaluate(At(7, 20, 15, 30), Offset(60));
            Assert(evening.NextChangeLocal == new DateTime(2026, 12, 8, 2, 0, 0), "Wrong end across midnight: " + evening.NextChangeLocal);
            Assert(evening.SummaryLine() == "Off-peak now (50% off) · ends Tue 02:00", "The end on another day is worded wrongly: " + evening.SummaryLine());

            // Friday evening through the weekend into Monday: it ends at Monday's first peak, not at Sunday 24:00.
            Assert(s.Evaluate(At(12, 12), TimeZoneInfo.Utc).NextChangeLocal == At(14, 1), "The weekend does not run into Monday.");
            Assert(s.Evaluate(At(13, 23, 59), TimeZoneInfo.Utc).NextChangeLocal == At(14, 1), "Sunday night ends at midnight.");
            Assert(s.Evaluate(At(14, 0, 30), TimeZoneInfo.Utc).NextChangeLocal == At(14, 1), "Early Monday ends at the wrong time.");
            Assert(Zai().Evaluate(At(11, 20), TimeZoneInfo.Utc).NextChangeLocal == At(14, 6), "Z.ai's weekend does not run into Monday.");

            // The next start lies in the following week.
            var monday = Parse("{\"windows\":[{\"days\":[\"mon\"],\"start\":\"01:00\",\"end\":\"02:00\"}]}");
            var later = monday.Evaluate(At(8, 12), TimeZoneInfo.Utc);
            Assert(!later.Active && later.NextChangeLocal == At(14, 1), "The next week's start was not found.");
        }

        private static void SourceDst()
        {
            // US Eastern spring-forward on 2026-03-08: 01:59 EST (06:59 UTC) jumps to 03:00 EDT (07:00 UTC).
            var spring = Parse("{\"timezone\":\"Eastern Standard Time\",\"windows\":[{\"days\":[\"sun\"],\"start\":\"02:30\",\"end\":\"04:00\"}]}");
            var beforeJump = spring.Evaluate(new DateTime(2026, 3, 8, 6, 45, 0, DateTimeKind.Utc), TimeZoneInfo.Utc);
            Assert(!beforeJump.Active && beforeJump.NextChangeLocal == new DateTime(2026, 3, 8, 7, 0, 0, DateTimeKind.Utc),
                "Spring-forward next start was wrong: " + beforeJump.NextChangeLocal);

            // US Eastern fall-back on 2026-11-01: 01:59 EDT (05:59 UTC) rolls back to 01:00 EST (06:00 UTC).
            var fall = Parse("{\"timezone\":\"Eastern Standard Time\",\"windows\":[{\"days\":[\"sun\"],\"start\":\"01:15\",\"end\":\"02:15\"}]}");
            var beforeRoll = fall.Evaluate(new DateTime(2026, 11, 1, 5, 45, 0, DateTimeKind.Utc), TimeZoneInfo.Utc);
            Assert(beforeRoll.Active && beforeRoll.NextChangeLocal == new DateTime(2026, 11, 1, 6, 0, 0, DateTimeKind.Utc),
                "Fall-back rollback end was wrong: " + beforeRoll.NextChangeLocal);

            // Active across the rollback: stays active at 01:00 EST and ends at 02:15 EST (07:15 UTC).
            var span = Parse("{\"timezone\":\"Eastern Standard Time\",\"windows\":[{\"days\":[\"sun\"],\"start\":\"00:30\",\"end\":\"02:15\"}]}");
            var acrossRoll = span.Evaluate(new DateTime(2026, 11, 1, 5, 45, 0, DateTimeKind.Utc), TimeZoneInfo.Utc);
            Assert(acrossRoll.Active && acrossRoll.NextChangeLocal == new DateTime(2026, 11, 1, 7, 15, 0, DateTimeKind.Utc),
                "Active across fall-back ended at wrong time: " + acrossRoll.NextChangeLocal);
        }

        private static ProviderState Service(OffPeakStatus offPeak)
        {
            var p = new ProviderState { Id = "deepseek", Name = "DeepSeek", OffPeak = offPeak, Usage = new Usage { Source = "live", At = DateTime.Now } };
            p.Usage.Windows.Add(new UsageWindow { Label = "Session 5 h", Short = UsageWindow.ShortFiveHours, Used = 40 });
            return p;
        }

        private static void Signature()
        {
            var status = DeepSeek().Evaluate(At(7, 2), TimeZoneInfo.Utc);
            var snapshot = new Snapshot { Taken = DateTime.Now };
            snapshot.Providers.Add(Service(status));
            string peak = snapshot.Signature();
            status.NextChangeLocal = status.NextChangeLocal.Value.AddHours(1);
            string shifted = snapshot.Signature();
            Assert(shifted != peak, "The signature ignores off-peak next-change updates.");
            status.Active = true;
            Assert(snapshot.Signature() != shifted, "The signature ignores off-peak active transitions.");
        }

        private static void Surfaces()
        {
            var schedule = DeepSeek();
            foreach (bool active in new[] { true, false })
            {
                var status = schedule.Evaluate(active ? At(7, 5) : At(7, 2), TimeZoneInfo.Utc);
                var p = Service(status);
                var hidden = Texts(Ui.ProviderCard(p, false, () => { }, s => { }));
                Assert(!hidden.Any(t => t.StartsWith("Off-peak", StringComparison.Ordinal)), "Off-peak hours show on the card before they are turned on.");

                ShowOffPeak(p.Id, () =>
                {
                    var card = Texts(Ui.ProviderCard(p, false, () => { }, s => { }));
                    Assert(card.Contains("Off-peak") == active, "The header badge does not follow off-peak pricing.");
                    Assert(card.Contains(status.SummaryLine()) && status.LocalLines.All(card.Contains), "The card lacks the off-peak hours.");
                    Assert(card.Contains(schedule.Note), "The card hides the off-peak note.");

                    // The pill stays as it is: no dot, no word in its tooltip.
                    var snapshot = new Snapshot { Taken = DateTime.Now };
                    snapshot.Providers.Add(p);
                    var item = (StackPanel)Ui.PillRow(snapshot, "5h", true).Children[0];
                    var logo = (Grid)item.Children[0];
                    Assert(!logo.Children.OfType<Border>().Any(b => b.VerticalAlignment == VerticalAlignment.Bottom), "The pill marks off-peak pricing.");
                    Assert(!Ui.Summary(snapshot).Contains("Off-peak"), "The tooltip marks off-peak pricing: " + Ui.Summary(snapshot));
                });
            }
            var plain = Texts(Ui.ProviderCard(Service(null), false, () => { }, s => { }));
            Assert(!plain.Any(t => t.StartsWith("Off-peak", StringComparison.Ordinal)), "A service without off-peak hours mentions them.");
        }

        /// <summary>Run with a service's off-peak hours turned on in Settings, as the user would.</summary>
        private static void ShowOffPeak(string id, Action run)
        {
            Settings.Current.HiddenRows[id + "|*offpeak"] = false;
            try { run(); }
            finally { Settings.Current.HiddenRows.Remove(id + "|*offpeak"); }
        }

        private static void HeaderLayout()
        {
            try
            {
                L.Init("fr");
                var status = Zai().Evaluate(At(7, 20), TimeZoneInfo.Utc);
                var p = new ProviderState
                {
                    Id = "zai", Name = "Z.ai", Plan = "GLM Coding Plan Max", Running = true, OffPeak = status,
                    Usage = new Usage { Source = "live", At = DateTime.Now },
                };
                p.Usage.Windows.Add(new UsageWindow { Label = "5-hour quota", Short = UsageWindow.ShortFiveHours, Used = 20 });
                p.Sessions.Add(new Session { Kind = "CLI", Title = "Work", Status = "busy", Updated = DateTime.Now });
                foreach (double width in new[] { 280.0, 304.0 })
                    ShowOffPeak(p.Id, () =>
                {
                    var card = Ui.ProviderCard(p, false, () => { }, s => { });
                    card.Measure(new Size(width, 400));
                    card.Arrange(new Rect(0, 0, width, card.DesiredSize.Height));
                    var badge = FindOffPeakBadge(card, L.T("Off-peak"));
                    Assert(badge != null && badge.ActualWidth > 0, "Off-peak badge missing at width " + width);
                    Point pos = badge.TranslatePoint(new Point(0, 0), card);
                    Assert(pos.X >= 0 && pos.X + badge.ActualWidth <= width + 0.5,
                        "Off-peak badge clipped at width " + width + ": x=" + pos.X + ", w=" + badge.ActualWidth);
                });
            }
            finally { L.Init("en"); }
        }

        private static Border FindOffPeakBadge(DependencyObject root, string label)
        {
            var b = root as Border;
            if (b != null && b.ToolTip is string && Texts(b).Contains(label)) return b;
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            {
                var found = FindOffPeakBadge(child, label);
                if (found != null) return found;
            }
            return null;
        }

        private static void Translations()
        {
            var keys = new[]
            {
                "Off-peak", "All day", "Off-peak now", "Off-peak now ({0})", "Off-peak now ({0}) · ends {1}", "Off-peak now · ends {0}",
                "Off-peak ({0}) · starts {1}", "Off-peak · starts {0}", "Off-peak hours (local time):",
                "Off-peak hours", "Weekly off-peak schedule in local time",
            };
            var deepSeek = DeepSeek();
            var zai = Zai();
            try
            {
                foreach (var lang in new[] { "it", "es", "fr", "de", "pt" })
                {
                    L.Init(lang);
                    foreach (var key in keys.Concat(new[] { deepSeek.Discount, deepSeek.Note, zai.Discount }))
                    {
                        Assert(L.T(key) != key, "Missing translation for " + lang + ": " + key);
                        foreach (var mark in new[] { "{0}", "{1}" })
                            Assert(L.T(key).Contains(mark) == key.Contains(mark), "A placeholder differs in " + lang + ": " + key);
                    }
                    Assert(Json.Obj(Json.Obj(Definition("deepseek.json").Raw, "i18n"), lang).ContainsKey("50% off"), "deepseek.json does not translate its discount in " + lang);
                    Assert(Json.Obj(Json.Obj(Definition("zai.json").Raw, "i18n"), lang).ContainsKey("50% fewer model credits"), "zai.json does not translate its discount in " + lang);
                }
            }
            finally { L.Init("en"); }
        }

        /// <summary>The text of every TextBlock in a control tree.</summary>
        private static List<string> Texts(DependencyObject root)
        {
            var list = new List<string>();
            var text = root as TextBlock;
            if (text != null) list.Add(text.Text);
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) list.AddRange(Texts(child));
            return list;
        }
    }
}
