using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace AIMeter
{
    /// <summary>
    /// What a typical Windows 11 PC has: coding agents installed by their own installers or npm, Docker Desktop's WSL
    /// distribution, and services that fail. AI Meter must find the agents and say what it could not do.
    /// </summary>
    internal static class WindowsInstallTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("Claude Code, Codex and Antigravity CLI are found where their installers and npm put them", AgentPrograms);
            test("Antigravity CLI's sign-in is read from Credential Manager, where the CLI keeps it on Windows", AntigravityCredential);
            test("Docker Desktop's distribution is never chosen as the WSL distribution", DockerDistribution);
            test("Codex without its program says so on its card", CodexWithoutProgram);
            test("A service that fails every cycle keeps its card with a notice and is logged once", FailingService);
            test("The Claude plan's API credits follow the plan, renew on their day and sum the cost report", ClaudeApiCredits);
            test("A changed Claude plan is picked up from the sign-in and kept while the file names none", ClaudePlanChange);
        }

        private static void ClaudePlanChange()
        {
            string creds = Path.Combine(Settings.Folder, "claude-plan-test.json");
            Directory.CreateDirectory(Settings.Folder);
            var settings = new Settings();
            var probe = new Probe(settings);
            var provider = new ClaudeProvider(settings);

            File.WriteAllText(creds, "{\"claudeAiOauth\":{\"subscriptionType\":\"pro\"}}");
            Assert(provider.RefreshPlan(probe, creds) == "pro", "The plan was not read from the sign-in.");
            File.WriteAllText(creds, "{\"claudeAiOauth\":{\"subscriptionType\":\"max\"}}");
            // Both plans have the same length, and two quick writes can share a modification time.
            File.SetLastWriteTimeUtc(creds, DateTime.UtcNow.AddMinutes(1));
            using (new FileStream(creds, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert(provider.RefreshPlan(probe, creds) == "pro", "A locked sign-in cleared the last known plan.");
            Assert(provider.RefreshPlan(probe, creds) == "max", "An upgraded plan was not picked up once the sign-in could be read.");
            File.WriteAllText(creds, "{}");
            Assert(provider.RefreshPlan(probe, creds) == "max", "A sign-in without a plan cleared the last known one.");
            Assert(new ClaudeProvider(settings).RefreshPlan(new Probe(settings), creds) == "max", "The upgraded plan was not saved.");
            File.Delete(creds);
            Assert(provider.RefreshPlan(probe, creds) == "max", "A missing sign-in cleared the last known plan.");
        }

        private static void ClaudeApiCredits()
        {
            double amount;
            int day;
            Assert(ClaudeProvider.ApiCreditSettings("|5", "max", out amount, out day) && amount == 100 && day == 5, "Max did not default to $100.");
            Assert(ClaudeProvider.ApiCreditSettings("|5", "ultra", out amount, out day) && amount == 200, "Ultra did not default to $200.");
            Assert(!ClaudeProvider.ApiCreditSettings("|5", "team", out amount, out day), "A Team plan's credit was guessed instead of entered.");
            Assert(ClaudeProvider.ApiCreditSettings("260|12", "team", out amount, out day) && amount == 260 && day == 12, "An entered amount was not used.");
            foreach (var invalid in new[] { null, "", "100|", "100|0", "100|32", "-5|3", "Infinity|3", "abc|3" })
                Assert(!ClaudeProvider.ApiCreditSettings(invalid, "max", out amount, out day), "An invalid setting was accepted: " + (invalid ?? "null"));

            Assert(ClaudeProvider.CycleStart(new DateTime(2026, 11, 3), 5) == new DateTime(2026, 10, 5), "Before the renewal day the cycle began last month.");
            Assert(ClaudeProvider.CycleStart(new DateTime(2026, 11, 5, 9, 0, 0), 5) == new DateTime(2026, 11, 5), "On the renewal day a new cycle began.");
            Assert(ClaudeProvider.CycleStart(new DateTime(2026, 2, 28), 31) == new DateTime(2026, 2, 28), "A renewal day beyond a short month did not move to its last day.");
            Assert(ClaudeProvider.CycleStart(new DateTime(2026, 3, 30), 31) == new DateTime(2026, 2, 28), "The cycle after a short month did not start on its last day.");
            Assert(ClaudeProvider.CycleStart(new DateTime(2026, 1, 2), 15) == new DateTime(2025, 12, 15), "The cycle did not cross the year.");

            var report = Json.Parse("{\"data\":[{\"starting_at\":\"2026-11-01T00:00:00Z\",\"results\":[{\"amount\":\"123.45\",\"currency\":\"USD\"},{\"amount\":\"10\",\"currency\":\"USD\"}]},"
                + "{\"starting_at\":\"2026-11-02T00:00:00Z\",\"results\":[]},{\"starting_at\":\"2026-11-03T00:00:00Z\",\"results\":[{\"amount\":\"900\",\"currency\":\"EUR\"}]}],\"has_more\":false,\"next_page\":null}");
            Assert(ClaudeProvider.CostCents(report) == 133.45, "Cost report amounts in cents were not summed, or another currency was counted.");
            Assert(ClaudeProvider.CostCents(Json.Parse("{\"error\":{\"type\":\"permission_error\"}}")) == null, "An error answer was read as no spending.");
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static string Touch(string root, string relativePath)
        {
            string file = Path.Combine(root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, "");
            return file;
        }

        private static void AgentPrograms()
        {
            string home = Path.Combine(Settings.Folder, "home"), appData = Path.Combine(Settings.Folder, "roaming"), local = Path.Combine(Settings.Folder, "local");
            string onPath = Path.Combine(Settings.Folder, "path");
            Directory.CreateDirectory(onPath);
            string savedPath = Environment.GetEnvironmentVariable("PATH");
            try
            {
                // This process's PATH comes before the user's: a program there is found even with no installer folder.
                Environment.SetEnvironmentVariable("PATH", onPath);
                string claudeOnPath = Touch(onPath, "claude.exe");
                Assert(ClaudeProvider.CliPath(home, appData, local) == claudeOnPath, "Claude Code on PATH was not found.");
                string npmClaude = Touch(appData, @"npm\claude.cmd");
                Assert(ClaudeProvider.CliPath(home, appData, local) == npmClaude, "npm's Claude Code shim was not found.");
                string nativeClaude = Touch(home, @".local\bin\claude.exe");
                Assert(ClaudeProvider.CliPath(home, appData, local) == nativeClaude, "The native installer's Claude Code did not come before npm's.");
                // A desktop app installed where %APPDATA%\Claude did not exist keeps its files in the package's LocalCache.
                string redirectedClaude = Touch(local, @"Packages\Claude_pzs8sxrjxfjjc\LocalCache\Roaming\Claude\claude-code\2.1.316\abc\claude.exe");
                Assert(ClaudeProvider.CliPath(home, appData, local) == redirectedClaude, "The desktop app's Claude Code in its package folder was not found.");
                string bundledClaude = Touch(appData, @"Claude\claude-code\2.1.317\claude.exe");
                File.SetLastWriteTime(redirectedClaude, DateTime.Now.AddDays(-1));
                Assert(ClaudeProvider.CliPath(home, appData, local) == bundledClaude, "The desktop app's newest Claude Code was not chosen.");

                // npm's Codex: the executable it unpacks, not the shim, so that app-server talks to Codex directly.
                if (ServiceDefinition.OnPath("codex.exe") == null)
                {
                    string shim = Touch(appData, @"npm\codex.cmd");
                    Assert(CodexProvider.CodexPath(local, appData) == shim, "npm's Codex shim was not found.");
                }
                string npmCodex = Touch(appData, @"npm\node_modules\@openai\codex\vendor\x86_64-pc-windows-msvc\codex\codex.exe");
                Assert(CodexProvider.CodexPath(local, appData) == npmCodex, "npm's Codex executable was not found or came after the shim.");
                string appCodex = Touch(local, @"OpenAI\Codex\bin\codex.exe");
                Assert(CodexProvider.CodexPath(local, appData) == appCodex, "The ChatGPT app's Codex did not come first.");

                string agyOnPath = Touch(onPath, "agy.exe");
                Assert(AntigravityProvider.CliPath(home, local) == agyOnPath, "Antigravity CLI on PATH was not found.");
                string programs = Touch(local, @"Programs\Antigravity CLI\agy.exe");
                Assert(AntigravityProvider.CliPath(home, local) == programs, "Antigravity CLI in Programs was not found.");
                string agy = Touch(home, @".local\bin\agy.exe");
                Assert(AntigravityProvider.CliPath(home, local) == agy, "Antigravity CLI in .local\\bin did not come first.");
            }
            finally { Environment.SetEnvironmentVariable("PATH", savedPath); }
        }

        private static void DockerDistribution()
        {
            Assert(Settings.ChooseWslDistro("Ubuntu-24.04", new[] { "docker-desktop", "Ubuntu-24.04" }) == "Ubuntu-24.04", "The default distribution was not kept.");
            Assert(Settings.ChooseWslDistro("docker-desktop", new[] { "Ubuntu" }) == "Ubuntu", "Docker Desktop's default distribution was chosen over Ubuntu.");
            Assert(Settings.ChooseWslDistro("docker-desktop", new string[0]) == "", "Docker Desktop's distribution was chosen when it was the only one.");
            Assert(Settings.ChooseWslDistro(null, new string[0]) == "", "A distribution was invented.");
            Assert(Settings.IsDockerDistro("Docker-Desktop-Data") && !Settings.IsDockerDistro("Ubuntu"), "Docker Desktop's distributions were not recognised.");
        }

        private static void CodexWithoutProgram()
        {
            Settings.Current.OpenAIEnabled = true;
            var codex = new CodexProvider(Settings.Current);
            const BindingFlags field = BindingFlags.Instance | BindingFlags.NonPublic;
            // As after a live read that found no program; the next read is not due, so nothing is started.
            typeof(CodexProvider).GetField("programFound", field).SetValue(codex, false);
            typeof(CodexProvider).GetField("fetchedAt", field).SetValue(codex, DateTime.Now);
            var card = new Collector(Settings.Current, new List<Provider> { codex }).Collect(true, false).Providers.Single();
            Assert(card.Notice == L.T("Codex was not found on this PC: limits from local logs only"), "Codex without its program gave no notice.");
        }

        /// <summary>A provider whose reads are given by the test.</summary>
        private sealed class Scripted : Provider
        {
            private readonly string id;
            public Func<ProviderState> Read;
            public Scripted(string id) { this.id = id; }
            public override string Id { get { return id; } }
            public override bool Enabled(Settings s) { return true; }
            public override ProviderState Collect(Probe p) { return Read(); }
        }

        private static void FailingService()
        {
            var failing = new Scripted("fixture-broken") { Read = () => { throw new InvalidOperationException("broken answer"); } };
            var healthy = new Scripted("fixture-fine") { Read = () => new ProviderState { Id = "fixture-fine", Name = "Fine" } };
            var collector = new Collector(Settings.Current, new List<Provider> { failing, healthy });
            string log = Path.Combine(Settings.Folder, "errors.log");
            Func<int> entries = () => File.Exists(log) ? File.ReadAllText(log).Split(new[] { "[collect-fixture-broken]" }, StringSplitOptions.None).Length - 1 : 0;

            for (int i = 0; i < 3; i++)
            {
                var snap = collector.Collect(false, false);
                var card = snap.Providers.FirstOrDefault(p => p.Id == "fixture-broken");
                Assert(card != null && card.Notice == L.T("Could not read this service: see errors.log"), "A failing service vanished or had no notice.");
                Assert(snap.Providers.Any(p => p.Id == "fixture-fine"), "A failing service stopped the others.");
            }
            Assert(entries() == 1, "A service failing every cycle was logged " + entries() + " times, not once.");

            // A good read clears the failure and gives the card its name; the next failure is logged again, under that name.
            failing.Read = () => new ProviderState { Id = "fixture-broken", Name = "Broken" };
            Assert(collector.Collect(false, false).Providers.Single(p => p.Id == "fixture-broken").Notice == null, "A recovered service kept its notice.");
            failing.Read = () => { throw new IOException("broken again"); };
            Assert(collector.Collect(false, false).Providers.Single(p => p.Id == "fixture-broken").Name == "Broken", "A failing card lost its name.");
            Assert(entries() == 2, "A new failure after a recovery was not logged.");
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct TestCredential
        {
            public uint Flags, Type;
            public string TargetName, Comment;
            public long LastWritten;
            public uint BlobSize;
            public IntPtr Blob;
            public uint Persist, AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias, UserName;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CredWriteW(ref TestCredential credential, uint flags);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern bool CredDeleteW(string target, int type, int flags);

        /// <summary>
        /// A real entry under a target of the test's own, kept for this logon session only and deleted at the end;
        /// the user's Antigravity sign-in is never touched.
        /// </summary>
        private static void AntigravityCredential()
        {
            string target = "aimeter-test:" + Guid.NewGuid().ToString("N");
            Func<string, DateTime, string> document = (token, expiry) => "{\"token\":{\"access_token\":\"" + token + "\",\"token_type\":\"Bearer\",\"refresh_token\":\"r\"," +
                "\"expiry\":\"" + new DateTimeOffset(expiry).ToString("yyyy-MM-dd'T'HH:mm:ss'.851940758'zzz") + "\",\"expires_in\":3600},\"auth_method\":\"consumer\",\"id_token\":\"i\"}";
            var now = DateTime.Now;
            byte[] secret = Encoding.UTF8.GetBytes(document("ya29.fixture", now.AddHours(1)));

            Assert(WindowsCredentials.Read(target) == null && !WindowsCredentials.Exists(target), "A missing credential was reported as present.");
            IntPtr blob = Marshal.AllocHGlobal(secret.Length);
            try
            {
                Marshal.Copy(secret, 0, blob, secret.Length);
                var written = new TestCredential { Type = 1, TargetName = target, BlobSize = (uint)secret.Length, Blob = blob, Persist = 1, UserName = "antigravity" };
                Assert(CredWriteW(ref written, 0), "The test credential could not be written: error " + Marshal.GetLastWin32Error());

                byte[] read = WindowsCredentials.Read(target);
                Assert(WindowsCredentials.Exists(target) && read != null && read.SequenceEqual(secret), "The stored secret was not read back as written.");
                Assert(AntigravityProvider.AccessToken(AntigravityProvider.SignIn(read), now) == "ya29.fixture", "A valid sign-in from Credential Manager gave no token.");
            }
            finally
            {
                CredDeleteW(target, 1, 0);
                Marshal.FreeHGlobal(blob);
            }

            Func<string, Dictionary<string, object>> signIn = text => AntigravityProvider.SignIn(Encoding.UTF8.GetBytes(text));
            Assert(AntigravityProvider.AccessToken(signIn(document("ya29.old", now.AddMinutes(1))), now) == null, "A token about to expire was used.");
            Assert(AntigravityProvider.AccessToken(signIn(document("", now.AddHours(1))), now) == null, "An empty token was used.");
            Assert(AntigravityProvider.SignIn(null) == null && AntigravityProvider.SignIn(new byte[0]) == null && signIn("not json") == null, "A secret that is not a sign-in was accepted.");
            Assert(AntigravityProvider.AccessToken(signIn("{\"auth_method\":\"consumer\"}"), now) == null, "A document without a token gave one.");
        }
    }
}
