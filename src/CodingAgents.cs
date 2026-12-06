using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AIMeter
{
    /// <summary>
    /// Sessions of coding CLIs (OpenCode, Pi, Gemini CLI, Antigravity CLI, Qwen Code, Goose, Crush, Cline, Kilo, Hermes,
    /// Mistral Vibe): title, folder, model in use and context occupied, from their local files on Windows and in WSL (if
    /// already running). Pi sessions are also read from the folders that running Pi processes name (RunningAgents).
    /// Sessions active in the last 30 minutes are shown. Read-only.
    /// </summary>
    internal sealed class CodingAgents
    {
        private const int RecentMinutes = 30;
        private readonly Settings S;
        private List<Session> last = new List<Session>();
        private DateTime scannedAt = DateTime.MinValue;

        /// <summary>A session read from files, before it becomes an interface row.</summary>
        private sealed class Found
        {
            public string Agent, Title, Model, Cwd;
            public string Provider;   // The agent's provider id, such as "openrouter", when the session records it.
            public string File;       // Source file, so a folder reached in two ways is read once.
            public DateTime Updated;
            public int Context;
            /// <summary>The content says the reply is in progress; valid only if the file was written less than Fresh minutes ago.</summary>
            public bool Pending;
            public double Fresh = 10;
            public bool Working { get { return Pending && (DateTime.Now - Updated).TotalMinutes < Fresh; } }
        }

        /// <summary>Where sessions are looked for; Root is the WSL distribution's root folder (null on Windows).</summary>
        private sealed class Place { public string Home, Where, Root; }

        public CodingAgents(Settings s) { S = s; }

        public List<Session> Collect(Probe p)
        {
            if ((DateTime.Now - scannedAt).TotalSeconds < (p.SavingPower ? 120 : 30)) return last;
            scannedAt = DateTime.Now;
            var places = new List<Place> { new Place { Home = Probe.Home, Where = "Windows" } };
            if (p.WslUp) places.Add(new Place { Home = p.WslHome, Where = "WSL", Root = p.WslRoot });
            last = Scan(p, places);
            return last;
        }

        /// <summary>Sessions found in any user folder, read as a Windows home (used to test the formats).</summary>
        internal List<Session> ScanHome(Probe p, string home) { return Scan(p, new List<Place> { new Place { Home = home, Where = "Windows" } }); }

        private List<Session> Scan(Probe p, List<Place> places)
        {
            var all = new List<Tuple<Found, string>>();
            foreach (var pl in places)
            {
                Action<IEnumerable<Found>> add = items => { foreach (var f in items) all.Add(Tuple.Create(f, pl.Where)); };
                try { add(OpenCodeLike(p, pl, "OpenCode", @".local\share\opencode", "opencode.db")); } catch (Exception) { }
                try { add(OpenCodeLike(p, pl, "Kilo", @".local\share\kilo", "kilo.db")); } catch (Exception) { }
                try { add(Pi(p, PiRoot(pl))); } catch (Exception) { }
                try { add(Gemini(p, pl)); } catch (Exception) { }
                try { add(Antigravity(p, pl)); } catch (Exception) { }
                try { add(Qwen(p, pl)); } catch (Exception) { }
                try { add(Goose(p, pl)); } catch (Exception) { }
                try { add(Crush(p, pl)); } catch (Exception) { }
                try { add(Cline(p, pl)); } catch (Exception) { }
                try { add(Hermes(p, pl)); } catch (Exception) { }
                try { add(Vibe(p, pl)); }
                catch (Exception) { /* Another program's files, possibly mid-write or unreadable: skip Vibe, keep the other agents. */ }
            }
            try
            {
                foreach (var folder in RunningAgents.PiSessionFolders(p))
                    foreach (var f in Pi(p, folder.Path)) all.Add(Tuple.Create(f, folder.Where));
            }
            catch (Exception) { }
            return all.GroupBy(t => t.Item1.File ?? Guid.NewGuid().ToString(), StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                .Where(t => (DateTime.Now - t.Item1.Updated).TotalMinutes <= RecentMinutes)
                .OrderByDescending(t => t.Item1.Updated).Take(12)
                .Select(t => new Session
                {
                    Kind = t.Item2 == "WSL" ? t.Item1.Agent + " · WSL" : t.Item1.Agent,
                    Title = string.IsNullOrEmpty(t.Item1.Title) ? L.T("Untitled session") : Shorten(t.Item1.Title),
                    Model = t.Item1.Model,
                    Provider = t.Item1.Provider,
                    Status = t.Item1.Working ? "busy" : "idle",
                    Updated = t.Item1.Updated,
                    Note = t.Item1.Context > 0 ? L.F("{0} tokens in context", Ui.Tokens(t.Item1.Context)) : null,
                }).ToList();
        }

        private static string Shorten(string s)
        {
            s = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return s.Length > 70 ? s.Substring(0, 67) + "…" : s;
        }

        private static bool Recent(FileInfo f) { return f.Exists && (DateTime.Now - f.LastWriteTime).TotalMinutes <= RecentMinutes; }

        // ================================================================ SQLite databases
        /// <summary>
        /// The database to open. WAL databases inside WSL cannot be opened through \\wsl.localhost (shared memory is not
        /// available): the file and its WAL are copied to a temporary folder, only when they change.
        /// </summary>
        internal static string Openable(string path)
        {
            if (!path.StartsWith(@"\\") || !File.Exists(path)) return path;
            try
            {
                var db = new FileInfo(path);
                if (db.Length > 64L * 1024 * 1024) return null;
                string dir = Path.Combine(Path.GetTempPath(), "AIMeter", Math.Abs(path.ToLowerInvariant().GetHashCode()).ToString(CultureInfo.InvariantCulture));
                Directory.CreateDirectory(dir);
                string copy = Path.Combine(dir, db.Name);
                foreach (var ext in new[] { "", "-wal" })
                {
                    var src = new FileInfo(path + ext);
                    var dst = new FileInfo(copy + ext);
                    if (!src.Exists) { if (dst.Exists) dst.Delete(); continue; }
                    if (dst.Exists && dst.Length == src.Length && dst.LastWriteTimeUtc == src.LastWriteTimeUtc) continue;
                    File.Copy(src.FullName, dst.FullName, true);
                    File.SetLastWriteTimeUtc(dst.FullName, src.LastWriteTimeUtc);
                    if (File.Exists(copy + "-shm")) File.Delete(copy + "-shm");
                }
                return copy;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        /// <summary>The file that changes on every write: the WAL if present, otherwise the database.</summary>
        private static FileInfo Stamp(string db)
        {
            var wal = new FileInfo(db + "-wal");
            return wal.Exists && wal.Length > 0 ? wal : new FileInfo(db);
        }

        private static string S0(object[] row, int i) { return row.Length > i && row[i] != null ? Convert.ToString(row[i], CultureInfo.InvariantCulture) : null; }
        private static double N0(object[] row, int i) { return row.Length > i ? (JPath.Num(row[i]) ?? 0) : 0; }

        // ================================================================ OpenCode (and Kilo, a fork of it)
        /// <summary>
        /// OpenCode and Kilo share this reader. Current OpenCode (live database, 2026-12-06) writes session_v2 and
        /// session_message: model is {"id","providerID"}, the message kind is the type column, and a finished turn
        /// appends an idle row. time_updated, time_busy and time_idle are Unix milliseconds. The token columns on
        /// session_v2 are cumulative, so context is the latest assistant message. Kilo's published schema is still
        /// session/message (no kilo.db on this PC, December 2026); a database without session_v2 keeps that query.
        /// </summary>
        private static IEnumerable<Found> OpenCodeLike(Probe p, Place pl, string agent, string dir, string file)
        {
            string db = Path.Combine(pl.Home, dir, file);
            if (pl.Where == "Windows" && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XDG_DATA_HOME")))
                db = Path.Combine(Environment.GetEnvironmentVariable("XDG_DATA_HOME"), Path.GetFileName(dir), file);
            if (!File.Exists(db)) return new Found[0];
            var stamp = Stamp(db);
            if (!Recent(stamp)) return new Found[0];
            return (List<Found>)p.Cached("agent:" + agent + ":" + db, stamp, () =>
            {
                string path = Openable(db);
                long cutoff = (long)(DateTime.UtcNow.AddMinutes(-RecentMinutes) - new DateTime(1970, 1, 1)).TotalMilliseconds;
                var current = OpenCodeCurrent(path, agent, cutoff);
                return current ?? OpenCodeLegacy(path, agent, cutoff);
            });
        }

        /// <summary>session_v2 rows, or null when that table is not there (older OpenCode, or Kilo).</summary>
        private static List<Found> OpenCodeCurrent(string path, string agent, long cutoff)
        {
            var rows = Sqlite.Rows(path, "SELECT id, title, directory, model, time_updated, time_busy, time_idle FROM session_v2 WHERE parent_id IS NULL AND time_archived IS NULL AND time_updated > "
                                         + cutoff.ToString(CultureInfo.InvariantCulture) + " ORDER BY time_updated DESC LIMIT 4", 4);
            if (rows == null) return null;
            var list = new List<Found>();
            foreach (var r in rows)
            {
                var f = new Found { Agent = agent, Title = S0(r, 1), Cwd = S0(r, 2), Updated = Json.FromUnixMs(N0(r, 4)) ?? DateTime.MinValue };
                var model = Json.ParseAny(S0(r, 3) ?? "");
                f.Model = JPath.Str(JPath.Get(model, "id"));
                f.Provider = JPath.Str(JPath.Get(model, "providerID"));
                string sessionModel = f.Model, sessionProvider = f.Provider;
                string id = Sqlite.Quote(S0(r, 0));
                // Idle (and compaction, system, …) rows sit after the reply and carry no tokens.
                var assistant = Sqlite.Rows(path, "SELECT data FROM session_message WHERE session_id = " + id + " AND type = 'assistant' ORDER BY time_created DESC LIMIT 1", 1);
                if (assistant != null && assistant.Count > 0) OpenCodeMessage(f, "assistant", Json.ParseAny(S0(assistant[0], 0) ?? ""));
                var last = Sqlite.Rows(path, "SELECT type FROM session_message WHERE session_id = " + id + " AND type IN ('assistant','user') ORDER BY time_created DESC LIMIT 1", 1);
                // A user row is the request now in progress: show the session's model, not the previous reply's.
                if (last != null && last.Count > 0 && S0(last[0], 0) == "user")
                {
                    f.Pending = true;
                    f.Model = sessionModel ?? f.Model;
                    if (sessionProvider != null) f.Provider = sessionProvider;
                }
                // time_busy newer than time_idle is OpenCode's own "working" mark, including while the reply streams.
                if (N0(r, 5) > N0(r, 6)) f.Pending = true;
                list.Add(f);
            }
            return list;
        }

        /// <summary>The session/message tables OpenCode used before session_v2, which Kilo still documents.</summary>
        private static List<Found> OpenCodeLegacy(string path, string agent, long cutoff)
        {
            var list = new List<Found>();
            var rows = Sqlite.Rows(path, "SELECT id, title, directory, model, time_updated FROM session WHERE parent_id IS NULL AND time_archived IS NULL AND time_updated > "
                                         + cutoff.ToString(CultureInfo.InvariantCulture) + " ORDER BY time_updated DESC LIMIT 4", 4);
            if (rows == null) return list;
            foreach (var r in rows)
            {
                var f = new Found { Agent = agent, Title = S0(r, 1), Cwd = S0(r, 2), Updated = Json.FromUnixMs(N0(r, 4)) ?? DateTime.MinValue };
                var model = Json.ParseAny(S0(r, 3) ?? "");
                f.Model = JPath.Str(JPath.Get(model, "id"));
                f.Provider = JPath.Str(JPath.Get(model, "providerID"));
                var msg = Sqlite.Rows(path, "SELECT data FROM message WHERE session_id = " + Sqlite.Quote(S0(r, 0)) + " ORDER BY time_created DESC LIMIT 1", 1);
                if (msg != null && msg.Count > 0) OpenCodeMessage(f, null, Json.ParseAny(S0(msg[0], 0) ?? ""));
                list.Add(f);
            }
            return list;
        }

        /// <summary>
        /// Apply one message. type is the session_message column; older rows carry role, modelID and providerID in data.
        /// An assistant row without time.completed is a reply still streaming.
        /// </summary>
        private static void OpenCodeMessage(Found f, string type, object data)
        {
            string role = !string.IsNullOrEmpty(type) ? type : JPath.Str(JPath.Get(data, "role"));
            string model = JPath.Str(JPath.Get(data, "model.id")) ?? JPath.Str(JPath.Get(data, "modelID"));
            string provider = JPath.Str(JPath.Get(data, "model.providerID")) ?? JPath.Str(JPath.Get(data, "providerID"));
            if (model != null) f.Model = model;
            if (provider != null) f.Provider = provider;
            if (role == "assistant")
            {
                f.Pending = JPath.Get(data, "time.completed") == null;
                f.Context = (int)((JPath.Num(JPath.Get(data, "tokens.input")) ?? 0) + (JPath.Num(JPath.Get(data, "tokens.cache.read")) ?? 0)
                                 + (JPath.Num(JPath.Get(data, "tokens.cache.write")) ?? 0) + (JPath.Num(JPath.Get(data, "tokens.output")) ?? 0));
            }
            else if (role == "user") f.Pending = true;
        }

        // ================================================================ Pi
        private static string PiRoot(Place pl)
        {
            return pl.Where == "Windows"
                ? (Environment.GetEnvironmentVariable("PI_CODING_AGENT_SESSION_DIR")
                   ?? Path.Combine(Environment.GetEnvironmentVariable("PI_CODING_AGENT_DIR") ?? Path.Combine(pl.Home, @".pi\agent"), "sessions"))
                : Path.Combine(pl.Home, @".pi\agent\sessions");
        }

        /// <summary>
        /// The folders of a Pi session root: the default root keeps one folder per working directory, while
        /// --session-dir puts the files directly in the folder given.
        /// </summary>
        internal static IEnumerable<string> PiSessionDirs(string root)
        {
            yield return root;
            foreach (var dir in Probe.SafeDirs(root)) yield return dir;
        }

        private static IEnumerable<Found> Pi(Probe p, string root)
        {
            var list = new List<Found>();
            foreach (var dir in PiSessionDirs(root))
                foreach (var fi in Probe.SafeFiles(dir, "*.jsonl").Where(Recent))
                {
                    var f = (Found)p.Cached("agent:pi:" + fi.FullName, fi, () => PiFile(fi));
                    if (f != null) list.Add(f);
                }
            return list;
        }

        private static Found PiFile(FileInfo fi)
        {
            var f = new Found { Agent = "Pi", Updated = fi.LastWriteTime, File = fi.FullName };
            var header = Json.ParseAny(Probe.ReadFirstLine(fi.FullName, 65536) ?? "");
            f.Cwd = JPath.Str(JPath.Get(header, "cwd"));
            string lastRole = null, lastStop = null;
            foreach (var line in Lines(Probe.TailText(fi.FullName, 262144)))
            {
                var e = Json.ParseAny(line);
                string type = JPath.Str(JPath.Get(e, "type"));
                if (type == "session_info" && JPath.Str(JPath.Get(e, "name")) != null) f.Title = JPath.Str(JPath.Get(e, "name"));
                else if (type == "model_change")
                {
                    f.Model = JPath.Str(JPath.Get(e, "modelId")) ?? f.Model;
                    f.Provider = JPath.Str(JPath.Get(e, "provider")) ?? f.Provider;
                }
                else if (type == "message")
                {
                    lastRole = JPath.Str(JPath.Get(e, "message.role"));
                    if (lastRole != "assistant") continue;
                    lastStop = JPath.Str(JPath.Get(e, "message.stopReason"));
                    f.Model = JPath.Str(JPath.Get(e, "message.model")) ?? f.Model;
                    f.Provider = JPath.Str(JPath.Get(e, "message.provider")) ?? f.Provider;
                    var u = JPath.Get(e, "message.usage");
                    // Same formula as Pi; interrupted or failed replies do not count.
                    if (u != null && lastStop != "aborted" && lastStop != "error")
                    {
                        int ctx = (int)(JPath.Num(JPath.Get(u, "totalTokens")) ?? 0);
                        if (ctx == 0) ctx = (int)((JPath.Num(JPath.Get(u, "input")) ?? 0) + (JPath.Num(JPath.Get(u, "output")) ?? 0) + (JPath.Num(JPath.Get(u, "cacheRead")) ?? 0) + (JPath.Num(JPath.Get(u, "cacheWrite")) ?? 0));
                        if (ctx > 0) f.Context = ctx;
                    }
                }
            }
            if (f.Title == null) f.Title = FirstUserText(fi.FullName, e => JPath.Str(JPath.Get(e, "message.role")) == "user" ? JPath.Get(e, "message.content") : null);
            // The agent loop is in progress if the last message is not a completed reply.
            f.Pending = !(lastRole == "assistant" && (lastStop == "stop" || lastStop == "length" || lastStop == "aborted" || lastStop == "error"));
            f.Fresh = 3;
            return f;
        }

        // ================================================================ Gemini CLI
        private static IEnumerable<Found> Gemini(Probe p, Place pl)
        {
            var list = new List<Found>();
            foreach (var proj in Probe.SafeDirs(Path.Combine(pl.Home, @".gemini\tmp")))
                foreach (var fi in Probe.SafeFiles(Path.Combine(proj, "chats"), "session-*.jsonl").Where(Recent))
                {
                    var f = (Found)p.Cached("agent:gemini:" + fi.FullName, fi, () => GeminiFile(fi, proj));
                    if (f != null) list.Add(f);
                }
            return list;
        }

        private static Found GeminiFile(FileInfo fi, string projectDir)
        {
            var f = new Found { Agent = "Gemini CLI", Updated = fi.LastWriteTime };
            try { string root = Path.Combine(projectDir, ".project_root"); if (File.Exists(root)) f.Cwd = File.ReadAllText(root).Trim(); }
            catch (IOException) { }
            string lastType = null;
            var first = Json.ParseAny(Probe.ReadFirstLine(fi.FullName, 65536) ?? "");
            f.Title = JPath.Str(JPath.Get(first, "summary"));
            foreach (var line in Lines(Probe.TailText(fi.FullName, 262144)))
            {
                var e = Json.ParseAny(line);
                var set = JPath.Get(e, "$set");
                if (set != null)
                {
                    f.Title = JPath.Str(JPath.Get(set, "summary")) ?? f.Title;
                    var t = JPath.Date(JPath.Get(set, "lastUpdated"));
                    if (t != null) f.Updated = t.Value;
                    continue;
                }
                string type = JPath.Str(JPath.Get(e, "type"));
                if (type == null) continue;
                lastType = type;
                if (type == "gemini")
                {
                    f.Model = JPath.Str(JPath.Get(e, "model")) ?? f.Model;
                    int input = (int)(JPath.Num(JPath.Get(e, "tokens.input")) ?? 0);
                    if (input > 0) f.Context = input;
                }
            }
            if (f.Title == null) f.Title = FirstUserText(fi.FullName, e => JPath.Str(JPath.Get(e, "type")) == "user" ? JPath.Get(e, "content") : null);
            f.Pending = lastType == "user";
            f.Fresh = 2;
            return f;
        }

        // ================================================================ Antigravity CLI (agy)
        /// <summary>
        /// agy keeps one row per conversation in conversation_summaries.db, with title, workspace, run status and last
        /// change as plain columns. The model is only in the conversation's own database, inside a protobuf blob.
        /// agy has no other provider than the Google AI plan, so its sessions go with Antigravity's limits when that
        /// card is shown.
        /// </summary>
        private static IEnumerable<Found> Antigravity(Probe p, Place pl)
        {
            string root = Path.Combine(pl.Home, @".gemini\antigravity-cli");
            string db = Path.Combine(root, "conversation_summaries.db");
            if (!File.Exists(db) || !Recent(Stamp(db))) return new Found[0];
            return (List<Found>)p.Cached("agent:antigravity:" + db, Stamp(db), () =>
            {
                var list = new List<Found>();
                // Subagents have a parent; killed conversations are over.
                var rows = Sqlite.Rows(Openable(db), "SELECT conversation_id, title, workspace_uris, status, last_modified_time FROM conversation_summaries"
                                                    + " WHERE parent_conversation_id = '' AND killed = 0 ORDER BY last_modified_time DESC LIMIT 4", 4);
                if (rows == null) return list;
                foreach (var r in rows)
                {
                    var f = new Found { Agent = "Antigravity CLI", Provider = "google-antigravity", Title = S0(r, 1), Updated = GoTime(S0(r, 4)) ?? DateTime.MinValue };
                    var uris = Json.ParseAny(S0(r, 2) ?? "") as IList;
                    string uri = uris != null && uris.Count > 0 ? uris[0] as string : null;
                    if (uri != null && uri.StartsWith("file://", StringComparison.Ordinal)) f.Cwd = Uri.UnescapeDataString(uri.Substring(7));
                    string status = S0(r, 3);
                    f.Pending = status == "CASCADE_RUN_STATUS_RUNNING" || status == "CASCADE_RUN_STATUS_BUSY" || status == "CASCADE_RUN_STATUS_CANCELING";
                    if ((DateTime.Now - f.Updated).TotalMinutes <= RecentMinutes) f.Model = AntigravityModel(Path.Combine(root, "conversations", S0(r, 0) + ".db"));
                    list.Add(f);
                }
                return list;
            });
        }

        /// <summary>
        /// The model id chosen for the conversation, such as "gemini-3.8-flash-high", from the latest executor_metadata
        /// row (field 10.1.28, seen in agy 1.4). Null if the file or the field is missing: agy publishes no schema.
        /// </summary>
        private static string AntigravityModel(string conversation)
        {
            if (!File.Exists(conversation)) return null;
            var rows = Sqlite.Rows(Openable(conversation), "SELECT hex(data) FROM executor_metadata ORDER BY idx DESC LIMIT 1", 1);
            if (rows == null || rows.Count == 0) return null;
            string hex = S0(rows[0], 0) ?? "";
            var data = new byte[hex.Length / 2];
            for (int i = 0; i < data.Length; i++) data[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            string model = ProtoText(data, 10, 1, 28);
            return string.IsNullOrEmpty(model) ? null : model;
        }

        /// <summary>
        /// The text at a path of protobuf field numbers, following the first length-delimited field with each number.
        /// Needs no schema; returns null when a field is missing or the bytes are not a well-formed message.
        /// </summary>
        internal static string ProtoText(byte[] data, params int[] path)
        {
            int start = 0, end = data.Length;
            foreach (int wanted in path)
            {
                int pos = start, found = -1, length = 0;
                while (pos < end && found < 0)
                {
                    ulong key;
                    if (!Varint(data, ref pos, end, out key)) return null;
                    int wire = (int)(key & 7);
                    ulong value;
                    switch (wire)
                    {
                        case 0: if (!Varint(data, ref pos, end, out value)) return null; break;
                        case 1: pos += 8; break;
                        case 5: pos += 4; break;
                        case 2:
                            if (!Varint(data, ref pos, end, out value) || value > (ulong)(end - pos)) return null;
                            if ((int)(key >> 3) == wanted) { found = pos; length = (int)value; }
                            pos += (int)value;
                            break;
                        default: return null;   // Groups are not used by current encoders.
                    }
                    if (pos > end) return null;
                }
                if (found < 0) return null;
                start = found;
                end = found + length;
            }
            try { return new UTF8Encoding(false, true).GetString(data, start, end - start); }
            catch (ArgumentException) { return null; }
        }

        private static bool Varint(byte[] data, ref int pos, int end, out ulong value)
        {
            value = 0;
            for (int shift = 0; shift < 64 && pos < end; shift += 7)
            {
                byte b = data[pos++];
                value |= (ulong)(b & 0x7f) << shift;
                if (b < 0x80) return true;
            }
            return false;
        }

        /// <summary>A Go time as stored by agy, "2026-11-02 12:04:30.669840086+00:00"; fractions of a second are dropped.</summary>
        internal static DateTime? GoTime(string s)
        {
            if (s == null || s.Length < 25) return null;
            DateTimeOffset t;
            if (!DateTimeOffset.TryParseExact(s.Substring(0, 19) + s.Substring(s.Length - 6), "yyyy-MM-dd HH:mm:sszzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return null;
            // A conversation that never ran is stored as year 1.
            return t.Year < 2000 ? (DateTime?)null : t.LocalDateTime;
        }

        // ================================================================ Qwen Code
        private static IEnumerable<Found> Qwen(Probe p, Place pl)
        {
            string root = pl.Where == "Windows"
                ? (Environment.GetEnvironmentVariable("QWEN_RUNTIME_DIR") ?? Environment.GetEnvironmentVariable("QWEN_HOME") ?? Path.Combine(pl.Home, ".qwen"))
                : Path.Combine(pl.Home, ".qwen");
            var list = new List<Found>();
            foreach (var proj in Probe.SafeDirs(Path.Combine(root, "projects")))
            {
                string chats = Path.Combine(proj, "chats");
                foreach (var fi in Probe.SafeFiles(chats, "*.jsonl").Where(Recent))
                {
                    var f = (Found)p.Cached("agent:qwen:" + fi.FullName, fi, () => QwenFile(fi));
                    if (f == null) continue;
                    // "runtime" file written while the interactive session is open, with the process PID.
                    var rt = Json.ParseFile(Path.Combine(chats, Path.GetFileNameWithoutExtension(fi.Name) + ".runtime.json"));
                    uint pid = (uint)(JPath.Num(JPath.Get(rt, "pid")) ?? 0);
                    bool open = rt != null && (pl.Where != "Windows" || p.Procs.ContainsKey(pid));
                    f.Pending = open;
                    f.Fresh = 2;
                    list.Add(f);
                }
            }
            return list;
        }

        private static Found QwenFile(FileInfo fi)
        {
            var f = new Found { Agent = "Qwen Code", Updated = fi.LastWriteTime };
            foreach (var line in Lines(Probe.TailText(fi.FullName, 262144)))
            {
                var e = Json.ParseAny(line);
                f.Cwd = JPath.Str(JPath.Get(e, "cwd")) ?? f.Cwd;
                string type = JPath.Str(JPath.Get(e, "type")), sub = JPath.Str(JPath.Get(e, "subtype"));
                if (type == "system" && sub == "custom_title") f.Title = JPath.Str(JPath.Get(e, "systemPayload.customTitle")) ?? f.Title;
                f.Model = JPath.Str(JPath.Get(e, "model")) ?? JPath.Str(JPath.Get(e, "executionContext.modelId")) ?? f.Model;
                if (type == "assistant")
                {
                    int ctx = (int)(JPath.Num(JPath.Get(e, "usageMetadata.promptTokenCount")) ?? 0);
                    if (ctx > 0) f.Context = ctx;
                }
            }
            if (f.Title == null) f.Title = FirstUserText(fi.FullName, e => JPath.Str(JPath.Get(e, "type")) == "user" ? JPath.Get(e, "message.parts") : null);
            return f;
        }

        // ================================================================ Goose
        private static IEnumerable<Found> Goose(Probe p, Place pl)
        {
            string db = pl.Where == "Windows"
                ? Path.Combine(Environment.GetEnvironmentVariable("GOOSE_PATH_ROOT") != null ? Path.Combine(Environment.GetEnvironmentVariable("GOOSE_PATH_ROOT"), "data") : Path.Combine(Probe.AppData, @"Block\goose\data"), @"sessions\sessions.db")
                : Path.Combine(pl.Home, @".local\share\goose\sessions\sessions.db");
            if (!File.Exists(db) || !Recent(Stamp(db))) return new Found[0];
            return (List<Found>)p.Cached("agent:goose:" + db, Stamp(db), () =>
            {
                var list = new List<Found>();
                var rows = Sqlite.Rows(Openable(db), "SELECT id, name, working_dir, provider_name, model_config_json, total_tokens, updated_at FROM sessions WHERE archived_at IS NULL ORDER BY updated_at DESC LIMIT 4", 4);
                if (rows == null) return list;
                foreach (var r in rows)
                {
                    DateTime t;
                    var f = new Found { Agent = "Goose", Title = S0(r, 1), Cwd = S0(r, 2), Context = (int)N0(r, 5) };
                    f.Model = JPath.Str(JPath.Get(Json.ParseAny(S0(r, 4) ?? ""), "model_name"));
                    if (DateTime.TryParseExact(S0(r, 6) ?? "", "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out t))
                        f.Updated = t.ToLocalTime();
                    f.Pending = true;
                    f.Fresh = 1;
                    list.Add(f);
                }
                return list;
            });
        }

        // ================================================================ Crush (one database per project, listed in projects.json)
        private static IEnumerable<Found> Crush(Probe p, Place pl)
        {
            string index = pl.Where == "Windows"
                ? Path.Combine(Environment.GetEnvironmentVariable("CRUSH_GLOBAL_DATA") ?? Path.Combine(Probe.LocalAppData, "crush"), "projects.json")
                : Path.Combine(pl.Home, @".local\share\crush\projects.json");
            var projects = JPath.Get(Json.ParseFile(index), "projects") as IList;
            var list = new List<Found>();
            if (projects == null) return list;
            foreach (var proj in projects)
            {
                string dataDir = JPath.Str(JPath.Get(proj, "data_dir"));
                if (string.IsNullOrEmpty(dataDir)) continue;
                if (pl.Where == "WSL") dataDir = pl.Home.Substring(0, pl.Home.IndexOf(@"\home\", StringComparison.Ordinal)) + dataDir.Replace('/', '\\');
                string db = Path.Combine(dataDir, "crush.db");
                if (!File.Exists(db) || !Recent(Stamp(db))) continue;
                string cwd = JPath.Str(JPath.Get(proj, "path"));
                list.AddRange((List<Found>)p.Cached("agent:crush:" + db, Stamp(db), () =>
                {
                    var found = new List<Found>();
                    string path = Openable(db);
                    var rows = Sqlite.Rows(path, "SELECT id, title, prompt_tokens, updated_at FROM sessions WHERE parent_session_id IS NULL ORDER BY updated_at DESC LIMIT 3", 3);
                    if (rows == null) return found;
                    foreach (var r in rows)
                    {
                        var f = new Found { Agent = "Crush", Title = S0(r, 1), Cwd = cwd, Context = (int)N0(r, 2), Updated = Json.FromUnix(N0(r, 3)) ?? DateTime.MinValue };
                        var m = Sqlite.Rows(path, "SELECT model, role, finished_at FROM messages WHERE session_id = " + Sqlite.Quote(S0(r, 0)) + " ORDER BY created_at DESC LIMIT 1", 1);
                        if (m != null && m.Count > 0)
                        {
                            f.Model = S0(m[0], 0);
                            f.Pending = S0(m[0], 1) == "assistant" && m[0][2] == null;
                        }
                        found.Add(f);
                    }
                    return found;
                }));
            }
            return list;
        }

        // ================================================================ Cline CLI
        private static IEnumerable<Found> Cline(Probe p, Place pl)
        {
            string db = Path.Combine(pl.Home, @".cline\data\db\sessions.db");
            if (!File.Exists(db) || !Recent(Stamp(db))) return new Found[0];
            var rows = (List<object[]>)p.Cached("agent:cline:" + db, Stamp(db), () =>
                Sqlite.Rows(Openable(db), "SELECT session_id, status, model, cwd, prompt, updated_at, pid, ended_at FROM sessions WHERE is_subagent = 0 ORDER BY updated_at DESC LIMIT 4", 4) ?? new List<object[]>());
            return rows.Select(r =>
            {
                var f = new Found { Agent = "Cline", Model = S0(r, 2), Cwd = S0(r, 3), Title = S0(r, 4), Updated = JPath.Date(S0(r, 5)) ?? DateTime.MinValue };
                bool alive = r[7] == null && (pl.Where != "Windows" || p.Procs.ContainsKey((uint)N0(r, 6)));
                string status = (S0(r, 1) ?? "").ToLowerInvariant();
                f.Pending = alive && (status == "running" || status == "active" || status == "busy");
                f.Fresh = double.MaxValue;
                return f;
            }).ToList();
        }

        // ================================================================ Hermes Agent
        /// <summary>
        /// Hermes keeps its sessions in state.db in its home: HERMES_HOME or %LOCALAPPDATA%\hermes on Windows (older
        /// versions used ~/.hermes there too), ~/.hermes in WSL. Times are Unix seconds; a session in progress has no
        /// ended_at, and its last active message is the user's or a tool's, or an assistant message without a finish reason.
        /// </summary>
        private static IEnumerable<Found> Hermes(Probe p, Place pl)
        {
            var list = new List<Found>();
            foreach (var db in HermesDatabases(pl.Home, pl.Where == "Windows"))
            {
                if (!File.Exists(db) || !Recent(Stamp(db))) continue;
                list.AddRange((List<Found>)p.Cached("agent:hermes:" + db, Stamp(db), () =>
                {
                    var found = new List<Found>();
                    string path = Openable(db);
                    string cutoff = (DateTime.UtcNow.AddMinutes(-RecentMinutes) - new DateTime(1970, 1, 1)).TotalSeconds.ToString(CultureInfo.InvariantCulture);
                    var rows = Sqlite.Rows(path, "SELECT id, title, cwd, model, billing_provider, COALESCE(last_activity_at, started_at), ended_at FROM sessions"
                                                 + " WHERE parent_session_id IS NULL AND archived = 0 AND hidden = 0 AND COALESCE(last_activity_at, started_at) > " + cutoff
                                                 + " ORDER BY COALESCE(last_activity_at, started_at) DESC LIMIT 4", 4);
                    if (rows == null) return found;
                    foreach (var r in rows)
                    {
                        var f = new Found { Agent = "Hermes", Title = S0(r, 1), Cwd = S0(r, 2), Model = S0(r, 3), Provider = S0(r, 4), File = db + "#" + S0(r, 0),
                                            Updated = Json.FromUnix(N0(r, 5)) ?? DateTime.MinValue };
                        var m = Sqlite.Rows(path, "SELECT role, finish_reason, timestamp FROM messages WHERE session_id = " + Sqlite.Quote(S0(r, 0))
                                                  + " AND active = 1 ORDER BY id DESC LIMIT 1", 1);
                        if (m != null && m.Count > 0)
                        {
                            string role = S0(m[0], 0);
                            f.Pending = r[6] == null && (role == "user" || role == "tool" || (role == "assistant" && m[0][1] == null));
                            var at = Json.FromUnix(N0(m[0], 2));
                            if (at.HasValue && at.Value > f.Updated) f.Updated = at.Value;
                        }
                        found.Add(f);
                    }
                    return found;
                }));
            }
            return list;
        }

        /// <summary>Where Hermes keeps state.db in a home, on Windows or in WSL, without repeats; the files may not exist.</summary>
        internal static IEnumerable<string> HermesDatabases(string home, bool windows)
        {
            var homes = new List<string>();
            if (windows)
            {
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HERMES_HOME"))) homes.Add(Environment.GetEnvironmentVariable("HERMES_HOME"));
                homes.Add(Path.Combine(home, @"AppData\Local\hermes"));
            }
            homes.Add(Path.Combine(home, ".hermes"));
            return homes.Select(h => Path.Combine(h, "state.db")).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        // ================================================================ utilities
        private static IEnumerable<string> Lines(string text)
        {
            return (text ?? "").Split('\n').Select(l => l.Trim().TrimStart('\uFEFF')).Where(l => l.StartsWith("{"));
        }

        /// <summary>The text of the user's first message, used as the title when the session has none.</summary>
        private static string FirstUserText(string path, Func<object, object> content)
        {
            string head = HeadText(path, 65536);
            foreach (var line in Lines(head))
            {
                var c = content(Json.ParseAny(line));
                if (c == null) continue;
                if (c is string) return (string)c;
                var list = c as IList;
                if (list == null) continue;
                foreach (var part in list)
                {
                    string t = JPath.Str(JPath.Get(part, "text"));
                    if (!string.IsNullOrEmpty(t)) return t;
                }
            }
            return null;
        }

        private static string HeadText(string path, int maxBytes)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var buf = new byte[Math.Min(maxBytes, fs.Length)];
                    int read = fs.Read(buf, 0, buf.Length);
                    return Encoding.UTF8.GetString(buf, 0, read);
                }
            }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }

        // ================================================================ Mistral Vibe
        /// <summary>
        /// Mistral Vibe keeps sessions in VIBE_HOME or ~/.vibe (logs/session/unified/<session-id>/listing-summary.json).
        /// Active sessions have a lock in logs/session/active/<session-id>.lock.json naming the running PID. Stale
        /// running status without a live lock degrades to idle. Transcripts (journal/, chunks/) and prompt previews
        /// are never read.
        /// </summary>
        private static IEnumerable<Found> Vibe(Probe p, Place pl)
        {
            string env = pl.Where == "Windows" ? Environment.GetEnvironmentVariable("VIBE_HOME") : null;
            string root = !string.IsNullOrEmpty(env) ? env : Path.Combine(pl.Home, ".vibe");
            string unifiedDir = Path.Combine(root, @"logs\session\unified");
            if (!Directory.Exists(unifiedDir)) return new Found[0];

            var liveLocks = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            string activeDir = Path.Combine(root, @"logs\session\active");
            if (Directory.Exists(activeDir))
            {
                foreach (var lockFi in Probe.SafeFiles(activeDir, "*.lock.json"))
                {
                    string name = lockFi.Name;
                    if (!name.EndsWith(".lock.json", StringComparison.OrdinalIgnoreCase)) continue;
                    string sessionId = name.Substring(0, name.Length - ".lock.json".Length);
                    if (string.IsNullOrEmpty(sessionId)) continue;

                    var lockData = ReadJsonShared(lockFi.FullName, 4096);
                    uint pid = (uint)(JPath.Num(JPath.Get(lockData, "process_id")) ?? JPath.Num(JPath.Get(lockData, "pid")) ?? 0);
                    if (pid > 0 && IsLiveProcess(p, pl, pid))
                        liveLocks[sessionId] = pid;
                }
            }

            var list = new List<Found>();
            DateTime now = DateTime.Now;

            foreach (var sessionDir in Probe.SafeDirs(unifiedDir))
            {
                string sessionId = Path.GetFileName(sessionDir);
                if (string.IsNullOrEmpty(sessionId) || sessionId.StartsWith("child-", StringComparison.OrdinalIgnoreCase))
                    continue;

                bool hasLiveLock = liveLocks.ContainsKey(sessionId);

                string summaryPath = Path.Combine(sessionDir, "listing-summary.json");
                var fi = new FileInfo(summaryPath);
                if (!fi.Exists || fi.Length > 512 * 1024) continue;

                var raw = p != null
                    ? (VibeSummary)p.Cached("agent:vibe:" + fi.FullName, fi, () => ReadVibeSummary(fi))
                    : ReadVibeSummary(fi);

                if (raw == null || raw.IsSubagent) continue;

                DateTime updated = raw.UpdatedAt.HasValue ? raw.UpdatedAt.Value : fi.LastWriteTime;

                if (hasLiveLock)
                {
                    DateTime latest = SessionLatestWrite(sessionDir, updated);
                    string lockPath = Path.Combine(activeDir, sessionId + ".lock.json");
                    try
                    {
                        var lockFi = new FileInfo(lockPath);
                        if (lockFi.Exists && lockFi.LastWriteTime > latest) latest = lockFi.LastWriteTime;
                    }
                    catch (Exception) { /* The lock can vanish or be unreadable: the session's other file times still count. */ }

                    if (latest > updated) updated = latest;
                }

                if ((now - updated).TotalMinutes > RecentMinutes) continue;

                bool busy = hasLiveLock && raw.StatusType == "running";

                var f = new Found
                {
                    Agent = "Mistral Vibe",
                    Provider = "mistral",
                    File = fi.FullName,
                    Title = raw.Title,
                    Cwd = raw.Cwd,
                    Model = raw.Model,
                    Context = raw.Context,
                    Updated = updated,
                    Pending = busy,
                    Fresh = double.MaxValue
                };
                list.Add(f);
            }

            return list;
        }

        private sealed class VibeSummary
        {
            public bool IsSubagent;
            public string Title;
            public string Cwd;
            public string Model;
            public string StatusType;
            public DateTime? UpdatedAt;
            public int Context;
        }

        private static VibeSummary ReadVibeSummary(FileInfo fi)
        {
            var dict = ReadJsonShared(fi.FullName, 512 * 1024);
            if (dict == null) return null;

            var entry = JPath.Get(dict, "entry");
            if (entry == null) return null;

            string sessionId = JPath.Str(JPath.Get(entry, "session_id"));
            string parentSessionId = JPath.Str(JPath.Get(entry, "session.parentSessionId"))
                                  ?? JPath.Str(JPath.Get(entry, "metadata.parent_session_id"))
                                  ?? JPath.Str(JPath.Get(entry, "identity.parent_session_id"));
            string kind = JPath.Str(JPath.Get(entry, "identity.kind"));

            bool isSubagent = !string.IsNullOrEmpty(parentSessionId)
                || string.Equals(kind, "subagent", StringComparison.OrdinalIgnoreCase)
                || (sessionId != null && sessionId.StartsWith("child-", StringComparison.OrdinalIgnoreCase));

            if (isSubagent) return new VibeSummary { IsSubagent = true };

            string title = JPath.Str(JPath.Get(entry, "session.title"));
            string cwd = JPath.Str(JPath.Get(entry, "metadata.cwd"));
            string model = JPath.Str(JPath.Get(entry, "metadata.active_model"));
            string statusType = JPath.Str(JPath.Get(entry, "session.status.type"));
            DateTime? updated = Json.FromUnixMs(JPath.Num(JPath.Get(entry, "session.updatedAt")));

            int context = (int)(JPath.Num(JPath.Get(entry, "session.contextUsage.totalTokens"))
                ?? ((JPath.Num(JPath.Get(entry, "session.contextUsage.inputTokens")) ?? 0)
                  + (JPath.Num(JPath.Get(entry, "session.contextUsage.outputTokens")) ?? 0)));

            return new VibeSummary
            {
                IsSubagent = false,
                Title = string.IsNullOrEmpty(title) ? null : title,
                Cwd = cwd,
                Model = model,
                StatusType = statusType != null ? statusType.ToLowerInvariant() : null,
                UpdatedAt = updated,
                Context = context
            };
        }

        private static DateTime SessionLatestWrite(string sessionDir, DateTime current)
        {
            DateTime latest = current;
            foreach (var f in Probe.SafeFiles(sessionDir, "*"))
                if (f.LastWriteTime > latest) latest = f.LastWriteTime;
            foreach (var sub in Probe.SafeDirs(sessionDir))
                foreach (var f in Probe.SafeFiles(sub, "*"))
                    if (f.LastWriteTime > latest) latest = f.LastWriteTime;
            return latest;
        }

        private static bool IsLiveProcess(Probe p, Place pl, uint pid)
        {
            if (pid == 0) return false;
            if (pl.Where == "Windows")
                return p != null && p.Procs != null && p.Procs.ContainsKey(pid);

            // WSL: the distribution's /proc/<pid>. The root comes from the place, not from the home folder, whose depth
            // varies (/root, /home/<user>, /home/<team>/<user>).
            if (string.IsNullOrEmpty(pl.Root)) return false;
            try
            {
                return Directory.Exists(Path.Combine(pl.Root, "proc", pid.ToString(CultureInfo.InvariantCulture)));
            }
            catch (Exception) { return false; }
        }

        private static Dictionary<string, object> ReadJsonShared(string path, int maxBytes)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan))
                {
                    if (stream.Length > maxBytes) return null;
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string text = reader.ReadToEnd();
                        Json.BytesRead += text.Length;
                        return Json.Parse(text);
                    }
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }
}
