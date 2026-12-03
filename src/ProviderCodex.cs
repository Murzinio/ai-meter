using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AIMeter
{
    /// <summary>
    /// ChatGPT / Codex: active threads from local logs, ChatGPT app presence and live limits obtained
    /// through the installed codex app-server. Codex handles its own authentication;
    /// this provider never reads or renews tokens. Fall back to the latest logged limits when unavailable.
    /// </summary>
    internal sealed class CodexProvider : Provider
    {
        private readonly Settings S;
        private Usage live;
        private string livePlan;
        private DateTime fetchedAt = DateTime.MinValue;
        private bool programFound = true;   // False once a live read found no codex program; the card says so.

        public CodexProvider(Settings s) { S = s; }

        public override string Id { get { return "openai"; } }

        /// <summary>Whether Codex (app or CLI) is installed on this PC.</summary>
        public static bool Detected()
        {
            return Directory.Exists(Path.Combine(Probe.Home, ".codex")) || CodexPath() != null;
        }
        public override bool Enabled(Settings s) { return s.OpenAIEnabled; }
        public override void InvalidateNetwork() { fetchedAt = DateTime.MinValue; }

        private static readonly Dictionary<string, string> OriginLabels = new Dictionary<string, string>
        {
            { "Codex Desktop", "Codex · App" }, { "codex-tui", "Codex · CLI" }, { "codex_exec", "Codex · exec" }, { "codex_vscode", "Codex · VS Code" },
        };

        public override ProviderState Collect(Probe p)
        {
            var st = new ProviderState { Id = "openai", Name = "ChatGPT" };
            bool app = p.IsRunning("chatgpt.exe");
            if (app && S.OpenAIShowChat)
                st.Sessions.Add(new Session { Kind = "Chat", Title = "ChatGPT app open", Status = "app" });

            var rollouts = Rollouts(p, 14);
            var names = ThreadNames(p);
            DateTime cutoff = DateTime.Now.AddMinutes(-30);
            foreach (var file in rollouts.Where(f => f.LastWriteTime >= cutoff))
            {
                var head = Head(p, file);
                string kind;
                if (!OriginLabels.TryGetValue(Json.Str(head, "originator") ?? "", out kind)) kind = "Codex";
                string title;
                if (!names.TryGetValue(Json.Str(head, "id") ?? "", out title) || string.IsNullOrEmpty(title))
                    title = Probe.LastSegment(Json.Str(head, "cwd")) ?? "Thread";
                st.Sessions.Add(new Session
                {
                    Kind = kind, Title = title,
                    Status = (DateTime.Now - file.LastWriteTime).TotalSeconds < 90 ? "busy" : "idle",
                    Model = Model(p, file), Updated = file.LastWriteTime,
                });
            }
            st.Running = app || p.IsRunning("codex.exe") || st.Sessions.Count > 0;

            // Prefer live Codex limits, otherwise use the latest logged event.
            double interval = p.SavingPower ? 15 : 5;
            if (p.AllowNetwork && (DateTime.Now - fetchedAt).TotalMinutes >= interval)
            {
                fetchedAt = DateTime.Now;
                string exe = CodexPath(), plan = null;
                programFound = exe != null;
                var fresh = exe == null ? null : FetchLive(exe, out plan);
                if (fresh != null) { live = fresh; livePlan = plan; }
            }
            Tuple<Usage, string> logged = null;
            foreach (var file in rollouts.Take(LogLookback)) { logged = RateLimitsFromLog(p, file); if (logged != null) break; }

            if (live != null && (logged == null || live.At >= logged.Item1.At))
            {
                st.Usage = (DateTime.Now - live.At).TotalMinutes > interval + 2 ? live.AsCache() : live;
                st.Plan = livePlan;
            }
            else if (logged != null) { st.Usage = logged.Item1; st.Plan = logged.Item2; }
            if (!programFound) st.Notice = L.T("Codex was not found on this PC: limits from local logs only");
            return st;
        }

        // Live limits through codex app-server.
        /// <summary>The Codex program on Windows, or null when it is not installed.</summary>
        public static string CodexPath() { return CodexPath(Probe.LocalAppData, Probe.AppData); }

        /// <summary>
        /// The ChatGPT/Codex app's bundled codex.exe, then the one npm unpacks under node_modules\@openai, then PATH and
        /// npm's codex.cmd shim. The real executable comes first: app-server talks over stdin and stdout, which a shim
        /// started through cmd.exe would sit in between.
        /// </summary>
        internal static string CodexPath(string localAppData, string appData)
        {
            var found = new[] { Path.Combine(localAppData, @"OpenAI\Codex\bin"), Path.Combine(appData, @"npm\node_modules\@openai") }
                .Select(root => Latest(root, "codex.exe")).FirstOrDefault(f => f != null);
            if (found != null) return found;
            string shim = Path.Combine(appData, @"npm\codex.cmd");
            return ServiceDefinition.OnPath("codex.exe") ?? (File.Exists(shim) ? shim : null) ?? ServiceDefinition.OnPath("codex.cmd");
        }

        /// <summary>The most recently written file of that name under root, or null.</summary>
        private static string Latest(string root, string name)
        {
            try
            {
                return Directory.Exists(root)
                    ? Directory.GetFiles(root, name, SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTime).FirstOrDefault()
                    : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private Usage FetchLive(string exe, out string plan)
        {
            plan = null;
            if (!File.Exists(Path.Combine(Probe.Home, @".codex\auth.json"))) return null;

            Process proc = null;
            try
            {
                var psi = new ProcessStartInfo(exe, "-s read-only -a never app-server")
                {
                    UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                };
                proc = Process.Start(psi);
                proc.StandardError.ReadToEndAsync();
                var input = new StreamWriter(proc.StandardInput.BaseStream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
                // Isolate the .NET Framework stdin UTF-8 BOM with a blank line before sending JSON.
                input.WriteLine();
                input.WriteLine("{\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"ai-meter\",\"version\":\"" + Controller.Version + "\"}}}");
                if (ReadResponse(proc, 1, 10000) == null) return null;
                input.WriteLine("{\"method\":\"initialized\",\"params\":{}}");
                input.WriteLine("{\"id\":3,\"method\":\"account/read\",\"params\":{\"refreshToken\":false}}");
                var account = Json.Obj(Json.Obj(ReadResponse(proc, 3, 5000), "result"), "account");
                input.WriteLine("{\"id\":2,\"method\":\"account/rateLimits/read\",\"params\":{}}");
                var result = Json.Obj(ReadResponse(proc, 2, 10000), "result");
                input.Close();
                var usage = Parse(result, out plan);
                string identity = Json.Str(account, "id") ?? Json.Str(account, "email");
                if (usage != null && identity != null) usage.Identity = HistoryStore.Hash(identity);
                // Only the sign-in method is kept: "chatgpt" for a plan, "apiKey" for billed API usage (plan delegation).
                string signIn = Json.Str(account, "type");
                if (usage != null && signIn != null) usage.SignIn = signIn.ToLowerInvariant();
                return usage;
            }
            catch (System.ComponentModel.Win32Exception) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (IOException) { return null; }
            finally
            {
                if (proc != null)
                {
                    try { if (!proc.WaitForExit(2000)) proc.Kill(); }
                    catch (InvalidOperationException) { }
                    proc.Dispose();
                }
            }
        }

        /// <summary>Read JSON lines until the matching response arrives, skipping notifications without an ID.</summary>
        private static Dictionary<string, object> ReadResponse(Process proc, int id, int timeoutMs)
        {
            var deadline = DateTime.Now.AddMilliseconds(timeoutMs);
            while (DateTime.Now < deadline)
            {
                Task<string> t = proc.StandardOutput.ReadLineAsync();
                int left = (int)Math.Max(1, (deadline - DateTime.Now).TotalMilliseconds);
                if (!t.Wait(left) || t.Result == null) return null;
                var j = Json.Parse(t.Result);
                if (Json.Num(j, "id") == id) return j;
            }
            return null;
        }

        private static Usage Parse(Dictionary<string, object> r, out string plan)
        {
            plan = null;
            var rl = Json.Obj(r, "rateLimits");
            if (rl == null) return null;
            plan = Json.Str(rl, "planType");
            var u = new Usage { Source = "live", At = DateTime.Now };
            AddWindows(u, rl, null);

            // Include additional model-specific limits beyond the primary codex limit.
            var byId = Json.Obj(r, "rateLimitsByLimitId");
            if (byId != null)
                foreach (var kv in byId)
                {
                    var other = kv.Value as Dictionary<string, object>;
                    if (other == null || kv.Key == (Json.Str(rl, "limitId") ?? "codex")) continue;
                    AddWindows(u, other, Json.Str(other, "limitName") ?? kv.Key);
                }

            var notes = new List<Func<string>>();
            var credits = Json.Obj(rl, "credits");
            if (credits != null && Json.Bool(credits, "unlimited")) { notes.Add(() => L.T("Codex credits: unlimited")); u.CreditsAvailable = true; }
            else if (credits != null && Json.Bool(credits, "hasCredits"))
            {
                string bal = Json.Str(credits, "balance") ?? "0";
                notes.Add(() => L.F("Codex credits: {0}", bal));
                // Past the plan's limits Codex draws on the balance: anything but a balance that reads as zero counts.
                double amount;
                u.CreditsAvailable = !double.TryParse(bal, NumberStyles.Float, CultureInfo.InvariantCulture, out amount) || amount > 0;
            }

            var resets = Json.Obj(r, "rateLimitResetCredits");
            var list = resets != null && resets.ContainsKey("credits") ? resets["credits"] as object[] : null;
            if (list != null)
            {
                var available = list.OfType<Dictionary<string, object>>().Where(c => Json.Str(c, "status") == "available").ToList();
                if (available.Count > 0)
                {
                    DateTime? exp = available.Select(c => Json.FromUnix(Json.Num(c, "expiresAt"))).Where(x => x.HasValue).OrderBy(x => x).FirstOrDefault();
                    int count = available.Count;
                    notes.Add(() => L.N(count, "{0} free limit reset available", "{0} free limit resets available")
                                    + (exp.HasValue ? L.F(", expires {0}", exp.Value.ToString("d MMM", L.Culture)) : ""));
                }
            }
            if (notes.Count > 0) u.CreditsNote = () => string.Join(" · ", notes.Select(n => n()));
            return u.Windows.Count > 0 ? u : null;
        }

        private static void AddWindows(Usage u, Dictionary<string, object> rl, string prefix)
        {
            foreach (var key in new[] { "primary", "secondary" })
            {
                var w = Json.Obj(rl, key);
                if (w == null) continue;
                int mins = (int)(Json.Num(w, "windowDurationMins") ?? Json.Num(w, "window_minutes") ?? 0);
                double used = Json.Num(w, "usedPercent") ?? Json.Num(w, "used_percent") ?? 0;
                DateTime? resets = Json.FromUnix(Json.Num(w, "resetsAt") ?? Json.Num(w, "resets_at"));
                u.Windows.Add(Window(prefix, mins, used, resets));
            }
        }

        private static UsageWindow Window(string prefix, int mins, double used, DateTime? resets)
        {
            string label = mins == 300 ? "Session 5 h" : mins == 10080 ? "Week" : mins >= 60 ? (mins / 60) + " h" : mins + " min";
            string sh = prefix != null ? "m" : mins == 300 ? UsageWindow.ShortFiveHours : mins == 10080 ? UsageWindow.ShortWeek : (mins / 60) + "h";
            return new UsageWindow
            {
                Label = label, Suffix = prefix, Short = sh, Used = used, ResetsAt = resets,
                StartedAt = resets.HasValue && mins > 0 ? resets.Value.AddMinutes(-mins) : (DateTime?)null,
            };
        }

        // Local logs.
        private static IEnumerable<string> Homes(Probe p)
        {
            yield return Path.Combine(Probe.Home, ".codex");
            if (p.WslUp && Directory.Exists(p.WslHome + @"\.codex")) yield return p.WslHome + @"\.codex";
        }

        /// <summary>Enumerate recent log files, newest first, without reading their contents.</summary>
        private static List<FileInfo> Rollouts(Probe p, int days)
        {
            var files = new List<FileInfo>();
            foreach (var home in Homes(p))
                for (int i = 0; i < days; i++)
                {
                    DateTime d = DateTime.Now.AddDays(-i);
                    files.AddRange(Probe.SafeFiles(Path.Combine(home, "sessions", d.ToString("yyyy"), d.ToString("MM"), d.ToString("dd")), "rollout-*.jsonl"));
                }
            files.Sort((a, b) => b.LastWriteTime.CompareTo(a.LastWriteTime));
            return files;
        }

        private static Dictionary<string, object> Head(Probe p, FileInfo file)
        {
            return p.Once("head:" + file.FullName, () =>
                Probe.Keep(Json.Obj(Json.Parse(Probe.ReadFirstLine(file.FullName, 2 << 20) ?? ""), "payload"), "id", "originator", "cwd", "timestamp"));
        }

        private static string Model(Probe p, FileInfo file)
        {
            return p.Cached("model:" + file.FullName, file, () =>
                Json.Str(Json.Obj(Json.Parse(Probe.LastLineContaining(file.FullName, "\"turn_context\"", 1 << 20) ?? ""), "payload"), "model")) as string;
        }

        /// <summary>
        /// How many of the newest logs to search for the plan's limits. Threads of a client whose Codex logs only empty
        /// snapshots (T3 Code's managed sign-in) can be the newest four; each log's answer stays cached until the file
        /// changes, so only logs being written are read again.
        /// </summary>
        private const int LogLookback = 20;

        private const string RateLimitsMarker = "\"rate_limits\"";

        private static Tuple<Usage, string> RateLimitsFromLog(Probe p, FileInfo file)
        {
            return p.Cached("rl:" + file.FullName, file, () =>
            {
                // The wider tail only when the recent one holds no snapshot at all, as before: a log full of empty
                // snapshots must not cost a 2 MB read every time it grows.
                string tail = Probe.TailText(file.FullName, 512 << 10);
                if (tail.IndexOf(RateLimitsMarker, StringComparison.Ordinal) < 0) tail = Probe.TailText(file.FullName, 2 << 20);
                return LatestLoggedLimits(tail, file.LastWriteTime);
            }) as Tuple<Usage, string>;
        }

        /// <summary>
        /// The plan's limits from the last line of a log's tail that holds them, searching back past snapshots that do
        /// not (see LoggedLimits), or null when none does.
        /// </summary>
        internal static Tuple<Usage, string> LatestLoggedLimits(string text, DateTime fallbackAt)
        {
            if (string.IsNullOrEmpty(text)) return null;
            int i = text.LastIndexOf(RateLimitsMarker, StringComparison.Ordinal);
            while (i >= 0)
            {
                int start = text.LastIndexOf('\n', i) + 1;
                int end = text.IndexOf('\n', i);
                var read = LoggedLimits(end < 0 ? text.Substring(start) : text.Substring(start, end - start), fallbackAt);
                if (read != null) return read;
                i = start > 0 ? text.LastIndexOf(RateLimitsMarker, start - 1, StringComparison.Ordinal) : -1;
            }
            return null;
        }

        /// <summary>
        /// The plan's limits and plan type from one logged rate_limits event, or null when it holds none.
        /// Codex logs a snapshot on every response even when the response carried no limit headers, for example
        /// through a model provider other than the ChatGPT backend (T3 Code's managed sign-in): primary and secondary
        /// are then null. Such a snapshot, or one for another limit (a model's own, by limit_id), is not a reading
        /// of the plan; taking it would hide the live limits behind an empty, newer one.
        /// </summary>
        internal static Tuple<Usage, string> LoggedLimits(string line, DateTime fallbackAt)
        {
            var d = Json.Parse(line ?? "");
            var rl = Json.Obj(Json.Obj(d, "payload"), "rate_limits");
            if (rl == null) return null;
            string limit = Json.Str(rl, "limit_id");
            if (limit != null && limit != "codex") return null;
            var u = new Usage { Source = "cache", At = Json.FromIso(Json.Str(d, "timestamp")) ?? fallbackAt };
            AddWindows(u, rl, null);
            return u.Windows.Count > 0 ? Tuple.Create(u, Json.Str(rl, "plan_type")) : null;
        }

        private static Dictionary<string, string> ThreadNames(Probe p)
        {
            var all = new Dictionary<string, string>();
            foreach (var home in Homes(p))
            {
                var fi = new FileInfo(Path.Combine(home, "session_index.jsonl"));
                if (!fi.Exists) continue;
                var names = p.Cached("idx:" + fi.FullName, fi, () =>
                {
                    var map = new Dictionary<string, string>();
                    foreach (var line in Probe.TailText(fi.FullName, 1 << 20).Split('\n'))
                    {
                        var j = Json.Parse(line);
                        string id = Json.Str(j, "id");
                        if (id != null) map[id] = Json.Str(j, "thread_name");
                    }
                    return map;
                }) as Dictionary<string, string>;
                if (names != null) foreach (var kv in names) all[kv.Key] = kv.Value;
            }
            return all;
        }
    }
}
