using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace AIMeter
{
    /// <summary>OpenCode session_v2 and the older session/message tables Kilo still uses.</summary>
    internal static class OpenCodeTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("OpenCode session_v2 records provider, model, context and busy state; Kilo's old tables still read", Sessions);
        }

        private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

        private static void Sessions()
        {
            // The reader follows XDG_DATA_HOME on Windows. Keep the fixture under the temporary home.
            string xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", null);
            try { Read(); }
            finally { Environment.SetEnvironmentVariable("XDG_DATA_HOME", xdg); }
        }

        private static void Read()
        {
            string home = Path.Combine(Settings.TestFolder, "opencode-home");
            long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            Func<int, long> ago = seconds => now - seconds * 1000L;

            string current = Path.Combine(home, @".local\share\opencode\opencode.db");
            using (var db = new HistoryDatabase(current))
            {
                db.Execute("CREATE TABLE session_v2 (id TEXT, title TEXT, directory TEXT, model TEXT, parent_id TEXT, time_archived INTEGER, time_updated INTEGER, time_busy INTEGER, time_idle INTEGER)");
                db.Execute("CREATE TABLE session_message (id TEXT, session_id TEXT, type TEXT, time_created INTEGER, data TEXT)");
                // Streaming: the assistant row has no time.completed, and the idle stamp is already newer than busy.
                db.Execute("INSERT INTO session_v2 VALUES (?,?,?,?,?,?,?,?,?)", "stream", "Still writing", @"C:\work",
                    "{\"id\":\"deepseek-v4-flash-free\",\"providerID\":\"orcarouter-proxy\"}", null, null, ago(10), ago(120), ago(5));
                db.Execute("INSERT INTO session_message VALUES (?,?,?,?,?)", "m-stream", "stream", "assistant", ago(8),
                    "{\"model\":{\"id\":\"deepseek-v4-flash-free\",\"providerID\":\"orcarouter-proxy\"},\"time\":{\"created\":1},\"tokens\":{\"input\":1000,\"output\":200,\"cache\":{\"read\":300,\"write\":0}}}");
                // User row only: the idle stamp is already newer than busy, so pending comes from the trailing user row.
                db.Execute("INSERT INTO session_v2 VALUES (?,?,?,?,?,?,?,?,?)", "busy", "Count the proxy", @"C:\proxy",
                    "{\"id\":\"deepseek-v4-flash-free\",\"providerID\":\"orcarouter-proxy\"}", null, null, ago(60), ago(600), ago(30));
                db.Execute("INSERT INTO session_message VALUES (?,?,?,?,?)", "m-busy-a", "busy", "assistant", ago(90),
                    "{\"model\":{\"id\":\"old-model\",\"providerID\":\"opencode\"},\"time\":{\"created\":1,\"completed\":2},\"tokens\":{\"input\":1200,\"output\":0,\"cache\":{\"read\":300,\"write\":0}}}");
                db.Execute("INSERT INTO session_message VALUES (?,?,?,?,?)", "m-busy-u", "busy", "user", ago(40),
                    "{\"time\":{\"created\":1}}");
                db.Execute("INSERT INTO session_message VALUES (?,?,?,?,?)", "m-busy-idle", "busy", "idle", ago(80),
                    "{\"time\":{\"created\":1,\"completed\":2}}");
                // Stamps only: the last assistant row is finished, and no idle row has been appended yet.
                db.Execute("INSERT INTO session_v2 VALUES (?,?,?,?,?,?,?,?,?)", "stamps", "Still marked busy", @"C:\stamps",
                    "{\"id\":\"should-not-show\",\"providerID\":\"opencode\"}", null, null, ago(40), ago(20), ago(200));
                db.Execute("INSERT INTO session_message VALUES (?,?,?,?,?)", "m-stamps", "stamps", "assistant", ago(25),
                    "{\"model\":{\"id\":\"kimi-k2\",\"providerID\":\"orcarouter-proxy\"},\"time\":{\"created\":1,\"completed\":2},\"tokens\":{\"input\":800,\"output\":50,\"cache\":{\"read\":50,\"write\":0}}}");
                // Idle: an idle row follows a completed reply, whose model and tokens are the ones shown.
                db.Execute("INSERT INTO session_v2 VALUES (?,?,?,?,?,?,?,?,?)", "idle", "Review the card", @"C:\card",
                    "{\"id\":\"other\",\"providerID\":\"opencode\"}", null, null, ago(300), ago(400), ago(290));
                db.Execute("INSERT INTO session_message VALUES (?,?,?,?,?)", "m-idle-a", "idle", "assistant", ago(310),
                    "{\"model\":{\"id\":\"qwen3.8:27b\",\"providerID\":\"ollama\"},\"time\":{\"created\":1,\"completed\":2},\"tokens\":{\"input\":2000,\"output\":200,\"cache\":{\"read\":0,\"write\":0}}}");
                db.Execute("INSERT INTO session_message VALUES (?,?,?,?,?)", "m-idle-i", "idle", "idle", ago(295),
                    "{\"time\":{\"created\":1,\"completed\":2}}");
                // Left out: a child, an archived session, and one older than 30 minutes.
                db.Execute("INSERT INTO session_v2 VALUES (?,?,?,?,?,?,?,?,?)", "child", "Subagent", null,
                    "{\"id\":\"x\",\"providerID\":\"ollama\"}", "idle", null, ago(10), ago(10), null);
                db.Execute("INSERT INTO session_v2 VALUES (?,?,?,?,?,?,?,?,?)", "archived", "Archived", null,
                    "{\"id\":\"x\",\"providerID\":\"ollama\"}", null, ago(10), ago(10), ago(10), ago(9));
                db.Execute("INSERT INTO session_v2 VALUES (?,?,?,?,?,?,?,?,?)", "old", "Yesterday", null,
                    "{\"id\":\"x\",\"providerID\":\"ollama\"}", null, null, ago(7200), ago(7200), ago(7200));
            }

            string legacy = Path.Combine(home, @".local\share\kilo\kilo.db");
            using (var db = new HistoryDatabase(legacy))
            {
                db.Execute("CREATE TABLE session (id TEXT, title TEXT, directory TEXT, model TEXT, parent_id TEXT, time_archived INTEGER, time_updated INTEGER)");
                db.Execute("CREATE TABLE message (session_id TEXT, data TEXT, time_created INTEGER)");
                db.Execute("INSERT INTO session VALUES (?,?,?,?,?,?,?)", "kilo", "Port the reader", @"C:\kilo",
                    "{\"id\":\"session-model\"}", null, null, ago(120));
                db.Execute("INSERT INTO message VALUES (?,?,?)", "kilo",
                    "{\"role\":\"assistant\",\"modelID\":\"moonshotai/kimi-k2\",\"providerID\":\"openrouter\",\"time\":{\"created\":1,\"completed\":2},\"tokens\":{\"input\":500,\"output\":20,\"cache\":{\"read\":0,\"write\":0}}}",
                    ago(120));
            }

            var sessions = new CodingAgents(Settings.Current).ScanHome(new Probe(Settings.Current), home);
            var openCode = sessions.Where(s => s.Kind == "OpenCode").ToList();
            Assert(openCode.Count == 4, "Expected four recent top-level OpenCode sessions, found " + openCode.Count + ".");
            var streaming = openCode[0];
            Assert(streaming.Title == "Still writing" && streaming.Model == "deepseek-v4-flash-free" && streaming.Provider == "orcarouter-proxy" && streaming.Status == "busy",
                "A reply without time.completed was not read as busy: " + streaming.Title + " " + streaming.Status + " " + streaming.Model);
            Assert(streaming.Note == L.F("{0} tokens in context", Ui.Tokens(1500)), "Streaming context was " + streaming.Note);
            var stamps = openCode[1];
            Assert(stamps.Title == "Still marked busy" && stamps.Model == "kimi-k2" && stamps.Provider == "orcarouter-proxy" && stamps.Status == "busy",
                "time_busy newer than time_idle did not keep a finished reply busy: " + stamps.Title + " " + stamps.Status + " " + stamps.Model);
            Assert(stamps.Note == L.F("{0} tokens in context", Ui.Tokens(900)), "Stamp-only context was " + stamps.Note);
            var busy = openCode[2];
            Assert(busy.Title == "Count the proxy" && busy.Model == "deepseek-v4-flash-free" && busy.Provider == "orcarouter-proxy" && busy.Status == "busy",
                "A trailing user row did not restore the session model: " + busy.Title + " " + busy.Status + " " + busy.Model);
            Assert(busy.Note == L.F("{0} tokens in context", Ui.Tokens(1500)), "Busy context was not the previous reply: " + busy.Note);
            var idle = openCode[3];
            Assert(idle.Title == "Review the card" && idle.Model == "qwen3.8:27b" && idle.Provider == "ollama" && idle.Status == "idle",
                "The finished OpenCode session was not read from the assistant row.");
            Assert(idle.Note == L.F("{0} tokens in context", Ui.Tokens(2200)), "Idle context was " + idle.Note);

            var kilo = sessions.Where(s => s.Kind == "Kilo").ToList();
            Assert(kilo.Count == 1 && kilo[0].Title == "Port the reader" && kilo[0].Model == "moonshotai/kimi-k2" && kilo[0].Provider == "openrouter" && kilo[0].Status == "idle",
                "Kilo's session/message tables were not read.");
            Assert(kilo[0].Note == L.F("{0} tokens in context", Ui.Tokens(520)), "Kilo context was " + kilo[0].Note);

            // The test build points Settings.Folder at the temporary test folder. These files sort last so they win, then they are removed.
            string folder = Definitions.UserFolder;
            Directory.CreateDirectory(folder);
            string routerFile = Path.Combine(folder, "zzz-opencode-openrouter.json");
            string orcaFile = Path.Combine(folder, "zzz-opencode-orcarouter.json");
            File.WriteAllText(routerFile, "{ \"id\": \"openrouter\", \"name\": \"OpenRouter\", \"auth\": { \"type\": \"key\", \"ids\": [\"openrouter\"] } }");
            File.WriteAllText(orcaFile, "{ \"id\": \"orcarouter\", \"name\": \"OrcaRouter\", \"auth\": { \"type\": \"key\", \"ids\": [\"orcarouter\", \"orcarouter-proxy\"] } }");
            Definitions.Reload();
            try
            {
                var local = new ProviderState { Id = "local", Sessions = openCode.Concat(kilo).ToList() };
                var router = new ProviderState { Id = "openrouter" };
                var orca = new ProviderState { Id = "orcarouter" };
                var snap = new Snapshot();
                snap.Providers.Add(local);
                snap.Providers.Add(router);
                snap.Providers.Add(orca);
                Collector.PlaceAgentSessions(snap);
                Assert(router.Sessions.Count == 1 && router.Sessions[0].Kind == "Kilo" && router.Running, "The OpenRouter session did not move to its card.");
                Assert(orca.Sessions.Count == 3 && orca.Sessions.All(s => s.Provider == "orcarouter-proxy") && orca.Running, "OrcaRouter proxy sessions did not move to the OrcaRouter card.");
                Assert(local.Sessions.Count == 1 && local.Sessions[0].Provider == "ollama", "A session whose provider has no card was moved.");
            }
            finally
            {
                File.Delete(routerFile);
                File.Delete(orcaFile);
                Definitions.Reload();
            }
        }
    }
}
