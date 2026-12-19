using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;

namespace AIMeter
{
    public static partial class RegressionTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
        private static int passed;
        private static string root;

        public static void Run(string directory)
        {
            root = directory;
            L.Init("en");
            Test("A first sample is unknown, not zero spending", FirstSample);
            Test("Period boundaries exclude earlier consumption", PeriodBoundaries);
            Test("Balance top-ups remain explicitly estimated", BalanceTopUp);
            Test("Counter resets never become negative spending", CounterReset);
            Test("Credential and currency scopes persist separately", ScopedHistory);
            Test("Legacy unscoped history cannot seed a baseline", LegacyHistory);
            Test("Unknown and estimated budgets have no remaining percentage", EstimatedBudgets);
            Test("UTC rollover rejects an old daily total", DayRollover);
            Test("UTC week and month rollovers reject old totals", LongRollover);
            Test("A missing period field falls back independently", PartialServicePeriods);
            Test("Current provider totals retain budget bars and alerts", CurrentBudget);
            Test("Automatic selection includes money and excludes stale data", AutomaticMoney);
            Test("Pi forks deduplicate inherited replies across homes", PiForks);
            Test("Independent identical Pi replies are retained", IndependentPiReplies);
            Test("A 503 preserves extra credits and the pill preference", ExtraFailure);
            Test("A successful extra response replaces cached credits", ExtraRecovery);
            Test("Changing credentials clears history and extra cache", ChangedCredential);
            Test("Changing accounts isolates threshold alerts", AlertIdentity);
            Test("Changing accounts discards previous forecast pace", ForecastIdentity);
            Test("Short bursts only forecast the near future", ForecastHorizon);
            Test("Extra-key backoff applies until the key changes", ExtraBackoff);
            Test("A row whose limitSetting is cleared is dropped, not kept as cached", ExtraRowRemoved);
            Test("An unreachable additional request shows its hint, and a reachable one does not", ExtraUnreachableHint);
            Test("Missing choices survive a restart and expire after ten days", MissingChoice);
            Test("A selected reset is announced after the service drops the expired row", DroppedRowReset);
            Test("A kill-on-close job ends the processes in it when it closes", JobEndsProcesses);
            Test("Money changes invalidate the render signature", MoneySignature);
            Test("Every supported language describes estimates, cached data and the welcome window", Translations);
            Test("Budgets reject non-finite amounts", InvalidBudget);
            Test("Earlier Italian window codes in definitions keep their length", LegacyWindowCodes);
            Test("Automatic selection prefers less room over a session forecast", AutomaticRoom);
            Test("A secondary limit is not the default pill limit", SecondaryDefault);
            Test("A UTC period gives a counter its reset", UtcPeriod);
            Test("Free models skip routers, paid, unpriced, expired and media models", FreeModelList);
            Test("Running Pi processes name their session folders, also inside a sandbox", RunningPiFolders);
            Test("Pi sessions record their provider and move to that service's card", PiSessionsByService);
            Test("Antigravity CLI sessions give title, status and the latest model from agy's databases", AntigravitySessions);
            Test("The file cache ages out entries no scan reads, WSL ones included, without touching their files", CacheAging);
            StartupRegressionTests.Register(Test);
            HistoryRegressionTests.Register(Test);
            ConsumptionTests.Register(Test);
            McpTests.Register(Test);
            ProviderDiscoveryTests.Register(Test);
            CandidateTests.Register(Test);
            DelegationTests.Register(Test);
            WindowsInstallTests.Register(Test);
            AgentTests.Register(Test);
            PlanTests.Register(Test);
            UpdateTests.Register(Test);
            ValueTests.Register(Test);
            LocalMemoryTests.Register(Test);
            GpuCardTests.Register(Test);
            LocalEngineTests.Register(Test);
            GgufHeaderTests.Register(Test);
            LocalServerTests.Register(Test);
            ProcessTableTests.Register(Test);
            BackgroundReadTests.Register(Test);
            LogoTests.Register(Test);
            TouchTests.Register(Test);
            FullScreenTests.Register(Test);
            DesktopWidgetTests.Register(Test);
            CloudflareTests.Register(Test);
            FreeTierTests.Register(Test);
            HermesTests.Register(Test);
            VibeTests.Register(Test);
            OpenCodeTests.Register(Test);
            OpenCodeGoTests.Register(Test);
            KimiCodeTests.Register(Test);
            HardeningTests.Register(Test);
            GrokTests.Register(Test);
            ModalTests.Register(Test);
            MimoTests.Register(Test);
            MimoTokenPlanTests.Register(Test);
            QwenTests.Register(Test);
            BedrockTests.Register(Test);
            OrcaRouterTests.Register(Test);
            ManagedPiTests.Register(Test);
            PillTests.Register(Test);
            OrderTests.Register(Test);
            OffPeakTests.Register(Test);
            DefinitionTranslationTests.Register(Test);
            CodexTests.Register(Test);
            RegisterMuse();
            Console.WriteLine("PASS: " + passed + " regression tests; isolated files and registry keys, loopback HTTP only.");
        }

        private static void Test(string name, Action action)
        {
            Settings.TestFolder = Path.Combine(root, passed.ToString(CultureInfo.InvariantCulture));
            Directory.CreateDirectory(Settings.TestFolder);
            typeof(SpendTracker).GetField("history", Private).SetValue(null, null);
            var s = (Settings)FormatterServices.GetUninitializedObject(typeof(Settings));
            s.Budgets = new Dictionary<string, string>();
            s.PillLimits = new Dictionary<string, string>();
            s.NotifyResets = new Dictionary<string, bool>();
            s.HiddenRows = new Dictionary<string, bool>();
            s.PillHidden = new Dictionary<string, bool>();
            s.Services = new Dictionary<string, bool>();
            s.ExpandedServices = new Dictionary<string, bool>();
            s.NotifyLow = true;
            s.NotifyReset = true;
            Settings.Current = s;
            try { action(); }
            catch (Exception e) { throw new Exception("FAIL: " + name + ": " + e.Message, e); }
            passed++;
            Console.WriteLine("PASS: " + name);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static object Call(object instance, string name, params object[] args)
        {
            return instance.GetType().GetMethod(name, Private).Invoke(instance, args);
        }

        private static string Scope(string token) { return SpendTracker.Scope("fixture", token, "USD"); }
        private static void Record(string scope, double? total, double? balance, DateTime at)
        {
            SpendTracker.Record(scope, total, balance, at);
        }

        private static void CacheAging()
        {
            var probe = new Probe(Settings.Current);
            string wsl = @"\\wsl.localhost\Missing\home\me\.pi\agent\sessions\s.jsonl";
            probe.Once("wsl:" + wsl, () => "kept while read");
            probe.Once("wsl:" + wsl + ".old", () => "no longer read");
            probe.AgeCacheEntry("wsl:" + wsl + ".old", TimeSpan.FromHours(2));
            probe.Trim();
            Assert(probe.CacheCount == 1 && probe.Once<string>("wsl:" + wsl, () => "reloaded") == "kept while read", "Trim dropped a used WSL entry, or kept an unused one.");

            probe.AgeCacheEntry("wsl:" + wsl, TimeSpan.FromMinutes(1));   // Older than the entries below, but not unused.
            for (int i = 0; i < 4100; i++) probe.Once("k:" + i, () => "x");
            probe.Trim();
            Assert(probe.CacheCount == 4000 && probe.Once<string>("wsl:" + wsl, () => "reloaded") == "reloaded", "The cache grew past its limit, or kept its oldest entries.");
        }

        private static void FirstSample()
        {
            Record(Scope("a"), 500, null, DateTime.Today.AddHours(10));
            Assert(SpendTracker.Since(Scope("a"), DateTime.Today) == null, "A single sample reported spending.");
        }

        private static void PeriodBoundaries()
        {
            var start = DateTime.Today;
            Record(Scope("a"), 100, null, start.AddDays(-2));
            Record(Scope("a"), 125, null, start.AddHours(1));
            Assert(SpendTracker.Since(Scope("a"), start) == null, "Pre-period spending leaked across the boundary.");
            Record(Scope("a"), 127, null, start.AddHours(2));
            var value = SpendTracker.Since(Scope("a"), start);
            Assert(value.Amount == 2 && value.Estimated && value.From == start.AddHours(1), "Incorrect amount or coverage.");
        }

        private static void BalanceTopUp()
        {
            var now = DateTime.Today.AddHours(10);
            Record(Scope("a"), null, 100, now);
            Record(Scope("a"), null, 140, now.AddMinutes(15));
            var value = SpendTracker.Since(Scope("a"), now.Date);
            Assert(value.Amount == 0 && value.Estimated, "A net top-up was presented as exact spending.");
        }

        private static void CounterReset()
        {
            var now = DateTime.Today.AddHours(10);
            Record(Scope("a"), 100, null, now);
            Record(Scope("a"), 2, null, now.AddMinutes(15));
            Record(Scope("a"), 5, null, now.AddMinutes(30));
            Assert(SpendTracker.Since(Scope("a"), now.Date).Amount == 3, "A counter reset corrupted subsequent increments.");
        }

        private static void ScopedHistory()
        {
            var now = DateTime.Today.AddHours(10);
            Record(Scope("secret-a"), 10, null, now);
            Record(Scope("secret-b"), 1010, null, now.AddMinutes(15));
            string euro = SpendTracker.Scope("fixture", "secret-a", "EUR");
            Record(euro, 3000, null, now.AddMinutes(15));
            typeof(SpendTracker).GetField("history", Private).SetValue(null, null);
            Assert(SpendTracker.Since(Scope("secret-a"), now.Date) == null, "Account A inherited another baseline.");
            Assert(SpendTracker.Since(Scope("secret-b"), now.Date) == null, "Account B inherited another baseline.");
            Assert(SpendTracker.Since(euro, now.Date) == null, "Currencies shared a baseline.");
            var text = File.ReadAllText(Path.Combine(Settings.Folder, "spend-history.json"));
            Assert(!text.Contains("secret-a") && !text.Contains("secret-b"), "History persisted a raw credential.");
        }

        private static void LegacyHistory()
        {
            File.WriteAllText(Path.Combine(Settings.Folder, "spend-history.json"), "{\"fixture\":[[1700000000,10,null]]}");
            Assert(SpendTracker.Since("fixture", DateTime.MinValue) == null, "Legacy history was used without account identity.");
        }

        private static DefinedProvider SpendingProvider(double? day, double? week, double? month, DateTime at)
        {
            var d = ServiceDefinition.FromJson("{\"id\":\"fixture\",\"spend\":{\"total\":\"total\",\"day\":\"day\",\"week\":\"week\",\"month\":\"month\",\"currency\":\"USD\"}}", "fixture");
            var p = new DefinedProvider(d);
            var doc = new Dictionary<string, object> { { "total", 500 }, { "day", day }, { "week", week }, { "month", month } };
            var spend = Call(p, "ReadSpend", doc);
            spend.GetType().GetField("At").SetValue(spend, at);
            typeof(DefinedProvider).GetField("spend", Private).SetValue(p, spend);
            typeof(DefinedProvider).GetField("spendScope", Private).SetValue(p, Scope("a"));
            return p;
        }

        private static Usage Decorate(DefinedProvider p, DateTime now)
        {
            // Prevent scans of the user's real agent sessions in this isolated test process.
            typeof(AgentCosts).GetField("scannedAt", Private).SetValue(null, DateTime.Now);
            return (Usage)Call(p, "Decorate", new Usage { Source = "live", At = now }, new Probe(Settings.Current), now);
        }

        private static void EstimatedBudgets()
        {
            var now = DateTime.Today.AddHours(12);
            Settings.Current.Budgets["fixture"] = "10|month";
            var p = SpendingProvider(null, null, null, now);
            Record(Scope("a"), 500, null, now.AddMinutes(-15));
            var unknown = Decorate(p, now).Windows.Single(w => w.Budget);
            Assert(unknown.NoBar && !unknown.HasPercent && unknown.Spent == null, "Unknown spending created available budget.");
            Record(Scope("a"), 509.5, null, now);
            var estimated = Decorate(p, now).Windows.Single(w => w.Budget);
            Assert(estimated.NoBar && !estimated.HasPercent && estimated.RightText.Contains("estimated"), "An estimate created a percentage.");
            Assert(estimated.Detail().Contains("since"), "The estimate lost its observation start.");
            var snapshot = SnapshotFor(new ProviderState { Id = "fixture", Name = "Fixture", Usage = Decorate(p, now) });
            new Forecaster().Apply(snapshot);
            Assert(new Alerts().Check(snapshot, Settings.Current).Count == 0, "An estimate triggered a threshold or reset alert.");
            Assert(estimated.RunsOutAt == null, "An estimate received a forecast.");
            var row = Ui.UsageRow(estimated, snapshot.Providers[0].Usage, "Info") as System.Windows.Controls.StackPanel;
            Assert(row != null && row.Children.Count == 1 && row.ToolTip.ToString().Contains("since"), "The estimate lost its UI explanation.");
        }

        private static void DayRollover()
        {
            var utc = new DateTime(2026, 10, 29, 0, 1, 0, DateTimeKind.Utc);
            Settings.Current.Budgets["fixture"] = "10|day";
            var p = SpendingProvider(9.5, 20, 50, utc.AddMinutes(-2).ToLocalTime());
            var u = Decorate(p, utc.ToLocalTime());
            Assert(!u.Windows.Single(w => w.Budget).HasPercent, "Yesterday's total became today's budget.");
            Assert(u.Windows.Single(w => w.Label == "Spent today").RightText == "Spending unavailable", "Yesterday was relabelled as today.");
            Assert(new Alerts().Check(SnapshotFor(new ProviderState { Id = "fixture", Usage = u }), Settings.Current).Count == 0, "Rollover produced a false alert.");
        }

        private static void LongRollover()
        {
            var utc = new DateTime(2026, 6, 1, 0, 1, 0, DateTimeKind.Utc);
            var p = SpendingProvider(9.5, 9.5, 9.5, utc.AddMinutes(-2).ToLocalTime());
            foreach (var period in new[] { "week", "month" })
            {
                Settings.Current.Budgets["fixture"] = "10|" + period;
                Assert(!Decorate(p, utc.ToLocalTime()).Windows.Single(w => w.Budget).HasPercent, "An old " + period + " total remained current.");
            }
        }

        private static void PartialServicePeriods()
        {
            var now = DateTime.Now;
            Record(Scope("a"), 500, null, now.AddMinutes(-15));
            Record(Scope("a"), 502, null, now);
            var p = SpendingProvider(1, null, null, now);
            var u = Decorate(p, now);
            Assert(!u.Windows.Single(w => w.Label == "Spent today").RightText.Contains("estimated"), "A provider total lost its exact status.");
            Assert(u.Windows.Single(w => w.Label == "Spent this month").RightText.Contains("estimated"), "A missing month disabled local fallback.");
        }

        private static void CurrentBudget()
        {
            var now = DateTime.Now;
            Settings.Current.Budgets["fixture"] = "10|day";
            var u = Decorate(SpendingProvider(9.5, 20, 50, now), now);
            var budget = u.Windows.Single(w => w.Budget);
            Assert(budget.HasPercent && budget.Used == 95 && budget.Spent.Used == 9.5, "A valid provider total lost its bar.");
            var snapshot = SnapshotFor(new ProviderState { Id = "fixture", Name = "Fixture", Usage = u });
            var alerts = new Alerts();
            Assert(alerts.Check(snapshot, Settings.Current).Count == 1, "A 95% budget failed to alert.");
            Assert(alerts.Check(snapshot, Settings.Current).Count == 0, "The same threshold alerted twice.");
        }

        private static void AutomaticMoney()
        {
            var u = new Usage();
            var credit = new UsageWindow { Label = "Account credits", Used = 50, Spent = new Money { Used = 50, Limit = 100 } };
            var budget = new UsageWindow { Label = "Daily budget", Budget = true, Used = 95, Spent = new Money { Used = 9.5, Limit = 10 } };
            u.Windows.Add(credit); u.Windows.Add(budget);
            Assert(Ui.Tightest(u) == budget, "Automatic ignored a monetary budget.");
            budget.CachedAt = DateTime.Now;
            Assert(Ui.Tightest(u) == credit, "Automatic selected stale usage.");
            credit.NoBar = true;
            Assert(Ui.Tightest(u) == null, "Automatic treated a standalone balance as a percentage.");
        }

        private static string PiFile(string home, string name, long timestamp)
        {
            var path = Path.Combine(home, @".pi\agent\sessions\project", name + ".jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var entry = Json.Parse("{\"type\":\"message\",\"id\":\"original-entry\",\"message\":{\"role\":\"assistant\",\"provider\":\"fixture\",\"model\":\"test-model\",\"timestamp\":0,\"usage\":{\"totalTokens\":1000,\"cost\":{\"total\":2.5}}}}");
            Json.Obj(entry, "message")["timestamp"] = timestamp;
            File.WriteAllText(path, Json.Serialize(entry) + "\n");
            return path;
        }

        private static long NowMs() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }

        private static void PiForks()
        {
            string a = Path.Combine(Settings.Folder, "home-a"), b = Path.Combine(Settings.Folder, "home-b");
            var file = PiFile(a, "original", NowMs());
            string fork = PiFile(b, "fork", NowMs());
            var entry = Json.Parse(File.ReadAllText(file));
            entry["id"] = "regenerated-entry";
            entry["parentId"] = "different-parent";
            File.WriteAllText(fork, Json.Serialize(entry) + "\n");
            var cost = AgentCosts.Scan(new Probe(Settings.Current), new List<string> { a, b })["fixture"]["test-model"];
            Assert(cost.Cost == 2.5 && cost.Tokens == 1000 && cost.Replies == 1, "Forked history doubled the totals.");
        }

        private static void IndependentPiReplies()
        {
            string home = Path.Combine(Settings.Folder, "home");
            long now = NowMs();
            PiFile(home, "first", now - 10);
            PiFile(home, "second", now);
            var cost = AgentCosts.Scan(new Probe(Settings.Current), new List<string> { home })["fixture"]["test-model"];
            Assert(cost.Replies == 2 && cost.Cost == 5, "Distinct paid responses were incorrectly deduplicated.");
        }

        private sealed class Reply
        {
            public int Status;
            public string Body;
            public Reply(int status, string body) { Status = status; Body = body; }
        }

        private sealed class Server : IDisposable
        {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly Thread thread;
            public readonly string Url;
            public int Requests;
            public Server(params Reply[] replies)
            {
                listener.Start();
                Url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
                thread = new Thread(() =>
                {
                    try
                    {
                        foreach (var reply in replies)
                            using (var client = listener.AcceptTcpClient())
                            using (var stream = client.GetStream())
                            {
                                client.ReceiveTimeout = 3000;
                                var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                                string header;
                                while (!string.IsNullOrEmpty(header = reader.ReadLine())) { }
                                Interlocked.Increment(ref Requests);
                                var body = Encoding.UTF8.GetBytes(reply.Body);
                                var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + reply.Status + " Fixture\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                                stream.Write(head, 0, head.Length);
                                stream.Write(body, 0, body.Length);
                            }
                    }
                    catch (SocketException) { }
                    catch (IOException) { }
                    catch (InvalidOperationException) { }   // Stopped between two requests ("not listening"), or disposed.
                });
                thread.IsBackground = true;
                thread.Start();
            }
            public void Dispose() { listener.Stop(); thread.Join(4000); }
        }

        private static Reply MainReply(double total)
        {
            return new Reply(200, "{\"data\":{\"usage\":" + total.ToString(CultureInfo.InvariantCulture) + "}}");
        }
        private static Reply Credits(double used) { return new Reply(200, "{\"data\":{\"total_credits\":100,\"total_usage\":" + used.ToString(CultureInfo.InvariantCulture) + "}}"); }

        private static DefinedProvider NetworkProvider(Server server, bool keySlot, string variable)
        {
            var raw = Json.Parse("{\"id\":\"fixture\",\"spend\":{\"total\":\"data.usage\",\"currency\":\"USD\"},\"limits\":[{\"label\":\"Spent with this key\",\"balance\":\"data.usage\",\"currency\":\"USD\"}]}");
            raw["request"] = new Dictionary<string, object> { { "url", server.Url + "/main" }, { "timeout", 2 } };
            var more = new Dictionary<string, object>
            {
                { "request", new Dictionary<string, object> { { "url", server.Url + "/extra" }, { "timeout", 2 } } },
                { "limits", new object[] { new Dictionary<string, object> { { "label", "Account credits" }, { "used", "data.total_usage" }, { "limit", "data.total_credits" }, { "currency", "USD" } } } },
            };
            if (keySlot) more["key"] = "management";
            raw["more"] = new object[] { more };
            if (variable != null) raw["auth"] = new Dictionary<string, object> { { "type", "env" }, { "env", new[] { variable } } };
            return new DefinedProvider(ServiceDefinition.FromJson(Json.Serialize(raw), "fixture"));
        }

        private static Usage Fetch(DefinedProvider provider)
        {
            var d = (ServiceDefinition)typeof(DefinedProvider).GetField("D", Private).GetValue(provider);
            Call(provider, "Fetch", Json.Obj(d.Raw, "request"), Call(provider, "Token"), null);
            return (Usage)typeof(DefinedProvider).GetField("live", Private).GetValue(provider);
        }

        private static Snapshot SnapshotFor(ProviderState provider)
        {
            var s = new Snapshot(); s.Providers.Add(provider); return s;
        }

        private static void ExtraFailure()
        {
            using (var server = new Server(MainReply(7), Credits(25), MainReply(8), new Reply(503, "{}")))
            {
                var p = NetworkProvider(server, false, null);
                Settings.Current.PillLimits["fixture"] = "Account credits|";
                var alerts = new Alerts();
                var first = Fetch(p);
                alerts.Check(SnapshotFor(new ProviderState { Id = "fixture", Name = "Fixture", Usage = first }), Settings.Current);
                var second = Fetch(p);
                var credit = second.Windows.Single(w => w.Label == "Account credits");
                Assert(credit.CachedAt.HasValue && !credit.HasPercent && credit.Spent.Used == 25, "A transient failure lost or refreshed cached credits.");
                alerts.Check(SnapshotFor(new ProviderState { Id = "fixture", Name = "Fixture", Usage = second }), Settings.Current);
                Assert(Settings.Current.PillLimits["fixture"] == "Account credits|", "A transient failure erased the pill choice.");
            }
        }

        private static void ExtraRecovery()
        {
            using (var server = new Server(MainReply(7), Credits(25), MainReply(8), new Reply(503, "{}"), MainReply(9), Credits(30)))
            {
                var p = NetworkProvider(server, false, null);
                Fetch(p); Fetch(p);
                var credit = Fetch(p).Windows.Single(w => w.Label == "Account credits");
                Assert(credit.HasPercent && !credit.CachedAt.HasValue && credit.Spent.Used == 30, "Successful data failed to replace cached usage.");
            }
        }

        private static void ChangedCredential()
        {
            const string variable = "AIMETER_REGRESSION_KEY";
            try
            {
                using (var server = new Server(MainReply(10), Credits(25), MainReply(1010), new Reply(503, "{}")))
                {
                    Environment.SetEnvironmentVariable(variable, "synthetic-key-a");
                    var p = NetworkProvider(server, false, variable);
                    Fetch(p);
                    Environment.SetEnvironmentVariable(variable, "synthetic-key-b");
                    var second = Fetch(p);
                    Assert(!second.Windows.Any(w => w.Label == "Account credits"), "A different key inherited cached account credits.");
                    Assert(SpendTracker.Since(Scope("synthetic-key-b"), DateTime.Today) == null, "A different key inherited cumulative spending.");
                    var history = File.ReadAllText(Path.Combine(Settings.Folder, "spend-history.json"));
                    Assert(!history.Contains("synthetic-key"), "A network request persisted raw credentials in history.");
                }
            }
            finally { Environment.SetEnvironmentVariable(variable, null); }
        }

        private static void ExtraBackoff()
        {
            ApiKeys.Save("fixture.management", "synthetic-management-a");
            using (var server = new Server(MainReply(7), new Reply(403, "{}"), MainReply(8), MainReply(9), Credits(30)))
            {
                var p = NetworkProvider(server, true, null);
                Fetch(p);
                Fetch(p);
                Assert(server.Requests == 3, "An unchanged rejected extra key bypassed backoff.");
                ApiKeys.Save("fixture.management", "synthetic-management-b");
                var credit = Fetch(p).Windows.Single(w => w.Label == "Account credits");
                Assert(credit.HasPercent && server.Requests == 5, "A changed extra key did not bypass the old backoff.");
            }
        }

        private static void ExtraRowRemoved()
        {
            var raw = Json.Parse("{\"id\":\"fixture\",\"spend\":{\"total\":\"data.usage\",\"currency\":\"USD\"},\"limits\":[{\"label\":\"Spent with this key\",\"balance\":\"data.usage\",\"currency\":\"USD\"}]}");
            using (var server = new Server(MainReply(7), new Reply(200, "{\"free_used\":12}"), MainReply(8), new Reply(200, "{\"free_used\":13}")))
            {
                raw["request"] = new Dictionary<string, object> { { "url", server.Url + "/main" }, { "timeout", 2 } };
                raw["more"] = new object[] { new Dictionary<string, object>
                {
                    { "request", new Dictionary<string, object> { { "url", server.Url + "/extra" }, { "timeout", 2 } } },
                    { "limits", new object[] { new Dictionary<string, object> { { "label", "Free requests today" }, { "used", "free_used" }, { "limitSetting", "free-limit" } } } },
                } };
                var p = new DefinedProvider(ServiceDefinition.FromJson(Json.Serialize(raw), "fixture"));
                Settings.Current.SetChoice("fixture", "free-limit", "50");
                Assert(Fetch(p).Windows.Any(w => w.Label == "Free requests today"), "The chosen row was not shown.");
                Settings.Current.SetChoice("fixture", "free-limit", "");
                Assert(!Fetch(p).Windows.Any(w => w.Label == "Free requests today"), "Clearing the choice kept the row as cached.");
            }
        }

        private static void ExtraUnreachableHint()
        {
            var dead = new TcpListener(IPAddress.Loopback, 0);
            dead.Start();
            string deadUrl = "http://127.0.0.1:" + ((IPEndPoint)dead.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture) + "/extra";
            dead.Stop();
            var raw = Json.Parse("{\"id\":\"fixture\",\"spend\":{\"total\":\"data.usage\",\"currency\":\"USD\"},\"limits\":[{\"label\":\"Spent with this key\",\"balance\":\"data.usage\",\"currency\":\"USD\"}]}");
            using (var server = new Server(MainReply(7), Credits(25)))
            {
                raw["request"] = new Dictionary<string, object> { { "url", server.Url + "/main" }, { "timeout", 2 } };
                raw["more"] = new object[] { new Dictionary<string, object>
                {
                    { "request", new Dictionary<string, object> { { "url", deadUrl }, { "timeout", 2 }, { "unreachableHint", "Proxy not running" } } },
                    { "limits", new object[] { new Dictionary<string, object> { { "label", "Account credits" }, { "used", "data.total_usage" }, { "limit", "data.total_credits" }, { "currency", "USD" } } } },
                } };
                var p = new DefinedProvider(ServiceDefinition.FromJson(Json.Serialize(raw), "fixture"));
                var usage = Fetch(p);
                Assert(usage != null && usage.Windows.Count == 1, "An unreachable additional request lost the main usage.");
                var hint = (string)typeof(DefinedProvider).GetProperty("MoreHint", Private).GetValue(p);
                Assert(hint == "Proxy not running", "An unreachable additional request left no hint.");
            }

            // Reached and answering: no hint.
            var raw2 = Json.Parse("{\"id\":\"fixture\",\"spend\":{\"total\":\"data.usage\",\"currency\":\"USD\"},\"limits\":[{\"label\":\"Spent with this key\",\"balance\":\"data.usage\",\"currency\":\"USD\"}]}");
            using (var server = new Server(MainReply(7), Credits(25)))
            {
                raw2["request"] = new Dictionary<string, object> { { "url", server.Url + "/main" }, { "timeout", 2 } };
                raw2["more"] = new object[] { new Dictionary<string, object>
                {
                    { "request", new Dictionary<string, object> { { "url", server.Url + "/extra" }, { "timeout", 2 }, { "unreachableHint", "Proxy not running" } } },
                    { "limits", new object[] { new Dictionary<string, object> { { "label", "Account credits" }, { "used", "data.total_usage" }, { "limit", "data.total_credits" }, { "currency", "USD" } } } },
                } };
                var p = new DefinedProvider(ServiceDefinition.FromJson(Json.Serialize(raw2), "fixture"));
                var usage = Fetch(p);
                Assert(usage != null && usage.Windows.Count == 2, "A reachable additional request lost its row.");
                var hint = (string)typeof(DefinedProvider).GetProperty("MoreHint", Private).GetValue(p);
                Assert(hint == null, "A reachable additional request left a hint.");
            }

            // An HTTP error is the service answering, not unreachable: no hint.
            var raw3 = Json.Parse("{\"id\":\"fixture\",\"spend\":{\"total\":\"data.usage\",\"currency\":\"USD\"},\"limits\":[{\"label\":\"Spent with this key\",\"balance\":\"data.usage\",\"currency\":\"USD\"}]}");
            using (var server = new Server(MainReply(7), new Reply(503, "{}")))
            {
                raw3["request"] = new Dictionary<string, object> { { "url", server.Url + "/main" }, { "timeout", 2 } };
                raw3["more"] = new object[] { new Dictionary<string, object>
                {
                    { "request", new Dictionary<string, object> { { "url", server.Url + "/extra" }, { "timeout", 2 }, { "unreachableHint", "Proxy not running" } } },
                    { "limits", new object[] { new Dictionary<string, object> { { "label", "Account credits" }, { "used", "data.total_usage" }, { "limit", "data.total_credits" }, { "currency", "USD" } } } },
                } };
                var p = new DefinedProvider(ServiceDefinition.FromJson(Json.Serialize(raw3), "fixture"));
                Fetch(p);
                var hint = (string)typeof(DefinedProvider).GetProperty("MoreHint", Private).GetValue(p);
                Assert(hint == null, "An HTTP error left a hint as if the service were unreachable.");
            }

            // Unreachable, then recovered on the same provider: the hint must go; down again: cached row + hint.
            using (var main = new Server(MainReply(7), MainReply(8), MainReply(9)))
            using (var more = new HoldServeHold())
            {
                var raw4 = Json.Parse("{\"id\":\"fixture\",\"spend\":{\"total\":\"data.usage\",\"currency\":\"USD\"},\"limits\":[{\"label\":\"Spent with this key\",\"balance\":\"data.usage\",\"currency\":\"USD\"}]}");
                raw4["request"] = new Dictionary<string, object> { { "url", main.Url + "/main" }, { "timeout", 2 } };
                raw4["more"] = new object[] { new Dictionary<string, object>
                {
                    { "request", new Dictionary<string, object> { { "url", more.Url }, { "timeout", 2 }, { "unreachableHint", "Proxy not running" } } },
                    { "limits", new object[] { new Dictionary<string, object> { { "label", "Account credits" }, { "used", "data.total_usage" }, { "limit", "data.total_credits" }, { "currency", "USD" } } } },
                } };
                var p = new DefinedProvider(ServiceDefinition.FromJson(Json.Serialize(raw4), "fixture"));
                var u1 = Fetch(p);
                var hint1 = (string)typeof(DefinedProvider).GetProperty("MoreHint", Private).GetValue(p);
                Assert(u1 != null && u1.Windows.Count == 1 && hint1 == "Proxy not running", "An unreachable proxy lost the main usage or left no hint.");
                var u2 = Fetch(p);
                var hint2 = (string)typeof(DefinedProvider).GetProperty("MoreHint", Private).GetValue(p);
                Assert(u2 != null && u2.Windows.Count == 2 && hint2 == null, "A recovered proxy did not clear the hint.");
                var u3 = Fetch(p);
                var hint3 = (string)typeof(DefinedProvider).GetProperty("MoreHint", Private).GetValue(p);
                Assert(u3 != null && u3.Windows.Count(w => w.CachedAt.HasValue) == 1 && hint3 == "Proxy not running", "A proxy going down again lost the row or left no hint.");
            }

            // A gated limit cleared while unreachable: the hint must go even though the extra request is never made.
            var dead2 = new TcpListener(IPAddress.Loopback, 0);
            dead2.Start();
            string dead2Url = "http://127.0.0.1:" + ((IPEndPoint)dead2.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture) + "/extra";
            dead2.Stop();
            using (var main = new Server(MainReply(7), MainReply(8), MainReply(9)))
            {
                var raw5 = Json.Parse("{\"id\":\"fixture\",\"spend\":{\"total\":\"data.usage\",\"currency\":\"USD\"},\"limits\":[{\"label\":\"Spent with this key\",\"balance\":\"data.usage\",\"currency\":\"USD\"}]}");
                raw5["request"] = new Dictionary<string, object> { { "url", main.Url + "/main" }, { "timeout", 2 } };
                raw5["more"] = new object[] { new Dictionary<string, object>
                {
                    { "request", new Dictionary<string, object> { { "url", dead2Url }, { "timeout", 2 }, { "unreachableHint", "Proxy not running" } } },
                    { "limits", new object[] { new Dictionary<string, object> { { "label", "Free requests today" }, { "used", "free_used" }, { "limitSetting", "free-limit" } } } },
                } };
                var p = new DefinedProvider(ServiceDefinition.FromJson(Json.Serialize(raw5), "fixture"));
                Settings.Current.SetChoice("fixture", "free-limit", "50");
                Fetch(p);
                var hint1 = (string)typeof(DefinedProvider).GetProperty("MoreHint", Private).GetValue(p);
                Assert(hint1 == "Proxy not running", "An unreachable gated request left no hint.");
                Settings.Current.SetChoice("fixture", "free-limit", "");
                Fetch(p);
                var hint2 = (string)typeof(DefinedProvider).GetProperty("MoreHint", Private).GetValue(p);
                Assert(hint2 == null, "Clearing the choice while unreachable kept the hint.");
            }

            // Main read refused while hinted: the collected state shows the notice, not the hint.
            var dead3 = new TcpListener(IPAddress.Loopback, 0);
            dead3.Start();
            string dead3Url = "http://127.0.0.1:" + ((IPEndPoint)dead3.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture) + "/extra";
            dead3.Stop();
            using (var main = new Server(MainReply(7), new Reply(401, "{}")))
            {
                var raw6 = Json.Parse("{\"id\":\"fixture\",\"spend\":{\"total\":\"data.usage\",\"currency\":\"USD\"},\"limits\":[{\"label\":\"Spent with this key\",\"balance\":\"data.usage\",\"currency\":\"USD\"}]}");
                raw6["request"] = new Dictionary<string, object> { { "url", main.Url + "/main" }, { "timeout", 2 } };
                raw6["more"] = new object[] { new Dictionary<string, object>
                {
                    { "request", new Dictionary<string, object> { { "url", dead3Url }, { "timeout", 2 }, { "unreachableHint", "Proxy not running" } } },
                    { "limits", new object[] { new Dictionary<string, object> { { "label", "Account credits" }, { "used", "data.total_usage" }, { "limit", "data.total_credits" }, { "currency", "USD" } } } },
                } };
                var p = new DefinedProvider(ServiceDefinition.FromJson(Json.Serialize(raw6), "fixture"));
                Fetch(p);
                var hint1 = (string)typeof(DefinedProvider).GetProperty("MoreHint", Private).GetValue(p);
                Assert(hint1 == "Proxy not running", "Setup: the hint was not set before the main refusal.");
                Fetch(p);
                var st = p.Collect(new Probe(Settings.Current));
                Assert(st.Usage == null && st.Hint == null && st.Notice != null, "A refused main read kept the hint beside the notice.");
            }
        }

        /// <summary>One port that first holds the connection open (client timeout), then answers, then holds again.</summary>
        private sealed class HoldServeHold : IDisposable
        {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly Thread thread;
            private readonly List<TcpClient> held = new List<TcpClient>();
            public readonly string Url;
            /// <summary>Answers the first and third requests never (the client times out) and the second at once. A held
            /// connection stays open without blocking the next accept, so the outcome does not depend on timing.</summary>
            public HoldServeHold()
            {
                listener.Start();
                Url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture) + "/stats";
                thread = new Thread(() =>
                {
                    try
                    {
                        lock (held) held.Add(listener.AcceptTcpClient());
                        using (var c = listener.AcceptTcpClient())
                        using (var s = c.GetStream())
                        {
                            var reader = new StreamReader(s, Encoding.ASCII, false, 1024, true);
                            string h; while (!string.IsNullOrEmpty(h = reader.ReadLine())) { }
                            var body = Encoding.UTF8.GetBytes(Credits(25).Body);
                            var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                            s.Write(head, 0, head.Length); s.Write(body, 0, body.Length);
                        }
                        lock (held) held.Add(listener.AcceptTcpClient());
                    }
                    catch (SocketException) { }
                    catch (IOException) { }
                    catch (InvalidOperationException) { }
                });
                thread.IsBackground = true; thread.Start();
            }
            public void Dispose()
            {
                listener.Stop();
                thread.Join(10000);
                lock (held) foreach (var c in held) c.Close();
            }
        }

        private static void AlertIdentity()
        {
            var now = DateTime.Now;
            Settings.Current.Budgets["fixture"] = "10|day";
            var u = Decorate(SpendingProvider(9.5, 20, 50, now), now);
            u.Identity = Scope("account-a");
            var snapshot = SnapshotFor(new ProviderState { Id = "fixture", Name = "Fixture", Usage = u });
            var alerts = new Alerts();
            Assert(alerts.Check(snapshot, Settings.Current).Count == 1, "The first account did not alert.");
            u.Identity = Scope("account-b");
            Assert(alerts.Check(snapshot, Settings.Current).Count == 1, "The new account inherited threshold suppression.");
            Assert(new Alerts().Check(snapshot, Settings.Current).Count == 0, "The new account's alert identity was not persisted.");
        }

        private static void ForecastIdentity()
        {
            var now = DateTime.Now;
            var w = new UsageWindow { Label = "Daily budget", Used = 10, StartedAt = now.AddHours(-2), ResetsAt = now.AddHours(4) };
            var u = new Usage { Source = "live", Identity = Scope("account-a"), At = now.AddMinutes(-30) }; u.Windows.Add(w);
            var snapshot = SnapshotFor(new ProviderState { Id = "fixture", Usage = u });
            var forecast = new Forecaster();
            forecast.Apply(snapshot);
            u.At = now; w.Used = 60;
            forecast.Apply(snapshot);
            Assert(w.PacePerHour > 90, "The recent pace fixture was not established.");
            u.Identity = Scope("account-b"); w.Used = 20;
            forecast.Apply(snapshot);
            Assert(w.PacePerHour > 9 && w.PacePerHour < 11, "The new account inherited the old account's pace.");
        }

        /// <summary>Apply two readings of one window, fifteen minutes apart, and return the window.</summary>
        private static UsageWindow ForecastAfter(double startedHoursAgo, double resetsInHours, double before, double after)
        {
            var now = DateTime.Now;
            var w = new UsageWindow { Label = "Window", Used = before, StartedAt = now.AddHours(-startedHoursAgo), ResetsAt = now.AddHours(resetsInHours) };
            var u = new Usage { Source = "live", Identity = Scope("account"), At = now.AddMinutes(-15) }; u.Windows.Add(w);
            var snapshot = SnapshotFor(new ProviderState { Id = "fixture", Usage = u });
            var forecast = new Forecaster();
            forecast.Apply(snapshot);
            u.At = now; w.Used = after;
            forecast.Apply(snapshot);
            return w;
        }

        private static void ForecastHorizon()
        {
            // The reported case: one point used in a burst, eleven hours into a weekly window.
            var weekly = ForecastAfter(11, 157, 0, 1);
            Assert(weekly.PacePerHour > 3, "The recent burst pace was not measured.");
            Assert(weekly.RunsOutAt == null, "A short burst forecast the end of a weekly limit.");

            var session = ForecastAfter(2, 3, 60, 75);
            Assert(session.RunsOutAt.HasValue && session.RunsOutAt.Value < DateTime.Now.AddHours(1), "An imminent session exhaustion was not forecast.");

            var sustained = ForecastAfter(96, 72, 89, 90);
            Assert(sustained.RunsOutAt.HasValue, "A sustained weekly average did not forecast exhaustion.");

            var early = ForecastAfter(2, 166, 4, 5);
            Assert(early.RunsOutAt == null, "The average of a window's first hours forecast the whole week.");
        }

        private static void DroppedRowReset()
        {
            Settings.Current.NotifyResets["fixture|5-hour limit|"] = true;
            var alerts = new Alerts();
            var seen = new Usage { Source = "live", Identity = "account-a" };
            seen.Windows.Add(new UsageWindow { Label = "5-hour limit", Used = 40, ResetsAt = DateTime.Now.AddMinutes(-1) });
            alerts.Check(SnapshotFor(new ProviderState { Id = "fixture", Name = "Fixture", Usage = seen }), Settings.Current);

            // An idle answer keeps rows only until their reset (keepLast), so the row is gone when the reset is due.
            var other = new Usage { Source = "live", Identity = "account-b", Idle = true };
            Assert(new Alerts().Check(SnapshotFor(new ProviderState { Id = "fixture", Name = "Fixture", Usage = other }), Settings.Current).Count == 0,
                "Another account announced this account's reset.");
            var idle = new Usage { Source = "live", Identity = "account-a", Idle = true };
            Assert(alerts.Check(SnapshotFor(new ProviderState { Id = "fixture", Name = "Fixture", Usage = idle }), Settings.Current).Count == 1,
                "A selected reset was not announced after the service dropped the expired row.");
        }

        private static void JobEndsProcesses()
        {
            // cmd.exe runs ping, a child started after joining: both must end when the job closes.
            var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c \"ping -n 30 127.0.0.1 >nul\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using (var process = System.Diagnostics.Process.Start(start))
            {
                try
                {
                    var job = new KillOnCloseJob();
                    Assert(job.Add(process), "The process did not join the job.");
                    Assert(!process.WaitForExit(500), "The fixture ended before the job closed.");
                    job.Dispose();
                    Assert(process.WaitForExit(5000), "Closing the job left its process running.");
                }
                finally { if (!process.HasExited) process.Kill(); }
            }
        }

        private static void MissingChoice()
        {
            Settings.Current.PillLimits["fixture"] = "Account credits|";
            var p = new ProviderState { Id = "fixture", Name = "Fixture", Usage = new Usage { Source = "live" } };
            new Alerts().Check(SnapshotFor(p), Settings.Current);
            Assert(Settings.Current.PillLimits.ContainsKey("fixture"), "A saved choice had no initial grace period.");
            new Alerts().Check(SnapshotFor(p), Settings.Current);
            Assert(Settings.Current.PillLimits.ContainsKey("fixture"), "Restarting lost the grace period.");
            var path = Path.Combine(Settings.Folder, "alerts.json");
            var data = Json.ParseFile(path);
            Json.Obj(data, "fixture|Account credits|")["seen"] = DateTime.Now.AddDays(-11).ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
            File.WriteAllText(path, Json.Serialize(data));
            new Alerts().Check(SnapshotFor(p), Settings.Current);
            Assert(!Settings.Current.PillLimits.ContainsKey("fixture"), "A permanently missing limit never expired.");
        }

        private static void MoneySignature()
        {
            var u = new Usage();
            var w = new UsageWindow { Label = "Credits", Used = 95, Spent = new Money { Used = 9.50, Limit = 10 } }; u.Windows.Add(w);
            var snapshot = SnapshotFor(new ProviderState { Id = "fixture", Usage = u });
            var signature = snapshot.Signature(); w.Spent.Used = 9.59;
            Assert(signature != snapshot.Signature(), "An amount change did not invalidate rendering.");
        }

        private static void Translations()
        {
            foreach (var lang in new[] { "it", "es", "fr", "de", "pt" })
            {
                L.Init(lang);
                Assert(L.T("Spending unavailable") != "Spending unavailable", "Missing unavailable translation for " + lang);
                Assert(L.T("{0} estimated since {1}") != "{0} estimated since {1}", "Missing estimate translation for " + lang);
                Assert(L.T("Last updated {0}") != "Last updated {0}", "Missing cached-data translation for " + lang);
                foreach (var key in new[] { "Weekly credits", "Sign in to the Grok CLI to see your weekly credits", "Grok CLI sign-in" })
                    Assert(L.T(key) != key, "Missing Grok translation for " + lang + ": " + key);
                foreach (var key in new[] { "Monthly usage", "Install the Modal CLI to see your Modal usage", "Run 'modal setup' in the Modal CLI to sign in and see your Modal usage", "Spending of your Modal workspace this month, read with the Modal CLI", "Modal CLI sign-in", "Uses the Modal CLI token saved in ~/.modal.toml by 'modal setup'.", "A monthly allowance in US dollars, with a forecast and a notification at 80% and 95%. Leave empty to show this month's spending without a bar.", "Billed this cycle after credits and adjustments: {0}", "The Modal CLI could not read your usage: run 'modal billing summary' to see why", "Deployed apps", "Ephemeral apps", "LLM tokens", "Plan cost", "Credits", "Reservation adjustment", "Free storage", "Network egress allowance" })
                    Assert(L.T(key) != key, "Missing Modal translation for " + lang + ": " + key);
                foreach (var key in new[] { "Install bailian-cli to see your Qwen usage", "Run 'bl auth login --oauth --console-site international' to see your Qwen usage", "The bailian-cli could not read your Qwen usage: run 'bl usage token-plan --output json' to see why", "Plan: {0}", "5-hour, weekly and monthly quotas of your Alibaba Qwen Token Plan / Coding Plan, read with the bailian-cli", "Bailian CLI sign-in", "Uses the console ticket of bailian-cli, created by 'bl auth login --oauth --console-site international'." })
                    Assert(L.T(key) != key, "Missing Qwen translation for " + lang + ": " + key);
                foreach (var key in new[] { "Welcome to AI Meter", "Show in the taskbar", "Preview with sample data", "Sample data", "Leave sample data", "Showing sample data", "Free models", "free until {0}", "{0} free models", "Click a model to copy its ID for Pi, OpenCode or your scripts", "Click to copy {0}", "Copied", "Connected apps", "The AI apps and coding agents connected through MCP can read limits, running sessions, free models and today's spending. Access is read-only.", "Needs the pi-mcp-adapter extension: pi install npm:pi-mcp-adapter", "No supported app found", "Connect an app manually with the configuration below", "Restart an app after connecting it. Apps in WSL are listed while WSL is running.", "MCP configuration", "For an app that is not listed and can start a local MCP server", "Copy configuration", "Command line", "Copy the command for your CLI, run it in PowerShell or in a WSL shell, then restart the CLI", "Share session titles", "When off, apps see only each session's agent, status, model and provider", "{0} was not changed.", "{0} could not be read as plain JSON (it may contain comments). Add AI Meter by hand with the configuration below." })
                    Assert(L.T(key) != key, "Missing welcome translation for " + lang + ": " + key);
                foreach (var key in new[] { "Claude Code was not found on this PC", "AI Meter reads real-time limits through the Claude Code sign-in. If you use Claude Code only in the Claude app, open its Code tab once so that the app downloads it, or install Claude Code; then try again.", "How to install Claude Code", "Try again", "Sign in to your Claude account on the page that opens in the browser", "Opening the sign-in page…", "Open the sign-in page", "Waiting for you to sign in in the browser…", "If the page shows a code, paste it here:", "Send", "Checking the code…", "Sign-in did not complete. Try again.",
                    "API credits", "{0} spent on the Claude API in this cycle", "The Admin key for API credits was refused: check it in Settings", "Set the amount and renewal day of your API credits in Settings", "Plan API credits", "Admin key", "Monthly API credits", "Renewal day…", "renews on day {0}", "Max, Ultra and Team plans include monthly credits for the Claude API in a linked Console organisation. Add an Admin key of that organisation to see how much of them you have used.", "An Admin key (sk-ant-admin01-…) of the Console organisation linked to your plan. Only an organisation admin can create it.", "The amount in US dollars and the day of the month it renews, as shown on the Billing page of the Console" })
                    Assert(L.T(key) != key, "Missing Claude sign-in translation for " + lang + ": " + key);
            }
            L.Init("en");
        }

        private static void InvalidBudget()
        {
            foreach (var amount in new[] { "NaN", "Infinity", "-1", "0" })
            {
                Settings.Current.Budgets["fixture"] = amount + "|day";
                double value; string period;
                Assert(!SpendTracker.Budget(Settings.Current, "fixture", out value, out period), "Accepted invalid amount " + amount);
            }
        }

        private static void LegacyWindowCodes()
        {
            var limit = typeof(DefinedProvider).GetMethod("Limit", Private);
            var document = new Dictionary<string, object> { { "pct", 10 } };
            var expected = new Dictionary<string, TimeSpan> { { "7g", TimeSpan.FromDays(7) }, { "mese", TimeSpan.FromDays(30) }, { "1g", TimeSpan.FromDays(1) }, { "7d", TimeSpan.FromDays(7) } };
            foreach (var pair in expected)
            {
                var spec = new Dictionary<string, object> { { "label", "Usage" }, { "short", pair.Key }, { "percent", "pct" } };
                var window = (UsageWindow)limit.Invoke(new DefinedProvider(ServiceDefinition.FromJson("{\"id\":\"fixture\"}", "fixture")), new object[] { document, spec });
                Assert(window != null && window.Length == pair.Value, "Wrong window length for short code " + pair.Key);
            }
        }

        private static void AutomaticRoom()
        {
            var now = DateTime.Now;
            var u = new Usage();
            var session = new UsageWindow { Label = "Session 5 h", Short = UsageWindow.ShortFiveHours, Used = 40, ResetsAt = now.AddHours(3), RunsOutAt = now.AddHours(1) };
            var week = new UsageWindow { Label = "Week", Short = UsageWindow.ShortWeek, Used = 90, ResetsAt = now.AddDays(5) };
            u.Windows.Add(session); u.Windows.Add(week);
            Assert(Ui.Tightest(u) == week, "A session forecast hid a weekly limit with less room.");
            week.Used = 20;
            Assert(Ui.Tightest(u) == session, "Automatic ignored the session with less room.");
            week.Used = 40;
            Assert(Ui.Tightest(u) == session, "A forecast did not break an equal-room tie.");
            session.RunsOutAt = null;
            Assert(Ui.Tightest(u) == week, "An equal-room tie did not prefer the longer window.");
        }

        private static void SecondaryDefault()
        {
            var u = new Usage();
            var free = new UsageWindow { Label = "Free model requests today", Short = "m", Used = 10 };
            var key = new UsageWindow { Label = "Key limit", Short = "$", Used = 30, Spent = new Money { Used = 3, Limit = 10, Currency = "USD" } };
            u.Windows.Add(key); u.Windows.Add(free);
            Assert(Ui.Primary(u) == key, "A secondary counter replaced the service's own limit as default.");
            u.Windows.Remove(key);
            Assert(Ui.Primary(u) == free, "A lone secondary limit was not used as default.");
        }

        private static void UtcPeriod()
        {
            var limit = typeof(DefinedProvider).GetMethod("Limit", Private);
            var document = new Dictionary<string, object> { { "used", 5 }, { "limit", 50 } };
            var spec = new Dictionary<string, object> { { "label", "Free model requests today" }, { "short", "m" }, { "used", "used" }, { "limit", "limit" }, { "period", "day" } };
            var w = (UsageWindow)limit.Invoke(new DefinedProvider(ServiceDefinition.FromJson("{\"id\":\"fixture\"}", "fixture")), new object[] { document, spec });
            var midnight = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(1), DateTimeKind.Utc).ToLocalTime();
            Assert(w != null && w.Used == 10, "Wrong percentage for a request counter.");
            Assert(w.ResetsAt == midnight && w.StartedAt < DateTime.Now && w.Length.HasValue, "A UTC day counter did not reset at UTC midnight.");
        }

        private static void RunningPiFolders()
        {
            // A sandboxed run as seen in /proc: bwrap's own options, then Pi with its session folder.
            var sandboxed = new[] { "bwrap", "--ro-bind", "/", "/", "--tmpfs", "/home/u/.pi", "--setenv", "PI_CODING_AGENT_DIR", "/work/job/agent",
                                    "/home/u/.npm-global/bin/pi", "--provider", "openrouter", "--session-dir", "/work/job/sessions", "-p", "Continue" };
            var folders = RunningAgents.PiFolders(sandboxed, null).ToList();
            Assert(folders.Contains("/work/job/sessions") && folders.Contains("/work/job/agent/sessions") && folders.Count == 2, "Sandboxed Pi folders were not read.");
            // Pi rewrites its process title to "pi"; its environment still names the folder.
            var env = new Dictionary<string, string> { { "PI_CODING_AGENT_SESSION_DIR", "/data/pi" } };
            Assert(RunningAgents.PiFolders(new[] { "pi" }, env).Single() == "/data/pi", "The session folder in the environment was not read.");
            Assert(RunningAgents.PiFolders(new[] { "node", @"C:\npm\node_modules\@earendil-works\pi-coding-agent\dist\cli.js", "--session-dir=D:\\runs" }, null).Single() == @"D:\runs", "A Windows Pi command line was not read.");
            Assert(!RunningAgents.PiFolders(new[] { "python3", "worker.py", "--session-dir", "/tmp/x" }, env).Any(), "A process that is not Pi named a folder.");
            Assert(RunningAgents.FromWsl(@"\\wsl.localhost\Ubuntu", "/home/u/x") == @"\\wsl.localhost\Ubuntu\home\u\x", "Wrong WSL path.");
            Assert(RunningAgents.FromWsl(@"\\wsl.localhost\Ubuntu", "/mnt/d/runs/a") == @"D:\runs\a", "Wrong path on a Windows drive.");
        }

        private static void PiSessionsByService()
        {
            string file = Path.Combine(Settings.TestFolder, "pi.jsonl");
            File.WriteAllText(file, "{\"type\":\"session\",\"version\":3,\"cwd\":\"/w\"}\n"
                + "{\"type\":\"model_change\",\"provider\":\"openrouter\",\"modelId\":\"openai/gpt-6-luna:free\"}\n"
                + "{\"type\":\"message\",\"message\":{\"role\":\"user\",\"content\":\"Hello\"}}\n");
            var found = typeof(CodingAgents).GetMethod("PiFile", Private).Invoke(null, new object[] { new FileInfo(file) });
            Assert((string)found.GetType().GetField("Provider").GetValue(found) == "openrouter", "The Pi provider was not read.");

            var local = new ProviderState { Id = "local", Models = new List<LocalModel>() };
            local.Sessions.Add(new Session { Kind = "Pi · WSL", Provider = "openrouter", Status = "busy" });
            local.Sessions.Add(new Session { Kind = "Pi · WSL", Provider = "nvidia-nim", Status = "idle" });
            local.Sessions.Add(new Session { Kind = "Pi", Provider = "anthropic", Status = "idle" });
            local.Sessions[2].Status = "busy";
            var claude = new ProviderState { Id = "claude" };
            var snap = new Snapshot();
            snap.Providers.Add(claude);
            snap.Providers.Add(local);
            Collector.PlaceAgentSessions(snap);
            Assert(claude.Sessions.Count == 1 && claude.Running && claude.Busy == 1, "The Anthropic session did not move to the Claude card.");
            // Providers whose service has no card shown keep their sessions with the agents.
            Assert(local.Sessions.Count == 2 && local.Sessions.All(x => x.Provider != "anthropic"), "Sessions without a card were moved.");
        }

        private static void AntigravitySessions()
        {
            string home = Path.Combine(Settings.TestFolder, "agy-home"), root = Path.Combine(home, @".gemini\antigravity-cli");
            Func<int, byte[], byte[]> field = (number, bytes) => new[] { (byte)(number << 3 | 2), (byte)bytes.Length }.Concat(bytes).ToArray();
            Func<int, byte[], byte[]> wide = (number, bytes) => new[] { (byte)(number << 3 & 0x7f | 0x80 | 2), (byte)(number >> 4), (byte)bytes.Length }.Concat(bytes).ToArray();
            // executor_metadata as agy 1.4 writes it: the model at 10.1.28, after fields of other kinds that must be skipped.
            Func<string, string> executor = model => BitConverter.ToString(new byte[] { 0x08, 0x96, 0x01 }.Concat(field(2, Encoding.UTF8.GetBytes("x")))
                .Concat(field(10, new byte[] { 0x18, 0x01 }.Concat(field(1, wide(27, Encoding.UTF8.GetBytes("skills")).Concat(wide(28, Encoding.UTF8.GetBytes(model))).ToArray())).ToArray()))
                .ToArray()).Replace("-", "");
            Func<double, string> ago = minutes => DateTime.UtcNow.AddMinutes(-minutes).ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture) + "+00:00";

            using (var db = new HistoryDatabase(Path.Combine(root, "conversation_summaries.db")))
            {
                // agy's own definition, so that the query is checked against every column it names.
                db.Execute("CREATE TABLE `conversation_summaries` (`conversation_id` text,`title` text NOT NULL DEFAULT \"\",`preview` text NOT NULL DEFAULT \"\",`step_count` integer NOT NULL DEFAULT 0,`last_modified_time` datetime NOT NULL,`workspace_uris` text NOT NULL,`status` text NOT NULL DEFAULT \"\",`source` text NOT NULL DEFAULT \"\",`project_id` text NOT NULL DEFAULT \"\",`agent_name` text NOT NULL DEFAULT \"\",`parent_conversation_id` text NOT NULL DEFAULT \"\",`nesting_depth` integer NOT NULL DEFAULT 0,`battle_id` text NOT NULL DEFAULT \"\",`winning_conversation_id` text NOT NULL DEFAULT \"\",`not_fully_idle` numeric NOT NULL DEFAULT false,`killed` numeric NOT NULL DEFAULT false,`last_user_input_time` datetime NOT NULL,`last_user_input_step_index` integer NOT NULL DEFAULT -1,`app_data_dir` text NOT NULL DEFAULT \"\",`raw_summary` blob,`group_id` text NOT NULL DEFAULT \"\",PRIMARY KEY (`conversation_id`))");
                Action<string, string, string, string, string> add = (id, title, status, modified, parent) => db.Execute(
                    "INSERT INTO conversation_summaries (conversation_id, title, last_modified_time, workspace_uris, status, parent_conversation_id, last_user_input_time) VALUES (?, ?, ?, ?, ?, ?, ?)",
                    id, title, modified, "[\"file:///home/u/my%20app\"]", status, parent, modified);
                add("busy", "Fix the pill", "CASCADE_RUN_STATUS_RUNNING", ago(1), "");
                add("idle", "Review the README", "CASCADE_RUN_STATUS_IDLE", ago(5), "");
                add("child", "A subagent", "CASCADE_RUN_STATUS_RUNNING", ago(1), "busy");
                add("old", "Yesterday's work", "CASCADE_RUN_STATUS_IDLE", ago(120), "");
                add("empty", "", "CASCADE_RUN_STATUS_IDLE", "0001-01-01 00:00:00+00:00", "");
            }
            using (var db = new HistoryDatabase(Path.Combine(root, @"conversations\busy.db")))
            {
                db.Execute("CREATE TABLE `executor_metadata` (`idx` integer,`data` blob,PRIMARY KEY (`idx`))");
                db.Execute("INSERT INTO executor_metadata VALUES (0, X'" + executor("claude-sonnet-4-6") + "'), (1, X'" + executor("gemini-3.8-flash-high") + "')");
            }

            // Readers that follow environment variables or running processes may add sessions from this PC.
            var sessions = new CodingAgents(Settings.Current).ScanHome(new Probe(Settings.Current), home).Where(x => x.Kind == "Antigravity CLI").ToList();
            Assert(sessions.Count == 2, "Subagents, old or never-run conversations were listed: " + sessions.Count);
            var busy = sessions[0];
            Assert(busy.Title == "Fix the pill" && busy.Status == "busy" && busy.Model == "gemini-3.8-flash-high", "The running conversation was misread: " + busy.Model);
            var idle = sessions[1];
            Assert(idle.Title == "Review the README" && idle.Status == "idle" && idle.Model == null, "The idle conversation was misread.");
            Assert(Math.Abs((DateTime.Now - busy.Updated).TotalMinutes - 1) < 0.1, "The last change was not read as UTC.");
            // agy runs only on the Google AI plan: its sessions move to the Antigravity card when it is shown.
            Assert(sessions.All(x => x.Provider == "google-antigravity"), "An Antigravity CLI session does not name its service.");
            var local = new ProviderState { Id = "local", Sessions = sessions.ToList() };
            var antigravity = new ProviderState { Id = "antigravity" };
            var snap = new Snapshot();
            snap.Providers.Add(local);
            snap.Providers.Add(antigravity);
            Collector.PlaceAgentSessions(snap);
            Assert(antigravity.Sessions.Count == 2 && antigravity.Running && local.Sessions.Count == 0, "Antigravity CLI sessions stayed off the Antigravity card.");
            Assert(CodingAgents.ProtoText(new byte[] { 0x52, 0x09, 0x0a, 0x01 }, 10, 1) == null, "A truncated message gave a value.");
        }

        private static void FreeModelList()
        {
            Func<string, string, string, string, object> model = (id, prompt, completion, expires) => new Dictionary<string, object>
            {
                { "id", id }, { "name", id }, { "context_length", 262144 }, { "expiration_date", expires },
                { "pricing", new Dictionary<string, object> { { "prompt", prompt }, { "completion", completion } } },
                { "architecture", new Dictionary<string, object> { { "input_modalities", new ArrayList { "text", "image" } } } },
                { "supported_parameters", new ArrayList { "tools", "temperature" } },
            };
            string later = DateTime.Today.AddDays(30).ToString("yyyy-MM-dd"), soon = DateTime.Today.ToString("yyyy-MM-dd");
            // A media generator with zero token prices, like Google Lyria, is not a free chat model.
            var audio = (Dictionary<string, object>)model("g/lyria", "0", "0", null);
            audio["architecture"] = new Dictionary<string, object> { { "output_modalities", new ArrayList { "text", "audio" } } };
            // Experiential Labs lists models without prices as an empty pricing object: unknown, not free.
            var unpriced = (Dictionary<string, object>)model("x/unpriced", null, null, null);
            unpriced["pricing"] = new Dictionary<string, object>();
            var doc = new Dictionary<string, object> { { "data", new ArrayList {
                model("b/open:free", "0", "0", null), model("a/ending:free", "0", "0", later), model("c/today:free", "0", "0", soon),
                model("d/expired:free", "0", "0", DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd")),
                model("e/paid", "0.000001", "0.000002", null), model("openrouter/free", "0", "0", null), audio, unpriced } } };
            var list = FreeModels.Parse(doc, null);
            Assert(list != null && list.Count == 3, "Wrong number of free models.");
            Assert(list[0].Id == "c/today:free" && list[1].Id == "a/ending:free" && list[2].Id == "b/open:free", "Free models are not ordered by expiry.");
            Assert(list[0].Tools && !list[0].Reasoning && list[0].Inputs == "text, image", "Free model features were not read.");
            Assert(FreeModels.Line(list[0]).Contains(Ui.Tokens(262144)) && FreeModels.Line(list[0]).Contains("free until today"), "Free model line misses context or expiry.");
            Assert(FreeModels.Context(1048576) == "1M" && FreeModels.Context(1000000) == "1M", "Wrong context format.");
        }
    }
}
