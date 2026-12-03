using System;

namespace AIMeter
{
    /// <summary>
    /// ChatGPT's limits read from Codex's session logs. A logged snapshot counts only when it holds the plan's own
    /// windows: an empty one, as Codex writes through a provider that sends no limit headers, must not replace a
    /// reading, or the taskbar pill shows a dash while a chat runs (issue #136).
    /// </summary>
    internal static class CodexTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("A logged Codex snapshot with the plan's windows gives its limits, reset and plan", PlanWindows);
            test("A logged Codex snapshot without windows is no reading of the plan", EmptyWindows);
            test("A logged Codex snapshot for another limit is no reading of the plan", OtherLimit);
            test("A logged line without rate limits, or not JSON, gives no reading and never throws", NoLimits);
            test("A log's tail gives its last snapshot of the plan, past empty and other-limit ones after it", TailSearch);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static string Line(string rateLimits)
        {
            return "{\"timestamp\":\"2026-12-02T08:41:34.000Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":null,\"rate_limits\":"
                   + rateLimits + "}}";
        }

        private static readonly DateTime FileTime = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Local);

        private static void PlanWindows()
        {
            var read = CodexProvider.LoggedLimits(Line("{\"limit_id\":\"codex\",\"limit_name\":null,"
                + "\"primary\":{\"used_percent\":51.0,\"window_minutes\":300,\"resets_at\":1795978942},"
                + "\"secondary\":{\"used_percent\":22.0,\"window_minutes\":10080,\"resets_at\":1796425363},"
                + "\"credits\":{\"has_credits\":false,\"unlimited\":false,\"balance\":\"0\"},\"plan_type\":\"plus\"}"), FileTime);
            Assert(read != null && read.Item1.Windows.Count == 2, "The plan's two logged windows were not read.");
            var five = read.Item1.Windows[0];
            var week = read.Item1.Windows[1];
            Assert(five.Short == UsageWindow.ShortFiveHours && five.Used == 51 && five.ResetsAt == Json.FromUnix(1795978942),
                "The five-hour window was read wrongly.");
            Assert(week.Short == UsageWindow.ShortWeek && week.Used == 22, "The weekly window was read wrongly.");
            Assert(read.Item2 == "plus", "The plan type was not read.");
            Assert(read.Item1.At == Json.FromIso("2026-12-02T08:41:34.000Z") && read.Item1.Source == "cache",
                "A logged reading must carry the event's time and count as cached.");

            // Older Codex versions logged no limit_id: the snapshot is the plan's.
            var legacy = CodexProvider.LoggedLimits(Line("{\"primary\":{\"used_percent\":10.0,\"window_minutes\":300,\"resets_at\":1795978942},\"secondary\":null}"), FileTime);
            Assert(legacy != null && legacy.Item1.Windows.Count == 1, "A snapshot without limit_id was not read as the plan's.");
        }

        private static void EmptyWindows()
        {
            // As Codex logs it through T3 Code's managed sign-in, whose provider returns no x-codex-* headers.
            var empty = CodexProvider.LoggedLimits(Line("{\"limit_id\":\"codex\",\"limit_name\":null,\"primary\":null,\"secondary\":null,"
                + "\"credits\":null,\"plan_type\":null}"), FileTime);
            Assert(empty == null, "A snapshot without windows was taken as a reading and would hide the live limits.");
            Assert(CodexProvider.LoggedLimits(Line("{\"limit_id\":\"codex\"}"), FileTime) == null, "A snapshot with no window fields was taken as a reading.");
        }

        private static void OtherLimit()
        {
            var model = CodexProvider.LoggedLimits(Line("{\"limit_id\":\"codex_bengalfox\",\"limit_name\":\"GPT-5.3-Codex-Spark\","
                + "\"primary\":{\"used_percent\":90.0,\"window_minutes\":300,\"resets_at\":1795978942},\"secondary\":null}"), FileTime);
            Assert(model == null, "A model's own limit was shown as the plan's.");
        }

        private static void NoLimits()
        {
            Assert(CodexProvider.LoggedLimits(Line("null"), FileTime) == null, "A null rate_limits gave a reading.");
            Assert(CodexProvider.LoggedLimits("{\"payload\":{\"type\":\"message\",\"text\":\"\\\"rate_limits\\\"\"}}", FileTime) == null,
                "A line that only mentions rate_limits gave a reading.");
            Assert(CodexProvider.LoggedLimits("not json", FileTime) == null, "A line that is not JSON gave a reading.");
            Assert(CodexProvider.LoggedLimits(null, FileTime) == null, "No line gave a reading.");
        }

        private static string Plan(double used)
        {
            return Line("{\"limit_id\":\"codex\",\"primary\":{\"used_percent\":" + used.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + ",\"window_minutes\":300,\"resets_at\":1795978942},\"secondary\":null}");
        }

        private const string Empty = "{\"limit_id\":\"codex\",\"primary\":null,\"secondary\":null}";
        private const string Spark = "{\"limit_id\":\"codex_bengalfox\",\"primary\":{\"used_percent\":90.0,\"window_minutes\":300,\"resets_at\":1795978942},\"secondary\":null}";
        private const string Message = "{\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"content\":[]}}";

        private static double? FirstUsed(string tail)
        {
            var read = CodexProvider.LatestLoggedLimits(tail, FileTime);
            return read == null ? (double?)null : read.Item1.Windows[0].Used;
        }

        private static void TailSearch()
        {
            // The plan's snapshot, then a model's own and empty ones, as when a Codex thread moves to T3 Code's sign-in.
            string tail = string.Join("\n", Plan(30), Message, Plan(40), Line(Spark), Message, Line(Empty), Line(Empty)) + "\n";
            Assert(FirstUsed(tail) == 40, "The last snapshot of the plan was not found behind empty and other-limit ones: " + FirstUsed(tail));
            Assert(FirstUsed(string.Join("\n", Plan(30), Plan(45))) == 45, "The last snapshot was not preferred, or a last line without a newline was missed.");
            Assert(FirstUsed(Plan(12)) == 12, "A tail of one line was not read.");
            Assert(FirstUsed("\n" + Plan(12) + "\n\n") == 12, "Blank lines around the snapshot hid it.");
            Assert(FirstUsed(string.Join("\n", Line(Empty), Message, Line(Spark), Line(Empty))) == null, "A tail without the plan's limits gave a reading.");
            Assert(FirstUsed("") == null && FirstUsed(null) == null && FirstUsed(Message) == null, "An empty tail, or one without snapshots, gave a reading.");
        }
    }
}
