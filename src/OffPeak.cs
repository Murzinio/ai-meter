using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security;
using System.Text.RegularExpressions;

namespace AIMeter
{
    /// <summary>
    /// A service's weekly off-peak pricing hours, from the "offPeak" object of its definition (docs/PROVIDERS.md).
    /// The week is kept as sorted, merged half-open intervals of minutes in the schedule's own time zone:
    /// Monday 00:00 is 0 and Sunday 24:00 is 10080.
    /// </summary>
    internal sealed class OffPeakSchedule
    {
        internal const int DayMinutes = 24 * 60;
        internal const int WeekMinutes = 7 * DayMinutes;
        private static readonly string[] DayNames = { "mon", "tue", "wed", "thu", "fri", "sat", "sun" };
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        /// <summary>A half-open interval [Start, End) in minutes.</summary>
        internal struct Interval : IEquatable<Interval>
        {
            public readonly int Start, End;
            public Interval(int start, int end) { Start = start; End = end; }
            public bool Equals(Interval other) { return Start == other.Start && End == other.End; }
            public override bool Equals(object obj) { return obj is Interval && Equals((Interval)obj); }
            public override int GetHashCode() { unchecked { return (Start * 397) ^ End; } }
        }

        public string Discount { get; private set; }   // English text, translated when shown.
        public string Note { get; private set; }       // Optional English text, translated when shown.
        public TimeZoneInfo Zone { get; private set; }
        private List<Interval> week;

        internal IList<Interval> Week { get { return week.AsReadOnly(); } }

        /// <summary>
        /// Read the "offPeak" object. Null when it is missing, has no windows, or states a time zone, day or time that
        /// cannot be read: a partly understood schedule would announce the wrong hours.
        /// </summary>
        public static OffPeakSchedule Parse(Dictionary<string, object> raw)
        {
            if (raw == null) return null;
            object tz;
            if (raw.TryGetValue("timezone", out tz) && tz != null && !(tz is string)) return null;
            var zone = ParseZone(tz as string);
            object value;
            if (zone == null || !raw.TryGetValue("windows", out value)) return null;
            var windows = value as IList;
            if (windows == null || windows.Count == 0) return null;
            var intervals = new List<Interval>();
            foreach (var item in windows)
            {
                var w = item as Dictionary<string, object>;
                if (w == null) return null;
                var days = ParseDays(w);
                int start = ParseTime(Json.Str(w, "start")), end = ParseTime(Json.Str(w, "end"));
                if (days == null || start < 0 || start >= DayMinutes || end < 0) return null;
                if (end <= start) end += DayMinutes;   // Past midnight, onto the next day.
                foreach (int d in days) AddWrapped(intervals, d * DayMinutes + start, d * DayMinutes + end);
            }
            return new OffPeakSchedule { Discount = Json.Str(raw, "discount"), Note = Json.Str(raw, "note"), Zone = zone, week = Merge(intervals) };
        }

        /// <summary>The days of a window, Monday being 0; all seven when none are named. Null for an unknown day.</summary>
        private static List<int> ParseDays(Dictionary<string, object> window)
        {
            var all = Enumerable.Range(0, 7).ToList();
            object value;
            if (!window.TryGetValue("days", out value) || value == null) return all;
            var names = ServiceDefinition.Strings(window, "days").ToList();
            var list = value as IList;
            if (names.Count == 0 || (list != null && list.Count != names.Count)) return null;
            if (names.Count == 1 && names[0] == "all") return all;
            var days = names.Select(n => Array.IndexOf(DayNames, n)).ToList();
            return days.Contains(-1) ? null : days.Distinct().ToList();
        }

        /// <summary>Minutes of "HH:mm", from 00:00 to 24:00; -1 for anything else.</summary>
        private static int ParseTime(string text)
        {
            var m = Regex.Match(text ?? "", @"^([0-9]{2}):([0-9]{2})\z", RegexOptions.None, RegexTimeout);
            if (!m.Success) return -1;
            int hours = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            int minutes = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            if (minutes > 59 || hours > 24 || (hours == 24 && minutes > 0)) return -1;
            return hours * 60 + minutes;
        }

        /// <summary>"UTC" (the default), an offset such as "+08:00" or "UTC-5", or a Windows time zone ID; null otherwise.</summary>
        internal static TimeZoneInfo ParseZone(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return TimeZoneInfo.Utc;
            text = text.Trim();
            if (text.Equals("UTC", StringComparison.OrdinalIgnoreCase)) return TimeZoneInfo.Utc;
            var m = Regex.Match(text, @"^(?:UTC)?([+-])([0-9]{1,2})(?::([0-9]{2}))?\z", RegexOptions.IgnoreCase, RegexTimeout);
            if (m.Success)
            {
                int hours = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                int minutes = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
                if (minutes > 59 || hours * 60 + minutes > 14 * 60) return null;
                var offset = TimeSpan.FromMinutes((m.Groups[1].Value == "-" ? -1 : 1) * (hours * 60 + minutes));
                return TimeZoneInfo.CreateCustomTimeZone(text, offset, text, text);
            }
            try { return TimeZoneInfo.FindSystemTimeZoneById(text); }
            catch (TimeZoneNotFoundException) { return null; }   // Not a zone Windows knows.
            catch (InvalidTimeZoneException) { return null; }    // Its registry data is damaged.
            catch (SecurityException) { return null; }           // Its registry data cannot be read.
        }

        /// <summary>Add an interval that may start before the week or end after it, split at the week's ends.</summary>
        private static void AddWrapped(List<Interval> list, int start, int end)
        {
            int length = end - start;
            start = ((start % WeekMinutes) + WeekMinutes) % WeekMinutes;
            end = start + length;
            if (end <= WeekMinutes) list.Add(new Interval(start, end));
            else
            {
                list.Add(new Interval(start, WeekMinutes));
                list.Add(new Interval(0, end - WeekMinutes));
            }
        }

        /// <summary>Sort intervals and join those that overlap or touch.</summary>
        private static List<Interval> Merge(List<Interval> intervals)
        {
            var merged = new List<Interval>();
            foreach (var i in intervals.OrderBy(i => i.Start))
            {
                if (merged.Count > 0 && i.Start <= merged[merged.Count - 1].End)
                {
                    var last = merged[merged.Count - 1];
                    merged[merged.Count - 1] = new Interval(last.Start, Math.Max(last.End, i.End));
                }
                else merged.Add(i);
            }
            return merged;
        }

        /// <summary>Whether it is off-peak at <paramref name="utcNow"/>, when that next changes, and the week in local time.</summary>
        public OffPeakStatus Evaluate(DateTime utcNow, TimeZoneInfo localTz)
        {
            utcNow = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
            TimeSpan sourceOffset = Zone.GetUtcOffset(utcNow), localOffset = localTz.GetUtcOffset(utcNow);
            DateTime source = utcNow + sourceOffset;
            int day = ((int)source.DayOfWeek + 6) % 7;
            int now = day * DayMinutes + source.Hour * 60 + source.Minute;
            bool active = week.Any(i => now >= i.Start && now < i.End);

            var status = new OffPeakStatus
            {
                Active = active, Discount = Discount, Note = Note,
                NowLocal = TimeZoneInfo.ConvertTimeFromUtc(utcNow, localTz),
                LocalLines = Lines((int)Math.Round((localOffset - sourceOffset).TotalMinutes)),
            };
            int? next = NextChange(now, active);
            if (next.HasValue)
            {
                DateTime utc = NextChangeUtc(utcNow, active);
                status.NextChangeLocal = TimeZoneInfo.ConvertTimeFromUtc(utc, localTz);
            }
            return status;
        }

        private bool IsActiveUtc(DateTime utc)
        {
            DateTime source = utc + Zone.GetUtcOffset(utc);
            int day = ((int)source.DayOfWeek + 6) % 7;
            int min = day * DayMinutes + source.Hour * 60 + source.Minute;
            return week.Any(i => min >= i.Start && min < i.End);
        }

        /// <summary>
        /// The first UTC minute after <paramref name="utcNow"/> at which active status flips.
        /// For fixed-offset zones this is one step; for DST-observing source zones, any offset jump inside the
        /// interval is located by binary search so spring-forward gaps and fall-back rollbacks are exact.
        /// </summary>
        private DateTime NextChangeUtc(DateTime utcNow, bool active)
        {
            DateTime t = utcNow.AddTicks(-(utcNow.Ticks % TimeSpan.TicksPerMinute));
            for (int step = 0; step < 3; step++)
            {
                TimeSpan offset = Zone.GetUtcOffset(t);
                DateTime source = t + offset;
                int day = ((int)source.DayOfWeek + 6) % 7;
                int now = day * DayMinutes + source.Hour * 60 + source.Minute;
                int delta = NextChange(now, active).Value - now;
                DateTime cand = t.AddMinutes(delta);
                if (!Zone.SupportsDaylightSavingTime || Zone.GetUtcOffset(cand) == offset) return cand;

                // A DST transition occurs in (t, cand]; find the exact first UTC minute with the new offset.
                int lo = 1, hi = delta;
                while (lo < hi)
                {
                    int mid = lo + (hi - lo) / 2;
                    if (Zone.GetUtcOffset(t.AddMinutes(mid)) != offset) hi = mid;
                    else lo = mid + 1;
                }
                DateTime dstUtc = t.AddMinutes(lo);
                if (IsActiveUtc(dstUtc) != active) return dstUtc;
                t = dstUtc;
            }
            return t;
        }

        /// <summary>
        /// The week minute (possibly beyond this week) at which the current off-peak block ends, or the next one starts.
        /// A block running over Sunday midnight continues into Monday's. Null when every minute is off-peak.
        /// </summary>
        private int? NextChange(int now, bool active)
        {
            if (week.Count == 1 && week[0].Start == 0 && week[0].End == WeekMinutes) return null;
            if (active)
            {
                int end = week.First(i => now >= i.Start && now < i.End).End;
                return end == WeekMinutes && week[0].Start == 0 ? WeekMinutes + week[0].End : end;
            }
            foreach (var i in week) if (i.Start > now) return i.Start;
            return WeekMinutes + week[0].Start;
        }

        /// <summary>The week shifted to local time, one line for each run of days with the same hours.</summary>
        private List<string> Lines(int deltaMinutes)
        {
            var shifted = new List<Interval>();
            foreach (var i in week) AddWrapped(shifted, i.Start + deltaMinutes, i.End + deltaMinutes);
            var local = Merge(shifted);

            var days = new string[7];
            for (int d = 0; d < 7; d++)
            {
                int from = d * DayMinutes, to = from + DayMinutes;
                var parts = local.Where(i => i.Start < to && i.End > from)
                                 .Select(i => new Interval(Math.Max(i.Start, from) - from, Math.Min(i.End, to) - from)).ToList();
                if (parts.Count == 0) continue;
                days[d] = parts.Count == 1 && parts[0].Start == 0 && parts[0].End == DayMinutes
                    ? L.T("All day")
                    : string.Join(", ", parts.Select(i => Clock(i.Start) + "–" + Clock(i.End)));
            }

            var lines = new List<string>();
            int first = 0;
            while (first < 7)
            {
                int last = first;
                while (last < 6 && days[last + 1] == days[first]) last++;
                if (days[first] != null)
                    lines.Add((first == last ? DayName(first) : DayName(first) + "–" + DayName(last)) + ": " + days[first]);
                first = last + 1;
            }
            return lines;
        }

        private static string Clock(int minutes)
        {
            return (minutes / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (minutes % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        /// <summary>The short name of a day in the interface language, Monday being 0.</summary>
        internal static string DayName(int day) { return L.Culture.DateTimeFormat.AbbreviatedDayNames[(day + 1) % 7]; }
    }

    /// <summary>A service's off-peak pricing at one moment, with its week in local time.</summary>
    internal sealed class OffPeakStatus
    {
        public bool Active;
        public string Discount;                           // English text; translate with L.T when shown.
        public string Note;                               // Optional English text; translate with L.T when shown.
        public DateTime NowLocal;                         // The moment evaluated, in local time.
        public DateTime? NextChangeLocal;                 // Null when it never changes.
        public List<string> LocalLines = new List<string>();

        /// <summary>One line saying whether it is off-peak, the discount, and when that changes.</summary>
        public string SummaryLine()
        {
            bool discounted = !string.IsNullOrEmpty(Discount);
            string discount = discounted ? L.T(Discount) : null;
            if (!NextChangeLocal.HasValue)
            {
                if (!Active) return L.T("Off-peak");
                return discounted ? L.F("Off-peak now ({0})", discount) : L.T("Off-peak now");
            }
            string when = When(NextChangeLocal.Value);
            if (Active) return discounted ? L.F("Off-peak now ({0}) · ends {1}", discount, when) : L.F("Off-peak now · ends {0}", when);
            return discounted ? L.F("Off-peak ({0}) · starts {1}", discount, when) : L.F("Off-peak · starts {0}", when);
        }

        /// <summary>The summary, the weekly hours in local time and the definition's note.</summary>
        public string Details()
        {
            var lines = new List<string> { SummaryLine(), L.T("Off-peak hours (local time):") };
            lines.AddRange(LocalLines);
            if (!string.IsNullOrEmpty(Note)) lines.Add(L.T(Note));
            return string.Join("\n", lines);
        }

        /// <summary>A time of day, with the day's short name when it is not today.</summary>
        private string When(DateTime local)
        {
            string time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
            return local.Date == NowLocal.Date ? time : OffPeakSchedule.DayName(((int)local.DayOfWeek + 6) % 7) + " " + time;
        }
    }
}
