using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace AIMeter
{
    /// <summary>
    /// Grok (xAI): the weekly credits of the subscription, the same numbers grok.com's usage page and the Grok CLI
    /// show, from the billing endpoint the Grok CLI itself reads. The sign-in is that of the Grok CLI on this Windows PC
    /// (auth.json in GROK_HOME, else ~\.grok); when it expires the CLI itself renews it, never AI Meter.
    /// </summary>
    internal sealed class GrokProvider : Provider
    {
        private const string DefaultEndpoint = "https://cli-chat-proxy.grok.com/v1/billing?format=credits";
        private const string Issuer = "https://auth.x.ai";
        private const string LegacyIssuer = "https://accounts.x.ai/sign-in";
        private const string DefaultScope = Issuer + "::b1a00492-073a-47ea-816f-4c329264a828";   // The CLI's own client id (xai-grok-login config.rs).

        private readonly string endpoint;
        private Usage live;
        private bool needsLogin;
        private DateTime fetchedAt = DateTime.MinValue;
        private readonly SessionScan sessions = new SessionScan();

        public GrokProvider() : this(DefaultEndpoint) { }

        internal GrokProvider(string endpoint) { this.endpoint = endpoint; }

        /// <summary>The last answer, and whether the Grok CLI has to sign in again: what the card shows.</summary>
        internal Usage Live { get { return live; } }
        internal bool NeedsLogin { get { return needsLogin; } }

        public override string Id { get { return "grok"; } }

        public override bool Enabled(Settings s) { return s.GrokEnabled; }

        /// <summary>The Grok CLI's folder: GROK_HOME when it is set and not empty, as the CLI reads it, else ~\.grok.</summary>
        internal static string GrokHome()
        {
            string home = Environment.GetEnvironmentVariable("GROK_HOME");
            return string.IsNullOrEmpty(home) ? Path.Combine(Probe.Home, ".grok") : home;
        }

        /// <summary>Grok CLI installed or signed in on this PC, on Windows.</summary>
        public static bool Detected()
        {
            string home = GrokHome();
            return File.Exists(Path.Combine(home, "auth.json"))
                || File.Exists(Path.Combine(Probe.Home, @".grok\bin\grok.exe"))
                || File.Exists(Path.Combine(home, "bin", "grok.exe"));
        }

        public override void InvalidateNetwork() { fetchedAt = DateTime.MinValue; }

        public override ProviderState Collect(Probe p)
        {
            var st = new ProviderState { Id = "grok", Name = "Grok" };
            st.Sessions.AddRange(sessions.Read(p, GrokHome(), DateTime.Now));
            st.Running = p.IsRunning("grok.exe") || st.Sessions.Count > 0;
            double interval = p.SavingPower ? 15 : 5;
            if (p.AllowNetwork && (DateTime.Now - fetchedAt).TotalMinutes >= interval && NetworkBackoff.Ready("grok"))
            {
                fetchedAt = DateTime.Now;
                Refresh();
            }
            if (live != null) st.Usage = (DateTime.Now - live.At).TotalMinutes > interval + 2 ? live.AsCache() : live;
            if (needsLogin)
            {
                st.NeedsLogin = true;
                st.Notice = L.T("Sign in to the Grok CLI to see your weekly credits");
            }
            return st;
        }

        /// <summary>Reads the sign-in and asks for the credits. Without a usable sign-in no request is made and the card asks to sign in.</summary>
        internal void Refresh()
        {
            string token = Token();
            if (token == null)
            {
                needsLogin = true;
                return;
            }
            var fresh = Fetch(token);
            if (fresh != null)
            {
                live = fresh;
                needsLogin = false;
            }
        }

        // ================================================================ CLI sessions

        /// <summary>The turn events of events.jsonl that say where a turn is; the last one decides busy or idle.</summary>
        private static readonly HashSet<string> TurnEvents = new HashSet<string>
        {
            "turn_started", "loop_started", "phase_changed", "first_token", "tool_started",
            "permission_requested", "permission_resolved", "tool_completed", "turn_ended",
        };

        /// <summary>
        /// The Grok CLI's sessions written in the last 30 minutes, newest first, from a scan of every session folder:
        /// <sessions>/<url-encoded-cwd>/<session-uuid>/ each holding a summary.json and an events.jsonl.
        /// </summary>
        internal static List<Session> Sessions(Probe p, string grokHome, DateTime now)
        {
            return new SessionScan().Read(p, grokHome, now);
        }

        /// <summary>The same scan reading the files directly, without a probe: for tests.</summary>
        internal static List<Session> Sessions(string grokHome, DateTime now)
        {
            return Sessions(null, grokHome, now);
        }

        /// <summary>
        /// The session folders to look at, kept between collections. The CLI never deletes a session, so checking
        /// every folder on every collection grows with the whole history (about 60 ms for 500 sessions, measured,
        /// against some 28 ms for a whole collection). A collection looks only at the sessions found recent last
        /// time and at the project folders whose last write changed, which is what creating a session folder does.
        /// That time is asked of each project folder itself: the copy in the listing of sessions\ can lag a change
        /// by a read. There are far fewer projects than sessions, and nothing else is opened. Resuming an old session
        /// only appends to its events.jsonl and changes no folder, so a full scan every few minutes finds it.
        /// </summary>
        internal sealed class SessionScan
        {
            internal static readonly TimeSpan FullScanEvery = TimeSpan.FromMinutes(5);

            private string home;
            private DateTime fullScanAt = DateTime.MinValue;
            private readonly Dictionary<string, DateTime> projects = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> recent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            /// <summary>How many session folders the last read looked at: for tests.</summary>
            internal int FoldersRead { get; private set; }

            public List<Session> Read(Probe p, string grokHome, DateTime now)
            {
                if (grokHome != home || now - fullScanAt >= FullScanEvery || now < fullScanAt)
                {
                    home = grokHome;
                    fullScanAt = now;
                    projects.Clear();
                    recent.Clear();
                }
                var folders = new HashSet<string>(recent, StringComparer.OrdinalIgnoreCase);
                var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string project in Probe.SafeDirs(Path.Combine(grokHome, "sessions")))
                {
                    listed.Add(project);
                    DateTime written = LastWrite(project), seen;
                    if (projects.TryGetValue(project, out seen) && seen == written) continue;
                    projects[project] = written;
                    folders.UnionWith(Probe.SafeDirs(project));
                }
                foreach (var gone in projects.Keys.Where(k => !listed.Contains(k)).ToList()) projects.Remove(gone);

                FoldersRead = folders.Count;
                recent.Clear();
                var sessions = new List<Session>();
                DateTime cutoff = now.AddMinutes(-30);
                foreach (string dir in folders)
                {
                    Session s = ReadSession(p, Path.GetDirectoryName(dir), dir, now, cutoff);
                    if (s == null) continue;
                    recent.Add(dir);
                    sessions.Add(s);
                }
                sessions.Sort((a, b) => b.Updated.CompareTo(a.Updated));
                return sessions;
            }

            /// <summary>A folder's last write; DateTime.MinValue when it cannot be read, so that it is read again next time.</summary>
            private static DateTime LastWrite(string folder)
            {
                try { return Directory.GetLastWriteTimeUtc(folder); }
                catch (IOException) { return DateTime.MinValue; }
                catch (UnauthorizedAccessException) { return DateTime.MinValue; }
            }
        }

        /// <summary>Safely URL-decodes a string, falling back to the original if decoding fails.</summary>
        private static string SafeUnescape(string encoded)
        {
            try { return Uri.UnescapeDataString(encoded); }
            catch (UriFormatException) { return encoded; }
        }

        /// <summary>
        /// One session folder, or null when it is older than the cutoff. Only summary.json and the tail of
        /// events.jsonl are touched, never any other file of the CLI's folder; a locked or transient file
        /// never breaks the scan.
        /// </summary>
        private static Session ReadSession(Probe p, string cwdDir, string dir, DateTime now, DateTime cutoff)
        {
            try
            {
                var summaryFile = new FileInfo(Path.Combine(dir, "summary.json"));
                var eventsFile = new FileInfo(Path.Combine(dir, "events.jsonl"));

                // mtime pre-filter: check file timestamps before parsing summary.json
                DateTime fileUpdated = DateTime.MinValue;
                if (summaryFile.Exists) fileUpdated = Max(fileUpdated, summaryFile.LastWriteTime);
                if (eventsFile.Exists) fileUpdated = Max(fileUpdated, eventsFile.LastWriteTime);
                if (fileUpdated < cutoff) return null;

                var summary = Summary(p, summaryFile);
                DateTime updated = fileUpdated;
                DateTime? stamp = Json.FromIso(Json.Str(summary, "last_active_at")) ?? Json.FromIso(Json.Str(summary, "updated_at"));
                if (stamp.HasValue) updated = Max(updated, stamp.Value);
                if (updated < cutoff) return null;

                string lastTurn = LastTurnEvent(p, eventsFile);
                string status;
                if (lastTurn == null)
                    status = (now - updated).TotalSeconds < 90 ? "busy" : "idle";   // No readable events: recency only.
                else if (lastTurn == "turn_ended")
                    status = "idle";
                else
                    status = (now - updated).TotalSeconds < 180 ? "busy" : "idle";   // A crashed turn must not stay busy forever.

                string cwd = Json.Str(summary, "cwd");
                string folderName = SafeUnescape(Path.GetFileName(cwdDir));
                return new Session
                {
                    Kind = "Grok · CLI",
                    Title = First(Json.Str(summary, "generated_title"), Json.Str(summary, "session_summary"),
                        Probe.LastSegment(cwd), Probe.LastSegment(folderName), "Session"),
                    Status = status,
                    Model = Json.Str(summary, "current_model_id"),
                    Updated = updated,
                };
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        /// <summary>Only the fields of summary.json a session card needs, cached per file change; the rest is never kept.</summary>
        private static Dictionary<string, object> Summary(Probe p, FileInfo fi)
        {
            if (fi == null || !fi.Exists) return new Dictionary<string, object>(0);
            Func<Dictionary<string, object>> load = delegate
            {
                var small = new Dictionary<string, object>(6);
                var doc = Json.ParseFile(fi.FullName);
                if (doc == null) return small;
                Put(small, "cwd", Json.Str(Json.Obj(doc, "info"), "cwd"));
                Put(small, "generated_title", Json.Str(doc, "generated_title"));
                Put(small, "session_summary", Json.Str(doc, "session_summary"));
                Put(small, "current_model_id", Json.Str(doc, "current_model_id"));
                Put(small, "updated_at", Json.Str(doc, "updated_at"));
                Put(small, "last_active_at", Json.Str(doc, "last_active_at"));
                return small;
            };
            return p == null ? load() : p.Cached("grok-summary:" + fi.FullName, fi, load) as Dictionary<string, object>;
        }

        /// <summary>The last recognized turn event in the tail of events.jsonl, or null when there is none readable.
        /// Only the last 4 KB are read, so large logs stay fast.</summary>
        private static string LastTurnEvent(Probe p, FileInfo fi)
        {
            if (fi == null || !fi.Exists) return null;
            Func<string> load = delegate
            {
                var lines = Probe.TailText(fi.FullName, 4096).Split('\n');
                for (int i = lines.Length - 1; i >= 0; i--)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0) continue;
                    string type = Json.Str(Json.Parse(line), "type");
                    if (type != null && TurnEvents.Contains(type)) return type;
                }
                return null;
            };
            return p == null ? load() : p.Cached("grok-events:" + fi.FullName, fi, load) as string;
        }

        private static void Put(Dictionary<string, object> d, string key, string value)
        {
            if (!string.IsNullOrEmpty(value)) d[key] = value;
        }

        private static string First(params string[] values)
        {
            foreach (string v in values) if (!string.IsNullOrWhiteSpace(v)) return v;
            return null;
        }

        private static DateTime Max(DateTime a, DateTime b) { return a >= b ? a : b; }

        /// <summary>
        /// The session token of the xAI sign-in in the CLI's auth.json, or null when there is none that can be used. The
        /// file is keyed "issuer::client id", or by the bare issuer for the legacy sign-in; only the two xAI issuers count,
        /// so no other service's token is ever sent to xAI. As in the CLI, the entry of its own client id comes first, then
        /// any other of the xAI issuer, then the legacy one. Entries of the retired web login (auth_mode web_login, or its
        /// old name grok) are skipped, as the CLI skips them, and so is a token past its expiry: the CLI renews it, not us.
        /// </summary>
        internal static string Token() { return Token(Path.Combine(GrokHome(), "auth.json"), DateTime.UtcNow); }

        internal static string Token(string authFile, DateTime nowUtc)
        {
            var doc = Json.ParseFile(authFile);
            if (doc == null) return null;
            string token = Usable(doc, DefaultScope, nowUtc);
            if (token != null) return token;
            foreach (var key in doc.Keys)
            {
                string issuer = key;
                int scope = issuer.IndexOf("::", StringComparison.Ordinal);
                if (scope >= 0) issuer = issuer.Substring(0, scope);
                if (issuer != Issuer || key == DefaultScope) continue;
                token = Usable(doc, key, nowUtc);
                if (token != null) return token;
            }
            return Usable(doc, LegacyIssuer, nowUtc);
        }

        /// <summary>The token of one entry, or null when it is missing, of the retired web login, or expired.</summary>
        private static string Usable(Dictionary<string, object> doc, string key, DateTime nowUtc)
        {
            object value;
            var entry = doc.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
            if (entry == null) return null;
            string mode = Json.Str(entry, "auth_mode");
            if (mode == "web_login" || mode == "grok") return null;
            string token = Json.Str(entry, "key");
            return string.IsNullOrEmpty(token) || Expired(entry, nowUtc) ? null : token;
        }

        /// <summary>
        /// The CLI writes expires_at as an RFC 3339 timestamp (a chrono DateTime), and when it is absent the token lives
        /// 30 days from create_time. A timestamp that cannot be read counts as not expired: the service then decides.
        /// Both are compared as UTC instants, never through local time.
        /// </summary>
        private static bool Expired(Dictionary<string, object> entry, DateTime nowUtc)
        {
            DateTime expires;
            if (Utc(Json.Str(entry, "expires_at"), out expires)) return expires <= nowUtc;
            DateTime created;
            return Utc(Json.Str(entry, "create_time"), out created) && created.AddDays(30) <= nowUtc;
        }

        private static bool Utc(string text, out DateTime utc)
        {
            DateTimeOffset t;
            if (!string.IsNullOrEmpty(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out t))
            {
                utc = t.UtcDateTime;
                return true;
            }
            utc = DateTime.MinValue;
            return false;
        }

        /// <summary>The weekly credits answer, or null when the service refuses the CLI's sign-in or the network fails.</summary>
        private Usage Fetch(string token)
        {
            var req = (HttpWebRequest)WebRequest.Create(endpoint);
            req.Method = "GET";
            // Accept and User-Agent are restricted headers on .NET Framework: only their properties set them.
            req.Accept = "application/json";
            req.UserAgent = "ai-meter/" + Controller.Version;
            req.AllowAutoRedirect = false;   // The bearer token must not follow a redirect to another site.
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            try
            {
                req.Headers["Authorization"] = "Bearer " + token;
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    if ((int)resp.StatusCode >= 300) return null;   // A redirect is not an answer, and not a refused sign-in.
                    string body = ReadBody(resp);
                    return body == null ? null : Parse(body);
                }
            }
            catch (WebException e)
            {
                NetworkBackoff.Note("grok", e);
                using (var hr = e.Response as HttpWebResponse)
                {
                    if (hr != null && (hr.StatusCode == HttpStatusCode.Unauthorized || hr.StatusCode == HttpStatusCode.Forbidden))
                        needsLogin = true;
                }
                return null;
            }
            catch (ArgumentException)
            {
                needsLogin = true;   // A token with control characters is no token.
                return null;
            }
            catch (IOException) { return null; }
        }

        private const int MaxBody = 1 << 20;

        /// <summary>The response body, or null when it is larger than a credits answer can be.</summary>
        private static string ReadBody(HttpWebResponse resp)
        {
            using (var stream = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                var buffer = new byte[8192];
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (ms.Length + n > MaxBody) return null;
                    ms.Write(buffer, 0, n);
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        /// <summary>
        /// The credits answer: config.creditUsagePercent is the percentage of the weekly pool used, config.currentPeriod
        /// the week (start and end as ISO 8601 with an offset) and config.productUsage the share of that same pool each
        /// Grok product has used. The service speaks proto3 and sends no field at all for a percentage of 0, so an answer
        /// without a percentage but with a weekly period that has started and not ended yet is a fresh week: none of its
        /// pool is used, and it shows as 0 until its reset. A percentage that was sent but is not a number is no answer,
        /// and without a percentage or a running week there is no answer and no number is made up; a missing or unreadable
        /// period only leaves the reset out.
        /// </summary>
        internal static Usage Parse(string json) { return Parse(json, DateTime.UtcNow); }

        internal static Usage Parse(string json, DateTime nowUtc)
        {
            var config = Json.Obj(Json.Parse(json), "config");
            var period = Json.Obj(config, "currentPeriod");
            double? used = Number(config, "creditUsagePercent");
            if (!used.HasValue || double.IsNaN(used.Value) || double.IsInfinity(used.Value))
            {
                if (Sent(config, "creditUsagePercent") || !FreshWeek(period, nowUtc)) return null;
                used = 0;
            }
            var u = new Usage { Source = "live", At = DateTime.Now };
            u.Windows.Add(new UsageWindow
            {
                Label = "Weekly credits",
                Short = UsageWindow.ShortWeek,
                Used = Math.Max(0, Math.Min(100, used.Value)),
                StartedAt = Json.FromIso(Json.Str(period, "start")),
                ResetsAt = Json.FromIso(Json.Str(period, "end")),
            });
            foreach (var product in Json.Items(config, "productUsage"))
            {
                string name;
                double? share = Number(product, "usagePercent");
                if (share.HasValue && share.Value > 0 && !double.IsInfinity(share.Value) && Products.TryGetValue(Json.Str(product, "product") ?? "", out name))
                    u.Breakdown.Add(new KeyValuePair<string, double>(name, Math.Min(100, share.Value)));
            }
            return u;
        }

        /// <summary>A value the service sent as a JSON number: not a boolean, which Json.Num would read as 0 or 1.</summary>
        private static double? Number(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v is bool) return null;
            return Json.Num(d, key);
        }

        /// <summary>Whether the key is in the answer at all: proto3 omits a zero value, so what is absent says zero, while a value that came wrong says nothing.</summary>
        private static bool Sent(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null;
        }

        /// <summary>
        /// Whether the period is the current weekly pool: of the weekly type and between its start and its end, both of
        /// which must be readable instants. A week that ran out or has not begun carries no promise about its percentage.
        /// </summary>
        private static bool FreshWeek(Dictionary<string, object> period, DateTime nowUtc)
        {
            if (period == null) return false;
            string type = Json.Str(period, "type");
            if (type == null || (type != "USAGE_PERIOD_TYPE_WEEKLY" && type != "WEEKLY")) return false;
            DateTime start, end;
            return Utc(Json.Str(period, "start"), out start) && Utc(Json.Str(period, "end"), out end)
                && start <= nowUtc && nowUtc < end;
        }

        /// <summary>The names of the products, which share the one weekly pool.</summary>
        private static readonly Dictionary<string, string> Products = new Dictionary<string, string>
        {
            { "GrokBuild", "Grok Build" }, { "GrokChat", "Chat" }, { "AppBuilder", "App Builder" }, { "Automations", "Automations" },
        };
    }
}
