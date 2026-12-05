using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace AIMeter
{
    /// <summary>
    /// Mistral Vibe: sessions read from listing-summary.json in VIBE_HOME or ~/.vibe, active locks in
    /// logs/session/active, WSL /proc checking, subagent exclusion, privacy protection for prompt preview,
    /// and moving sessions with Provider="mistral" to the Mistral Vibe card.
    /// </summary>
    internal static class VibeTests
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        internal static void Register(Action<string, Action> test)
        {
            test("Mistral Vibe sessions come from listing-summary.json: recent ones only, old mass-bumped mtimes rejected", RecentAndOld);
            test("Mistral Vibe idle session shows idle status, model, context and cwd", IdleSession);
            test("Mistral Vibe running session with live lock is busy, and advances updatedAt during long turn", RunningWithLiveLock);
            test("Mistral Vibe running status degrades to idle without a lock or when the process ended", StaleRunning);
            test("Mistral Vibe session with null title falls back to Untitled session", NullTitle);
            test("Mistral Vibe child sessions and subagents are ignored", ChildSession);
            test("Mistral Vibe prompt preview is never surfaced or displayed", PreviewNeverSurfaced);
            test("VIBE_HOME environment variable overrides the default ~/.vibe directory", VibeHome);
            test("Mistral Vibe sessions in WSL check /proc for running process and report provider", WslSessions);
            test("Mistral Vibe sessions move to the Mistral Vibe card via PlaceAgentSessions", CardPlacement);
            test("Mistral Vibe failed sessions with huge HTML error messages are bounded and never displayed", OversizedFailedSession);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static double ToUnixMs(DateTime dt)
        {
            return (dt.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        private static string MakeSummary(string sessionId, string title, string preview, string statusType, string statusMessage, double? updatedAtMs, string model, string cwd, string parentSessionId, string kind, int totalTokens)
        {
            var sb = new StringBuilder();
            sb.Append("{\"summary_version\":1,\"entry\":{");
            sb.Append("\"session_id\":\"").Append(sessionId).Append("\",");
            sb.Append("\"key\":\"key-").Append(sessionId).Append("\",");
            sb.Append("\"session\":{");
            sb.Append("\"id\":\"").Append(sessionId).Append("\",");
            sb.Append("\"rootSessionId\":").Append(parentSessionId != null ? "\"root-1\"" : "null").Append(",");
            sb.Append("\"parentSessionId\":").Append(parentSessionId != null ? ("\"" + parentSessionId + "\"") : "null").Append(",");
            sb.Append("\"title\":").Append(title != null ? ("\"" + title + "\"") : "null").Append(",");
            sb.Append("\"titleSource\":\"user\",");
            sb.Append("\"preview\":\"").Append(preview != null ? preview : "").Append("\",");
            sb.Append("\"status\":{\"type\":\"").Append(statusType).Append("\"");
            if (statusMessage != null) sb.Append(",\"message\":\"").Append(statusMessage).Append("\"");
            sb.Append("},");
            sb.Append("\"createdAt\":1700000000000,");
            sb.Append("\"updatedAt\":").Append(updatedAtMs.HasValue ? updatedAtMs.Value.ToString("F0", CultureInfo.InvariantCulture) : "null").Append(",");
            sb.Append("\"tokenUsage\":{},");
            sb.Append("\"contextUsage\":{\"inputTokens\":").Append(totalTokens).Append(",\"outputTokens\":0,\"totalTokens\":").Append(totalTokens).Append(",\"cachedInputTokens\":0}");
            sb.Append("},");
            sb.Append("\"metadata\":{");
            sb.Append("\"cwd\":").Append(cwd != null ? ("\"" + cwd.Replace("\\", "\\\\") + "\"") : "\"C:\\\\repo\"").Append(",");
            sb.Append("\"active_model\":").Append(model != null ? ("\"" + model + "\"") : "null").Append(",");
            sb.Append("\"agent_name\":\"accept-edits\",");
            sb.Append("\"parent_session_id\":").Append(parentSessionId != null ? ("\"" + parentSessionId + "\"") : "null");
            sb.Append("},");
            sb.Append("\"identity\":{");
            sb.Append("\"kind\":\"").Append(kind != null ? kind : "root").Append("\",");
            sb.Append("\"session_id\":\"").Append(sessionId).Append("\",");
            sb.Append("\"parent_session_id\":").Append(parentSessionId != null ? ("\"" + parentSessionId + "\"") : "null");
            sb.Append("}}}");
            return sb.ToString();
        }

        private static string MakeLock(string sessionId, uint pid)
        {
            return "{\"acquired_at\":1700000000000,\"lease_version\":1,\"process_id\":" + pid.ToString(CultureInfo.InvariantCulture) + ",\"session_id\":\"" + sessionId + "\"}";
        }

        private static string Home(params string[] files)
        {
            string home = Path.Combine(Settings.Folder, "vibe-home-" + Guid.NewGuid().ToString("N"));
            for (int i = 0; i + 1 < files.Length; i += 2)
            {
                string path = Path.Combine(home, files[i]);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, files[i + 1], Encoding.UTF8);
            }
            return home;
        }

        private static void RecentAndOld()
        {
            double recentMs = ToUnixMs(DateTime.Now.AddMinutes(-10));
            double oldMs = ToUnixMs(DateTime.Now.AddMinutes(-45));

            string home = Home(
                @".vibe\logs\session\unified\sess-recent\listing-summary.json",
                MakeSummary("sess-recent", "Recent task", null, "idle", null, recentMs, "mistral-large-latest", @"C:\work", null, "root", 1000),
                @".vibe\logs\session\unified\sess-old\listing-summary.json",
                MakeSummary("sess-old", "Old task", null, "idle", null, oldMs, "mistral-large-latest", @"C:\work", null, "root", 1000)
            );

            // Simulate mass-bumped file timestamp on disk for the old session: LastWriteTime is current, but session.updatedAt is old.
            string oldFile = Path.Combine(home, @".vibe\logs\session\unified\sess-old\listing-summary.json");
            File.SetLastWriteTime(oldFile, DateTime.Now);

            var sessions = new CodingAgents(Settings.Current).ScanHome(new Probe(Settings.Current), home)
                .Where(x => x.Kind == "Mistral Vibe").ToList();

            Assert(sessions.Count == 1, "Expected only 1 recent session, found: " + sessions.Count);
            Assert(sessions[0].Title == "Recent task", "The recent session title was not read.");
            Assert(sessions[0].Provider == "mistral", "Provider should be 'mistral'.");
            Assert(Math.Abs((DateTime.Now - sessions[0].Updated).TotalMinutes - 10) < 2, "Session updatedAt was not read accurately.");
        }

        private static void IdleSession()
        {
            double ms = ToUnixMs(DateTime.Now.AddMinutes(-5));
            string home = Home(
                @".vibe\logs\session\unified\sess-idle\listing-summary.json",
                MakeSummary("sess-idle", "Implement feature", null, "idle", null, ms, "mistral-large-latest", @"C:\myproject", null, "root", 15400)
            );

            var sessions = new CodingAgents(Settings.Current).ScanHome(new Probe(Settings.Current), home)
                .Where(x => x.Kind == "Mistral Vibe").ToList();

            Assert(sessions.Count == 1, "Expected 1 idle session.");
            var s = sessions[0];
            Assert(s.Status == "idle", "Status should be 'idle', got: " + s.Status);
            Assert(s.Title == "Implement feature", "Title was misread.");
            Assert(s.Model == "mistral-large-latest", "Model was misread.");
            Assert(s.Provider == "mistral", "Provider should be 'mistral'.");
            Assert(s.Note != null && s.Note.Contains("15K tokens in context"), "Context tokens note was misread: " + s.Note);
        }

        private static void RunningWithLiveLock()
        {
            double ms = ToUnixMs(DateTime.Now.AddMinutes(-5));
            string home = Home(
                @".vibe\logs\session\unified\sess-live\listing-summary.json",
                MakeSummary("sess-live", "Active computation", null, "running", null, ms, "mistral-medium-latest", @"C:\work", null, "root", 8000),
                @".vibe\logs\session\active\sess-live.lock.json",
                MakeLock("sess-live", 7711)
            );

            var probe = new Probe(Settings.Current);
            probe.Procs[(uint)7711] = "vibe-acp.exe";

            var sessions = new CodingAgents(Settings.Current).ScanHome(probe, home)
                .Where(x => x.Kind == "Mistral Vibe").ToList();

            Assert(sessions.Count == 1, "Expected 1 live session.");
            Assert(sessions[0].Status == "busy", "Status should be 'busy' with live lock.");

            // Also verify long-running turn where updatedAt in listing-summary.json is old (e.g. 50 min ago)
            // but a file was written recently during the active turn.
            double oldStartMs = ToUnixMs(DateTime.Now.AddMinutes(-50));
            string homeLong = Home(
                @".vibe\logs\session\unified\sess-long\listing-summary.json",
                MakeSummary("sess-long", "Long running turn", null, "running", null, oldStartMs, "mistral-medium-latest", @"C:\work", null, "root", 8000),
                @".vibe\logs\session\active\sess-long.lock.json",
                MakeLock("sess-long", 7711),
                @".vibe\logs\session\unified\sess-long\CURRENT",
                "step 4"
            );

            string currentFile = Path.Combine(homeLong, @".vibe\logs\session\unified\sess-long\CURRENT");
            File.SetLastWriteTime(currentFile, DateTime.Now.AddMinutes(-2));

            var sessionsLong = new CodingAgents(Settings.Current).ScanHome(probe, homeLong)
                .Where(x => x.Kind == "Mistral Vibe").ToList();

            Assert(sessionsLong.Count == 1, "Long turn session with live lock was dropped as old.");
            Assert(sessionsLong[0].Status == "busy", "Long turn session should be busy.");
            Assert((DateTime.Now - sessionsLong[0].Updated).TotalMinutes < 5, "Session updated time did not advance with recent file write.");
        }

        private static void StaleRunning()
        {
            double ms = ToUnixMs(DateTime.Now.AddMinutes(-10));
            // 1: running status without any lock file.
            // 2: running status with a lock file naming a dead PID (not in probe.Procs).
            string home = Home(
                @".vibe\logs\session\unified\sess-nolock\listing-summary.json",
                MakeSummary("sess-nolock", "Orphaned turn", null, "running", null, ms, "mistral-large-latest", @"C:\work", null, "root", 2000),
                @".vibe\logs\session\unified\sess-deadpid\listing-summary.json",
                MakeSummary("sess-deadpid", "Crashed process", null, "running", null, ms, "mistral-large-latest", @"C:\work", null, "root", 2000),
                @".vibe\logs\session\active\sess-deadpid.lock.json",
                MakeLock("sess-deadpid", 8899)
            );

            var probe = new Probe(Settings.Current);
            // Notice: probe.Procs does NOT contain 8899.

            var sessions = new CodingAgents(Settings.Current).ScanHome(probe, home)
                .Where(x => x.Kind == "Mistral Vibe").ToList();

            Assert(sessions.Count == 2, "Expected 2 sessions.");
            Assert(sessions[0].Status == "idle" && sessions[1].Status == "idle",
                "Stale running sessions without live process did not degrade to idle.");
        }

        private static void NullTitle()
        {
            double ms = ToUnixMs(DateTime.Now.AddMinutes(-5));
            string home = Home(
                @".vibe\logs\session\unified\sess-notitle\listing-summary.json",
                MakeSummary("sess-notitle", null, "private user prompt text", "idle", null, ms, "mistral-large-latest", @"C:\work", null, "root", 3000)
            );

            var sessions = new CodingAgents(Settings.Current).ScanHome(new Probe(Settings.Current), home)
                .Where(x => x.Kind == "Mistral Vibe").ToList();

            Assert(sessions.Count == 1, "Expected 1 session.");
            Assert(sessions[0].Title == L.T("Untitled session"), "Null title did not fall back to 'Untitled session', got: " + sessions[0].Title);
        }

        private static void ChildSession()
        {
            double ms = ToUnixMs(DateTime.Now.AddMinutes(-5));
            string home = Home(
                @".vibe\logs\session\unified\sess-root\listing-summary.json",
                MakeSummary("sess-root", "Top level root session", null, "idle", null, ms, "mistral-large-latest", @"C:\work", null, "root", 5000),
                @".vibe\logs\session\unified\child-subagent1\listing-summary.json",
                MakeSummary("child-subagent1", "Subagent child 1", null, "idle", null, ms, "mistral-large-latest", @"C:\work", "sess-root", "subagent", 2000),
                @".vibe\logs\session\unified\sess-subagent2\listing-summary.json",
                MakeSummary("sess-subagent2", "Subagent child 2", null, "idle", null, ms, "mistral-large-latest", @"C:\work", "sess-root", "subagent", 2000)
            );

            var sessions = new CodingAgents(Settings.Current).ScanHome(new Probe(Settings.Current), home)
                .Where(x => x.Kind == "Mistral Vibe").ToList();

            Assert(sessions.Count == 1, "Child sessions were not filtered out: " + sessions.Count);
            Assert(sessions[0].Title == "Top level root session", "The remaining session should be the root session.");
        }

        private static void PreviewNeverSurfaced()
        {
            double ms = ToUnixMs(DateTime.Now.AddMinutes(-5));
            const string Secret = "SUPER_SECRET_PROMPT_CONTENT_NEVER_LEAK";

            string home = Home(
                @".vibe\logs\session\unified\sess-preview\listing-summary.json",
                MakeSummary("sess-preview", null, Secret, "idle", null, ms, "mistral-large-latest", @"C:\work", null, "root", 4000)
            );

            var sessions = new CodingAgents(Settings.Current).ScanHome(new Probe(Settings.Current), home)
                .Where(x => x.Kind == "Mistral Vibe").ToList();

            Assert(sessions.Count == 1, "Expected 1 session.");
            var s = sessions[0];
            Assert(!s.Title.Contains(Secret), "Title contains secret preview content: " + s.Title);
            Assert(s.Note == null || !s.Note.Contains(Secret), "Note contains secret preview content.");
            Assert(s.Model == null || !s.Model.Contains(Secret), "Model contains secret preview content.");
            Assert(!s.Kind.Contains(Secret), "Kind contains secret preview content.");
        }

        private static void VibeHome()
        {
            string customRoot = Path.Combine(Settings.Folder, "custom-vibe-dir-" + Guid.NewGuid().ToString("N"));
            string dummyHome = Path.Combine(Settings.Folder, "dummy-home-dir-" + Guid.NewGuid().ToString("N"));

            string summaryPath = Path.Combine(customRoot, @"logs\session\unified\sess-custom\listing-summary.json");
            Directory.CreateDirectory(Path.GetDirectoryName(summaryPath));
            File.WriteAllText(summaryPath, MakeSummary("sess-custom", "Custom Vibe Home Session", null, "idle", null, ToUnixMs(DateTime.Now.AddMinutes(-5)), "mistral-large-latest", @"C:\work", null, "root", 1200), Encoding.UTF8);

            string origEnv = Environment.GetEnvironmentVariable("VIBE_HOME");
            Environment.SetEnvironmentVariable("VIBE_HOME", customRoot);
            try
            {
                var sessions = new CodingAgents(Settings.Current).ScanHome(new Probe(Settings.Current), dummyHome)
                    .Where(x => x.Kind == "Mistral Vibe").ToList();

                Assert(sessions.Count == 1, "VIBE_HOME custom directory was not used.");
                Assert(sessions[0].Title == "Custom Vibe Home Session", "Session from VIBE_HOME was not read.");
            }
            finally
            {
                Environment.SetEnvironmentVariable("VIBE_HOME", origEnv);
            }
        }

        private static void WslSessions()
        {
            // Synthetic WSL distribution directory:
            // <distroRoot>\home\<user>\.vibe\...
            // <distroRoot>\proc\<pid>
            string distroRoot = Path.Combine(Settings.Folder, "wsl-distro-" + Guid.NewGuid().ToString("N"));
            // A home two levels below /home: the distribution's root must not be guessed from the home's depth.
            string wslHome = Path.Combine(distroRoot, @"home\team\linuxuser");
            double ms = ToUnixMs(DateTime.Now.AddMinutes(-5));

            string summaryPath = Path.Combine(wslHome, @".vibe\logs\session\unified\sess-wsl\listing-summary.json");
            string lockPath = Path.Combine(wslHome, @".vibe\logs\session\active\sess-wsl.lock.json");
            Directory.CreateDirectory(Path.GetDirectoryName(summaryPath));
            Directory.CreateDirectory(Path.GetDirectoryName(lockPath));

            File.WriteAllText(summaryPath, MakeSummary("sess-wsl", "WSL Vibe task", null, "running", null, ms, "zai-glm-5-3", "/home/linuxuser/repo", null, "root", 6000), Encoding.UTF8);
            File.WriteAllText(lockPath, MakeLock("sess-wsl", 31415), Encoding.UTF8);

            // Create fake /proc/31415
            string procDir = Path.Combine(distroRoot, @"proc\31415");
            Directory.CreateDirectory(procDir);

            var probe = new Probe(Settings.Current);

            // Invoke private Vibe(p, pl) with Place { Home = wslHome, Where = "WSL" }
            var placeType = typeof(CodingAgents).GetNestedType("Place", Any);
            var pl = Activator.CreateInstance(placeType);
            placeType.GetField("Home", Any).SetValue(pl, wslHome);
            placeType.GetField("Where", Any).SetValue(pl, "WSL");
            placeType.GetField("Root", Any).SetValue(pl, distroRoot);

            var vibeMethod = typeof(CodingAgents).GetMethod("Vibe", Any);
            var foundEnumerable = (IEnumerable)vibeMethod.Invoke(null, new object[] { probe, pl });
            var foundList = new List<object>();
            foreach (var item in foundEnumerable) foundList.Add(item);

            Assert(foundList.Count == 1, "Expected 1 found session in WSL.");
            var found = foundList[0];
            var foundType = found.GetType();

            string agent = (string)foundType.GetField("Agent", Any).GetValue(found);
            string provider = (string)foundType.GetField("Provider", Any).GetValue(found);
            bool pending = (bool)foundType.GetField("Pending", Any).GetValue(found);

            Assert(agent == "Mistral Vibe", "Agent name in WSL should be Mistral Vibe.");
            Assert(provider == "mistral", "Provider in WSL should be 'mistral'.");
            Assert(pending, "Process 31415 exists in /proc, so Pending should be true.");

            // Remove /proc/31415 to simulate process termination:
            Directory.Delete(procDir);
            foundEnumerable = (IEnumerable)vibeMethod.Invoke(null, new object[] { probe, pl });
            foundList.Clear();
            foreach (var item in foundEnumerable) foundList.Add(item);
            Assert(foundList.Count == 1, "Session should still be found.");
            pending = (bool)foundType.GetField("Pending", Any).GetValue(foundList[0]);
            Assert(!pending, "Process was removed from /proc, so Pending should be false (idle).");
        }

        private static void CardPlacement()
        {
            string repository = Environment.GetEnvironmentVariable("AIMETER_REPOSITORY") ?? Environment.CurrentDirectory;
            string own = Path.Combine(Definitions.UserFolder, "mistral-vibe.json");
            Directory.CreateDirectory(Definitions.UserFolder);
            File.Copy(Path.Combine(repository, @"providers\mistral-vibe.json"), own, true);
            var cached = typeof(Definitions).GetField("all", Any);
            cached.SetValue(null, null);

            try
            {
                var session = new Session
                {
                    Kind = "Mistral Vibe",
                    Title = "Refactor components",
                    Model = "mistral-large-latest",
                    Provider = "mistral",
                    Status = "busy",
                    Updated = DateTime.Now
                };

                var local = new ProviderState { Id = "local", Sessions = new List<Session> { session } };
                var vibeCard = new ProviderState { Id = "mistral-vibe" };
                var snap = new Snapshot();
                snap.Providers.Add(local);
                snap.Providers.Add(vibeCard);

                Collector.PlaceAgentSessions(snap);

                Assert(vibeCard.Sessions.Count == 1, "Session was not moved to mistral-vibe card.");
                Assert(vibeCard.Running, "mistral-vibe card Running should be set to true.");
                Assert(local.Sessions.Count == 0, "Session should be removed from local card.");
                Assert(vibeCard.Sessions[0].Title == "Refactor components", "Session title was preserved.");
            }
            finally
            {
                File.Delete(own);
                cached.SetValue(null, null);
            }
        }

        private static void OversizedFailedSession()
        {
            double ms = ToUnixMs(DateTime.Now.AddMinutes(-5));

            // Huge HTML error message in status.message (20 KB)
            var hugeHtml = new StringBuilder();
            hugeHtml.Append("<html><body><h1>502 Bad Gateway</h1><p>");
            for (int i = 0; i < 200; i++) hugeHtml.Append("Cloudflare gateway error payload line ").Append(i).Append(". ");
            hugeHtml.Append("</p></body></html>");

            string home = Home(
                @".vibe\logs\session\unified\sess-failed\listing-summary.json",
                MakeSummary("sess-failed", "Failed build", null, "failed", hugeHtml.ToString(), ms, "mistral-large-latest", @"C:\work", null, "root", 1000)
            );

            var sessions = new CodingAgents(Settings.Current).ScanHome(new Probe(Settings.Current), home)
                .Where(x => x.Kind == "Mistral Vibe").ToList();

            Assert(sessions.Count == 1, "Failed session should be parsed if under size limit.");
            var s = sessions[0];
            Assert(s.Status == "idle", "Failed session should have status 'idle'.");
            Assert(!s.Title.Contains("Cloudflare"), "Title must not display error HTML.");
            Assert(s.Note == null || !s.Note.Contains("Cloudflare"), "Note must not display error HTML.");

            // Exceeding 512 KB limit should be safely skipped without errors:
            string largeSummaryPath = Path.Combine(home, @".vibe\logs\session\unified\sess-huge\listing-summary.json");
            Directory.CreateDirectory(Path.GetDirectoryName(largeSummaryPath));
            using (var fs = new FileStream(largeSummaryPath, FileMode.Create, FileAccess.Write))
            {
                var filler = new byte[600 * 1024];
                fs.Write(filler, 0, filler.Length);
            }

            sessions = new CodingAgents(Settings.Current).ScanHome(new Probe(Settings.Current), home)
                .Where(x => x.Kind == "Mistral Vibe").ToList();

            Assert(sessions.Count == 1, "Oversized file > 512KB should be skipped.");
        }
    }
}
