using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace AIMeter
{
    /// <summary>The Token Plan rows of the Xiaomi MiMo card (providers\mimo.json) against the endpoint's answer shape, and the keys the MiMo Code CLI keeps.</summary>
    internal static class MimoTokenPlanTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("The Token Plan rows of the MiMo card map to credits with their window, reset and no money", PlanCredits);
            test("Each cluster's tp- key is found under its own id, with its address beside it, and a pay-as-you-go key is never used", ClusterKeys);
            test("The cluster address is one of the service's three, so a key is never sent elsewhere", ClusterAllowlist);
            test("A key pattern skips an invalid discovered key and accepts a later alias", PatternSkipsInvalidKeys);
            test("An address beside a found plan key goes only with that key, not with one saved in Settings", BesideFollowsKey);
            test("Without a pay-as-you-go key the Token Plan rows still show, without the notice", NoMainKey);
            test("With a pay-as-you-go key saved and no plan key, no Token Plan cluster is asked and the slot is offered", MainKeyOnly);
            test("Each key reaches only its own host", SplitCredentials);
            test("A refused Token Plan request shows no rows and offers its slot", RefusedPlanKey);
            test("A Token Plan request without its cluster address is not sent", MissingBaseAddress);
            test("A Token Plan key is never taken for the pay-as-you-go key", KeyTypes);
            test("A refused pay-as-you-go key keeps its notice beside the Token Plan", RefusedMainKey);
            test("Removing the pay-as-you-go key drops its spending and budget from the plan-only card", RemovedMainKeyDropsSpending);
            test("Without a main key, an additional request on a key saved beside it is not sent", NoMainReadingForSavedSideKey);
            test("A changed cluster address is asked at once, whatever an earlier refusal blocked", ChangedAddressAsksAgain);
            test("Each row keeps its own account when either key changes", AccountsFollowTheirOwnKeys);
            test("A Token Plan rate limit does not back off the pay-as-you-go requests", PlanRateLimitStaysWithPlan);
            test("The MiMo card keeps its budget row beside all eight account rows", CardKeepsBudgetRow);
            test("Cached rows of an additional request end at their reset", CachedRowsEndAtReset);
            test("A saved plan key finds its own cluster's address when the file lists another cluster first", SavedKeyFindsOwnCluster);
            test("A plan-only card whose Token Plan failed says what the plan needs, not a pay-as-you-go key", PlanFailureNotice);
            test("A changed pay-as-you-go key keeps the Token Plan's cached rows through its own backoff", MainKeyChangeKeepsPlanCache);
            test("A changed Token Plan key starts with a clean backoff after a rate limit", ChangedPlanKeyAfterRateLimit);
        }

        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;

        /// <summary>The endpoint's answer shape, with a moving period so the fetch tests never expire.</summary>
        private static readonly DateTime SampleStart = DateTime.UtcNow.Date.AddDays(-4).AddHours(9).AddMinutes(15).AddSeconds(55);
        private static readonly DateTime SampleEnd = DateTime.UtcNow.Date.AddDays(27).AddHours(23).AddMinutes(59).AddSeconds(59);
        private static readonly string Sample =
            "{\"object\":\"token_plan\",\"plan_code\":\"lite\",\"period\":{\"start_at\":\"" + Stamp(SampleStart) + "\",\"end_at\":\"" + Stamp(SampleEnd) + "\"}," +
            "\"quota\":{\"total_credits\":4100000000,\"used_credits\":0,\"remaining_credits\":4100000000},\"auto_renew\":true,\"claw_enabled\":false}";

        private static string Stamp(DateTime value) { return value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); }

        /// <summary>A balance answer beside a day of usage, so the pay-as-you-go half of the card yields its rows.</summary>
        private const string PaygAnswer =
            "{\"balance_infos\":[{\"currency\":\"USD\",\"gift_balance\":\"0.00\",\"total_available\":\"2.72\"}]," +
            "\"data\":[{\"date\":\"2026-12-18\",\"resource_type\":\"model\",\"currency\":\"USD\",\"consumed_amount\":\"1.250000\",\"request_count\":10,\"total_tokens\":12000}]}";

        private static readonly string[] Clusters = { "ams", "sgp", "cn" };

        /// <summary>The only addresses the definition accepts for the cluster, as its "pattern" says.</summary>
        private const string Allowlist = "^https://token-plan-(?:ams|sgp|cn)[.]xiaomimimo[.]com/v1$";

        private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

        private static ServiceDefinition Definition()
        {
            string repository = Environment.GetEnvironmentVariable("AIMETER_REPOSITORY") ?? Environment.CurrentDirectory;
            return ServiceDefinition.FromJson(File.ReadAllText(Path.Combine(repository, @"providers\mimo.json"), Encoding.UTF8), "test");
        }

        /// <summary>Map the sample through the Token Plan entry, the third of the card's additional requests.</summary>
        private static Usage MapPlan(string answer)
        {
            var d = Definition();
            var block = Json.Items(d.Raw, "more").ToList()[2];
            Assert(Json.Str(block, "key") == "plan", "The Token Plan entry is not the third additional request.");
            return (Usage)typeof(DefinedProvider).GetMethod("Map", Private).Invoke(new DefinedProvider(d), new object[] { Json.ParseAny(answer), block });
        }

        /// <summary>The sample with the quota figures replaced, to tell the used, limit and remaining paths apart.</summary>
        private static string SampleWith(string used, string remaining)
        {
            return Sample
                .Replace("\"used_credits\":0", "\"used_credits\":" + used)
                .Replace("\"remaining_credits\":4100000000", "\"remaining_credits\":" + remaining);
        }

        private static void PlanCredits()
        {
            var w = MapPlan(Sample).Windows.Single(x => x.Label == "Plan credits");
            Assert(Math.Abs(w.Used) < 1e-9, "Full credits did not map to an empty bar.");
            Assert(Math.Abs(MapPlan(SampleWith("2050000000", "2050000000")).Windows.Single(x => x.Label == "Plan credits").Used - 50) < 1e-6,
                "The used credits were not read against the plan's total.");
            Assert(Math.Abs(MapPlan(Sample.Replace("\"used_credits\":0,", "").Replace("\"remaining_credits\":4100000000", "\"remaining_credits\":1025000000")).Windows.Single(x => x.Label == "Plan credits").Used - 75) < 1e-6,
                "The remaining credits were not read when used is left out.");
            // The timestamps are UTC with a space instead of "T" (yyyy-MM-dd HH:mm:ss); a local reading shifts them.
            Assert(w.StartedAt.HasValue && w.StartedAt.Value.ToUniversalTime() == SampleStart,
                "The period's start was not read as UTC.");
            Assert(w.ResetsAt.HasValue && w.ResetsAt.Value.ToUniversalTime() == SampleEnd,
                "The period's end was not read as the UTC reset.");
            Assert(w.Spent == null, "The credits row became money.");
            // Without a currency the bar is a percentage only: the credit figures are the two count rows beside it.
            var all = MapPlan(Sample).Windows;
            var left = all.Single(x => x.Label == "Credits left");
            var total = all.Single(x => x.Label == "Monthly credits");
            Assert(all.Count == 3 && left.NoBar && total.NoBar && left.AmountUnit == UsageWindow.CountPrefix + "credits" && total.AmountUnit == UsageWindow.CountPrefix + "credits",
                "The credit figures are not two counts beside the bar.");
            Assert(Math.Abs(left.Amount.Value - 4100000000d) < 1d && Math.Abs(total.Amount.Value - 4100000000d) < 1d, "The credit counts were not read.");
            Assert(all.All(x => x.StartedAt.HasValue && x.StartedAt.Value.ToUniversalTime() == SampleStart
                    && x.ResetsAt.HasValue && x.ResetsAt.Value.ToUniversalTime() == SampleEnd),
                "A credit row can outlive the plan period because it has no reset.");

            // The credits are counts of the merged card: they stay out of the MCP spend report.
            var state = new ProviderState { Id = "mimo", Name = "Xiaomi MiMo", Usage = MapPlan(Sample) };
            var spend = (List<object>)typeof(McpServer).GetMethod("Spend", Private).Invoke(null, new object[] { new[] { state } });
            Assert(spend.Count == 0, "The credits were reported as money.");
        }

        private static string PayAsYouGoKey { get { return "sk-" + new string('9', 48); } }

        private static string TokenPlanKey(string cluster) { return "tp-" + cluster + new string('2', 45); }

        private static string ClusterBase(string cluster) { return "https://token-plan-" + cluster + ".xiaomimimo.com/v1"; }

        /// <summary>The CLI's credentials file with the pay-as-you-go key and one Token Plan entry, as MiMo Code keeps them.</summary>
        private static string AuthJson(string id, string key, string baseUrl)
        {
            return "{\"xiaomi\":{\"type\":\"api\",\"key\":\"" + PayAsYouGoKey + "\",\"metadata\":{\"uid\":\"u-payg\",\"base_url\":\"https://api.xiaomimimo.com/v1\"}},"
                + "\"" + id + "\":{\"type\":\"api\",\"key\":\"" + key + "\",\"metadata\":{\"uid\":\"u-" + id + "\",\"base_url\":\"" + baseUrl + "\"}}}";
        }

        /// <summary>A fake home with the given files; never the real one.</summary>
        private static string Home(params string[] pathsAndContents)
        {
            string home = Path.Combine(Settings.Folder, "mimocode-home-" + Guid.NewGuid().ToString("N"));
            for (int i = 0; i + 1 < pathsAndContents.Length; i += 2)
            {
                string file = Path.Combine(home, pathsAndContents[i]);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, pathsAndContents[i + 1], new UTF8Encoding(false));
            }
            return home;
        }

        /// <summary>Turn key discovery off, so no test reads a key of the machine it runs on.</summary>
        private sealed class WithoutDiscovery : IDisposable
        {
            private readonly bool findKeys;
            public WithoutDiscovery() { findKeys = Settings.Current.FindKeys; Settings.Current.FindKeys = false; }
            public void Dispose() { Settings.Current.FindKeys = findKeys; }
        }

        private static void ClearOffers()
        {
            lock (DefinedProvider.NeedsExtraKey)
            {
                DefinedProvider.NeedsExtraKey.Remove("mimo.plan");
                DefinedProvider.NeedsExtraKey.Remove("mimo.base");
            }
        }

        private static void ClusterKeys()
        {
            var agent = Agents.Get("mimocode");
            Assert(agent != null && agent.Name == "MiMo Code" && agent.Order == 50 && agent.Dispatch == null
                && agent.Folders.SequenceEqual(new[] { @".local\share\mimocode", @".config\mimocode" })
                && agent.Keys.Count == 1 && agent.Keys[0].File == @".local\share\mimocode\auth.json" && agent.Keys[0].Path == "{id}.key",
                "The MiMo Code agent did not load in the minimal shape.");
            var d = Definition();
            var planIds = ServiceDefinition.Strings(Json.Obj(Json.Obj(d.Raw, "keys"), "plan"), "ids");
            foreach (var cluster in Clusters)
            {
                string id = "xiaomi-token-plan-" + cluster;
                string tp = TokenPlanKey(cluster);
                var found = KeyFinder.SearchAll(d, planIds, null, Home(@".local\share\mimocode\auth.json", AuthJson(id, tp, ClusterBase(cluster))), true).First();
                Assert(found.Key == tp && found.Alias == id && found.Source.StartsWith("MiMo Code"), "The cluster's tp- key was not found.");
                Assert(KeyFinder.Beside(found, "metadata.base_url", null) == ClusterBase(cluster),
                    "The key was not paired with the cluster address stored beside it.");
            }

            // A file with only the pay-as-you-go key: the plan slot must not take it.
            string only = Home(@".local\share\mimocode\auth.json",
                "{\"xiaomi\":{\"type\":\"api\",\"key\":\"" + PayAsYouGoKey + "\",\"metadata\":{\"uid\":\"u\",\"base_url\":\"https://api.xiaomimimo.com/v1\"}}}");
            Assert(!KeyFinder.SearchAll(d, planIds, null, only, true).Any(), "A pay-as-you-go key was taken for the Token Plan.");

            // With the agent definition, the same file also serves the pay-as-you-go half of the card.
            var skFound = KeyFinder.SearchAll(d, Home(@".local\share\mimocode\auth.json",
                AuthJson("xiaomi-token-plan-ams", TokenPlanKey("ams"), ClusterBase("ams"))), true).First();
            Assert(skFound.Key == PayAsYouGoKey && skFound.Alias == "xiaomi", "The pay-as-you-go key in the CLI's file was not found.");
        }

        private static void ClusterAllowlist()
        {
            var d = Definition();
            var spec = Json.Obj(Json.Obj(d.Raw, "keys"), "base");
            foreach (var cluster in Clusters)
                Assert(ServiceDefinition.SlotText(spec, ClusterBase(cluster)) == ClusterBase(cluster), "A cluster's own address was refused: " + cluster);
            string[] outside = { "https://token-plan-ams.xiaomimimo.com.evil.example/v1", "https://evil.example/v1",
                                 "http://token-plan-ams.xiaomimimo.com/v1", "https://token-plan-ams.xiaomimimo.com/v1/extra",
                                 "https://token-plan-ams.xiaomimimo.com/v1/", "https://api.xiaomimimo.com/v1", "" };
            foreach (var url in outside)
                Assert(ServiceDefinition.SlotText(spec, url) == null, "An address outside the three clusters was accepted: " + url);

            // The address a credentials file stores beside the key passes the same allowlist, so a tampered file cannot
            // have the key sent elsewhere.
            var planIds = ServiceDefinition.Strings(Json.Obj(Json.Obj(d.Raw, "keys"), "plan"), "ids");
            var tampered = KeyFinder.SearchAll(d, planIds, null, Home(@".local\share\mimocode\auth.json",
                AuthJson("xiaomi-token-plan-ams", TokenPlanKey("ams"), "https://evil.example/v1")), true).First();
            Assert(tampered.Key == TokenPlanKey("ams") && DefinedProvider.FoundBeside(d, spec, null, tampered) == null,
                "A key was paired with an address outside the service's clusters.");
            var own = KeyFinder.SearchAll(d, planIds, null, Home(@".local\share\mimocode\auth.json",
                AuthJson("xiaomi-token-plan-sgp", TokenPlanKey("sgp"), ClusterBase("sgp"))), true).First();
            Assert(DefinedProvider.FoundBeside(d, spec, null, own) == ClusterBase("sgp"), "A cluster's address was refused beside its key.");
        }

        private static void PatternSkipsInvalidKeys()
        {
            var d = Definition();
            string json = "{\"xiaomi\":{\"type\":\"api\",\"key\":\"" + TokenPlanKey("ams") + "\"},"
                + "\"mimo\":{\"type\":\"api\",\"key\":\"" + PayAsYouGoKey + "\"},"
                + "\"xiaomi-token-plan-ams\":{\"type\":\"api\",\"key\":\"" + PayAsYouGoKey + "\",\"metadata\":{\"base_url\":\"" + ClusterBase("ams") + "\"}},"
                + "\"xiaomi-token-plan-sgp\":{\"type\":\"api\",\"key\":\"" + TokenPlanKey("sgp") + "\",\"metadata\":{\"base_url\":\"" + ClusterBase("sgp") + "\"}}}";
            string home = Home(@".local\share\mimocode\auth.json", json);

            var mainIds = ServiceDefinition.Strings(d.Auth, "ids").ToList();
            var main = KeyFinder.SearchAccepted(d, mainIds, ServiceDefinition.Strings(d.Auth, "env"), home, false,
                key => ServiceDefinition.SlotText(d.Auth, key));
            Assert(main != null && main.Key == PayAsYouGoKey && main.Alias == "mimo",
                "The main key pattern rejected the first alias instead of accepting a later pay-as-you-go key.");

            var planSpec = Json.Obj(Json.Obj(d.Raw, "keys"), "plan");
            var planIds = ServiceDefinition.Strings(planSpec, "ids").ToList();
            var plan = KeyFinder.SearchAccepted(d, planIds, null, home, false, key => ServiceDefinition.SlotText(planSpec, key));
            Assert(plan != null && plan.Key == TokenPlanKey("sgp") && plan.Alias == "xiaomi-token-plan-sgp",
                "The plan key pattern rejected the first alias instead of accepting a later Token Plan key.");
            Assert(KeyFinder.Beside(plan, "metadata.base_url", null) == ClusterBase("sgp"),
                "The accepted key lost the cluster address stored beside it.");
        }

        private static void BesideFollowsKey()
        {
            var d = Definition();
            var spec = Json.Obj(Json.Obj(d.Raw, "keys"), "base");
            var found = KeyFinder.SearchAll(d, ServiceDefinition.Strings(Json.Obj(Json.Obj(d.Raw, "keys"), "plan"), "ids"), null,
                Home(@".local\share\mimocode\auth.json", AuthJson("xiaomi-token-plan-ams", TokenPlanKey("ams"), ClusterBase("ams"))), true).First();
            Assert(DefinedProvider.FoundBeside(d, spec, null, found) == ClusterBase("ams"), "The address was not read beside the key that is sent.");
            // A key of another cluster saved in Settings: the address beside the found key belongs to another key.
            Assert(DefinedProvider.FoundBeside(d, spec, TokenPlanKey("sgp"), found) == null,
                "The address beside a found key was taken for another key saved in Settings.");
            Assert(DefinedProvider.FoundBeside(d, spec, TokenPlanKey("ams"), found) == ClusterBase("ams"),
                "The address was refused beside the very key that is saved.");

            // The slot the requests fill: the saved plan key is its own credential, and no address is invented for it.
            using (new WithoutDiscovery())
            {
                ApiKeys.Save("mimo.plan", TokenPlanKey("sgp"));
                try
                {
                    Assert(DefinedProvider.SlotValueOf(d, "plan") == TokenPlanKey("sgp"), "The saved plan key was not the slot's value.");
                    Assert(DefinedProvider.SlotValueOf(d, "base") == null, "An address was invented although no cluster is saved or in use.");
                }
                finally { ApiKeys.Remove("mimo.plan"); }
            }
        }

        /// <summary>The merged definition with the pay-as-you-go endpoints at the loopback server; the cluster allowlist is
        /// left out of the copy that reaches the fixture, as ClusterAllowlist checks the shipped one.</summary>
        private static DefinedProvider Provider(string balanceUrl)
        {
            string repository = Environment.GetEnvironmentVariable("AIMETER_REPOSITORY") ?? Environment.CurrentDirectory;
            string json = File.ReadAllText(Path.Combine(repository, @"providers\mimo.json"), Encoding.UTF8)
                .Replace("https://api.xiaomimimo.com", balanceUrl)
                .Replace("\"pattern\": \"" + Allowlist + "\",", "");
            return new DefinedProvider(ServiceDefinition.FromJson(json, "test"));
        }

        private static object Raw(DefinedProvider p) { return typeof(DefinedProvider).GetField("D", Private).GetValue(p); }

        private static Usage Live(DefinedProvider p) { return (Usage)typeof(DefinedProvider).GetField("live", Private).GetValue(p); }

        private static string Problem(DefinedProvider p) { return (string)typeof(DefinedProvider).GetField("problem", Private).GetValue(p); }

        private static string ProblemFix(DefinedProvider p) { return (string)typeof(DefinedProvider).GetField("problemFix", Private).GetValue(p); }

        /// <summary>Call an MCP tool and return its structuredContent.</summary>
        private static Dictionary<string, object> McpCall(McpServer server, string name)
        {
            var reply = Json.Parse(server.Handle("{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"tools/call\",\"params\":{\"name\":\"" + name + "\",\"arguments\":{}}}"));
            return Json.Obj(Json.Obj(reply, "result"), "structuredContent");
        }

        private static object Spend(DefinedProvider p) { return typeof(DefinedProvider).GetField("spend", Private).GetValue(p); }

        private static ProviderState Collect(DefinedProvider p)
        {
            // Keep collection from scanning the real agent sessions on the machine running the tests.
            typeof(AgentCosts).GetField("scannedAt", Private).SetValue(null, DateTime.Now);
            return p.Collect(new Probe(Settings.Current) { AllowNetwork = false });
        }

        /// <summary>Fetch takes the request alone on older sources, and the token and sign-in reading on newer ones.</summary>
        private static void Fetch(DefinedProvider p, object token)
        {
            var fetch = typeof(DefinedProvider).GetMethod("Fetch", Private);
            var args = new object[fetch.GetParameters().Length];
            args[0] = Json.Obj(((ServiceDefinition)Raw(p)).Raw, "request");
            if (args.Length > 1) args[1] = token;
            fetch.Invoke(p, args);
        }

        private static string Token(DefinedProvider p) { return (string)typeof(DefinedProvider).GetMethod("Token", Private).Invoke(p, null); }

        private static void KeyTypes()
        {
            using (var server = new Recorder(PaygAnswer))
            using (new WithoutDiscovery())
            {
                var p = Provider(server.Url);
                ApiKeys.Save("mimo", TokenPlanKey("ams"));
                try
                {
                    Assert(Token(p) == null, "A Token Plan key was taken for the pay-as-you-go key.");
                    Fetch(p, null);
                    lock (server.Requests) Assert(server.Requests.Count == 0, "A Token Plan key reached the pay-as-you-go endpoints.");
                    ApiKeys.Save("mimo", PayAsYouGoKey);
                    Assert(Token(p) == PayAsYouGoKey, "The pay-as-you-go key was not accepted.");
                }
                finally { ApiKeys.Remove("mimo"); }
            }
        }

        private static void RefusedMainKey()
        {
            ClearOffers();
            int paygStatus = 200;
            using (var payg = new Recorder(PaygAnswer, r => paygStatus))
            using (var plan = new Recorder(Sample))
            using (new WithoutDiscovery())
            {
                Settings.Current.Budgets["mimo"] = "10|month";
                ApiKeys.Save("mimo", PayAsYouGoKey);
                ApiKeys.Save("mimo.plan", TokenPlanKey("ams"));
                ApiKeys.Save("mimo.base", plan.Url + "/v1");
                try
                {
                    var p = Provider(payg.Url);
                    Fetch(p, Token(p));
                    Assert(Spend(p) != null && Live(p).Windows.Count == 8 && Collect(p).Usage.Windows.Any(w => w.Budget),
                        "The fixture did not start with both accounts, pay-as-you-go spending and a budget.");

                    paygStatus = 401;
                    Fetch(p, Token(p));
                    var live = Live(p);
                    Assert(live != null && live.Windows.Count == 3 && live.Windows[0].Label == "Plan credits",
                        "A refused pay-as-you-go key hid the Token Plan.");
                    Assert(Spend(p) == null, "The refused pay-as-you-go key left its old spending on the plan-only card.");
                    Assert(Problem(p) != null && Problem(p).Contains("not accepted"), "The pay-as-you-go refusal was cleared by the plan rows.");
                    var state = Collect(p);
                    Assert(state.Usage != null && state.Usage.Windows.Count == 3 && !state.Usage.Windows.Any(w => w.Budget)
                            && state.Notice == L.T(Problem(p)) && state.NeedsLogin,
                        "The plan rows hid the refusal, kept the old budget or produced a false Connected status.");
                    var snap = new Snapshot(); snap.Providers.Add(state);
                    var suggested = (IList)McpCall(new McpServer(() => snap, () => false), "suggest_service")["services"];
                    Assert(suggested.OfType<Dictionary<string, object>>().Any(s => Json.Str(s, "service") == "mimo"),
                        "A refused pay-as-you-go key hid the Token Plan from suggest_service.");
                    lock (plan.Requests) Assert(plan.Requests.Count == 2, "The Token Plan was not read beside both pay-as-you-go answers.");
                }
                finally
                {
                    ApiKeys.Remove("mimo");
                    ApiKeys.Remove("mimo.plan");
                    ApiKeys.Remove("mimo.base");
                    Settings.Current.Budgets.Remove("mimo");
                    ClearOffers();
                }
            }
        }

        private static void RemovedMainKeyDropsSpending()
        {
            ClearOffers();
            using (var payg = new Recorder(PaygAnswer))
            using (var plan = new Recorder(Sample))
            using (new WithoutDiscovery())
            {
                Settings.Current.Budgets["mimo"] = "10|month";
                ApiKeys.Save("mimo", PayAsYouGoKey);
                ApiKeys.Save("mimo.plan", TokenPlanKey("ams"));
                ApiKeys.Save("mimo.base", plan.Url + "/v1");
                try
                {
                    var p = Provider(payg.Url);
                    Fetch(p, Token(p));
                    Assert(Spend(p) != null && Collect(p).Usage.Windows.Any(w => w.Budget),
                        "The fixture did not start with pay-as-you-go spending and a budget.");

                    ApiKeys.Remove("mimo");
                    Fetch(p, null);
                    var live = Live(p);
                    Assert(live != null && live.Windows.Count == 3 && live.Windows.All(w => w.Account != null),
                        "Removing the pay-as-you-go key did not leave a plan-only card.");
                    Assert(Spend(p) == null, "The removed pay-as-you-go account left its spending on the plan-only card.");
                    var state = Collect(p);
                    Assert(!state.Usage.Windows.Any(w => w.Budget || w.Label.StartsWith("Spent", StringComparison.Ordinal)),
                        "The removed pay-as-you-go account left a spending row or budget bar on the plan-only card.");
                    Assert(state.Notice == null && !state.NeedsLogin, "A plan-only subscriber was asked for a pay-as-you-go key.");
                }
                finally
                {
                    ApiKeys.Remove("mimo");
                    ApiKeys.Remove("mimo.plan");
                    ApiKeys.Remove("mimo.base");
                    Settings.Current.Budgets.Remove("mimo");
                    ClearOffers();
                }
            }
        }

        /// <summary>A service whose additional request uses a key saved beside the main one, as OpenRouter's credits do.</summary>
        private const string SideKeyDefinition =
            "{\"id\":\"mimo-test-side\",\"name\":\"Side key\",\"auth\":{\"type\":\"key\"},\"request\":{\"url\":\"{0}/main\"}," +
            "\"more\":[{\"key\":\"management\",\"request\":{\"url\":\"{0}/credits\"}}],\"limits\":[{\"label\":\"Main\",\"percent\":\"p\"}]," +
            "\"keys\":{\"management\":{\"label\":\"Management key\"}}}";

        private static void NoMainReadingForSavedSideKey()
        {
            using (var server = new Recorder("{\"p\":10}"))
            using (new WithoutDiscovery())
            {
                var d = ServiceDefinition.FromJson(SideKeyDefinition.Replace("{0}", server.Url), "test");
                ApiKeys.Save("mimo-test-side.management", "sk-or-v1-admin-0123456789abcdef");
                try
                {
                    var p = new DefinedProvider(d);
                    Fetch(p, null);
                    lock (server.Requests) Assert(server.Requests.Count == 0, "Without a main key, a request went out with a key saved beside it.");
                }
                finally { ApiKeys.Remove("mimo-test-side.management"); }
            }
        }

        private static void ChangedAddressAsksAgain()
        {
            ClearOffers();
            using (var payg = new Recorder(PaygAnswer))
            using (var first = new Recorder("{\"error\":\"invalid_api_key\"}", r => 401))
            using (var second = new Recorder(Sample))
            using (new WithoutDiscovery())
            {
                ApiKeys.Save("mimo", PayAsYouGoKey);
                ApiKeys.Save("mimo.plan", TokenPlanKey("ams"));
                ApiKeys.Save("mimo.base", first.Url + "/v1");
                try
                {
                    var p = Provider(payg.Url);
                    Fetch(p, Token(p));
                    lock (first.Requests) Assert(first.Requests.Count == 1, "The first address was not asked.");
                    Fetch(p, Token(p));
                    lock (first.Requests) Assert(first.Requests.Count == 1, "A refused additional request was asked again at once.");
                    ApiKeys.Save("mimo.base", second.Url + "/v1");
                    Fetch(p, Token(p));
                    lock (second.Requests) Assert(second.Requests.Count == 1, "A changed address kept the refusal's backoff.");
                    Assert(Live(p).Windows.Count == 8, "The Token Plan rows did not return from the new address.");
                }
                finally
                {
                    ApiKeys.Remove("mimo");
                    ApiKeys.Remove("mimo.plan");
                    ApiKeys.Remove("mimo.base");
                    ClearOffers();
                }
            }
        }

        private static void AccountsFollowTheirOwnKeys()
        {
            using (var payg = new Recorder(PaygAnswer))
            using (var plan = new Recorder(Sample))
            using (new WithoutDiscovery())
            {
                ApiKeys.Save("mimo", PayAsYouGoKey);
                var p = Provider(payg.Url);
                Func<UsageWindow, bool> planRow = w => w.Label == "Plan credits" || w.Label == "Credits left" || w.Label == "Monthly credits";
                try
                {
                    string paygScope = SpendTracker.Scope("mimo", PayAsYouGoKey, "");
                    Fetch(p, Token(p));
                    Assert(Live(p).Identity == paygScope && Live(p).Windows.All(w => w.Account == paygScope),
                        "The pay-as-you-go rows do not have their own account identity.");

                    ApiKeys.Save("mimo.plan", TokenPlanKey("ams"));
                    ApiKeys.Save("mimo.base", plan.Url + "/v1");
                    Fetch(p, Token(p));
                    var both = Live(p);
                    string amsScope = SpendTracker.Scope("mimo", TokenPlanKey("ams"), "");
                    Assert(both.Identity == paygScope && both.Windows.Count == 8 && both.Windows.Count(planRow) == 3,
                        "The card identity still joins the two accounts instead of scoping each row.");
                    Assert(both.Windows.Where(w => !planRow(w)).All(w => w.Account == paygScope)
                            && both.Windows.Where(planRow).All(w => w.Account == amsScope),
                        "Adding the Token Plan changed the pay-as-you-go rows' account.");

                    ApiKeys.Save("mimo.plan", TokenPlanKey("sgp"));
                    Fetch(p, Token(p));
                    var other = Live(p);
                    string sgpScope = SpendTracker.Scope("mimo", TokenPlanKey("sgp"), "");
                    Assert(other.Identity == paygScope && other.Windows.Where(w => !planRow(w)).All(w => w.Account == paygScope),
                        "Changing the Token Plan key reset the pay-as-you-go rows' identity.");
                    Assert(other.Windows.Where(planRow).All(w => w.Account == sgpScope) && other.Windows.All(w => w.Account != amsScope),
                        "Changing the Token Plan key kept the first plan account's identity.");
                }
                finally
                {
                    ApiKeys.Remove("mimo");
                    ApiKeys.Remove("mimo.plan");
                    ApiKeys.Remove("mimo.base");
                }
            }
        }

        private static void PlanRateLimitStaysWithPlan()
        {
            NetworkBackoff.Clear();
            ClearOffers();
            using (var payg = new Recorder(PaygAnswer))
            using (var plan = new Recorder(Sample, path => 429))
            using (new WithoutDiscovery())
            {
                ApiKeys.Save("mimo", PayAsYouGoKey);
                ApiKeys.Save("mimo.plan", TokenPlanKey("ams"));
                ApiKeys.Save("mimo.base", plan.Url + "/v1");
                try
                {
                    var p = Provider(payg.Url);
                    Fetch(p, Token(p));
                    lock (payg.Requests) Assert(payg.Requests.Count == 3, "The pay-as-you-go fixture was not read.");
                    lock (plan.Requests) Assert(plan.Requests.Count == 1, "The Token Plan rate-limit fixture was not read.");
                    Assert(NetworkBackoff.Ready("mimo"), "A Token Plan 429 backed off the whole MiMo service.");

                    Fetch(p, Token(p));
                    lock (payg.Requests) Assert(payg.Requests.Count == 6, "The Token Plan 429 stopped the pay-as-you-go requests.");
                    lock (plan.Requests) Assert(plan.Requests.Count == 1, "The Token Plan ignored its own rate-limit backoff.");
                }
                finally
                {
                    ApiKeys.Remove("mimo");
                    ApiKeys.Remove("mimo.plan");
                    ApiKeys.Remove("mimo.base");
                    NetworkBackoff.Clear();
                    ClearOffers();
                }
            }
        }

        private static void CardKeepsBudgetRow()
        {
            var p = new ProviderState { Id = "mimo", Name = "Xiaomi MiMo", Usage = new Usage { Source = "live", At = DateTime.Now } };
            string[] labels = { "Balance", "API usage this month (UTC)", "Requests this month", "Tokens this month",
                "API usage today (UTC)", "Plan credits", "Credits left", "Monthly credits" };
            foreach (string label in labels)
                p.Usage.Windows.Add(new UsageWindow { Label = label, Short = "m", NoBar = true, RightText = "1", ResetsAt = DateTime.Now.AddDays(2) });
            p.Usage.Windows.Add(new UsageWindow { Label = "Monthly budget", Short = "$", Budget = true, NoBar = true, RightText = "Spending unavailable" });

            var texts = Texts(Ui.ProviderCard(p, false, () => { }, slot => { }));
            foreach (string label in labels.Concat(new[] { "Monthly budget" }))
                Assert(texts.Any(t => t.StartsWith(label, StringComparison.Ordinal)), "The MiMo card cut off " + label + ".");
        }

        private static void CachedRowsEndAtReset()
        {
            var p = Provider("http://127.0.0.1:1");
            var cache = (Dictionary<int, Usage>)typeof(DefinedProvider).GetField("moreCache", Private).GetValue(p);
            var past = DateTime.Now.AddHours(-1);
            var ahead = DateTime.Now.AddDays(3);
            var cached = new Usage { Source = "live", At = DateTime.Now };
            cached.Windows.Add(new UsageWindow { Label = "Plan credits", Short = UsageWindow.ShortMonth, Used = 50, ResetsAt = past });
            cached.Windows.Add(new UsageWindow { Label = "Credits left", Short = "m", NoBar = true, ResetsAt = ahead });
            cached.Windows.Add(new UsageWindow { Label = "Monthly credits", Short = "m", NoBar = true });
            cache[0] = cached;
            var liveField = typeof(DefinedProvider).GetField("live", Private);
            var card = new Usage { Source = "live", At = DateTime.Now };
            liveField.SetValue(p, card);
            typeof(DefinedProvider).GetMethod("AppendExtra", Private).Invoke(p, new object[] { 0, false });
            Assert(card.Windows.Count == 2 && card.Windows.All(w => w.Label != "Plan credits"),
                "A cached row outlived its reset: " + card.Windows.Count);
        }

        private static void NoMainKey()
        {
            ClearOffers();
            using (var server = new Recorder(Sample))
            using (new WithoutDiscovery())
            {
                ApiKeys.Save("mimo.plan", TokenPlanKey("ams"));
                ApiKeys.Save("mimo.base", server.Url + "/v1");
                try
                {
                    var p = Provider(server.Url);
                    Fetch(p, null);   // No pay-as-you-go credential anywhere.
                    var live = Live(p);
                    Assert(live != null && live.Source == "live" && live.Windows.Count == 3
                        && live.Windows[0].Label == "Plan credits" && Math.Abs(live.Windows[0].Used) < 1e-9,
                        "The Token Plan rows did not show without a pay-as-you-go key.");
                    Assert(live.Windows.All(w => w.Account == SpendTracker.Scope("mimo", TokenPlanKey("ams"), "")),
                        "The Token Plan rows were not tied to the plan credential.");
                    Assert(Problem(p) == null, "The card asked for a key although the Token Plan was showing.");
                    lock (DefinedProvider.NeedsExtraKey)
                        Assert(!DefinedProvider.NeedsExtraKey.Contains("mimo.plan") && !DefinedProvider.NeedsExtraKey.Contains("mimo.base"),
                            "Settings offered a slot although both values are in use.");
                    string request;
                    lock (server.Requests) request = server.Requests.Single();
                    Assert(request.Contains("GET /v1/platform/token_plan"), "The request missed the cluster's token_plan path: " + request.Split('\n').First());
                    Assert(request.Contains("Authorization: Bearer " + TokenPlanKey("ams")), "The tp- key was not the credential.");
                    Assert(!request.Contains("sk-"), "A pay-as-you-go key reached the Token Plan endpoint.");
                }
                finally
                {
                    ApiKeys.Remove("mimo.plan");
                    ApiKeys.Remove("mimo.base");
                    ClearOffers();
                }
            }
        }

        private static void MainKeyOnly()
        {
            ClearOffers();
            using (var server = new Recorder(PaygAnswer))
            using (new WithoutDiscovery())
            {
                ApiKeys.Save("mimo", PayAsYouGoKey);
                try
                {
                    var p = Provider(server.Url);
                    Fetch(p, Token(p));
                    var live = Live(p);
                    Assert(live != null && live.Windows.Count == 5 && live.Windows[0].Label == "Balance",
                        "The pay-as-you-go reading did not reach the card.");
                    List<string> sent;
                    lock (server.Requests) sent = server.Requests.ToList();
                    Assert(sent.Count == 3, "The pay-as-you-go endpoints were not asked alone: " + sent.Count);
                    Assert(sent.All(r => !r.Contains("token_plan") && !r.Contains("tp-")), "A Token Plan request went out without its own key.");
                    Assert(sent.All(r => r.Contains("Authorization: Bearer " + PayAsYouGoKey)), "The sk- key was not the pay-as-you-go credential.");
                    lock (DefinedProvider.NeedsExtraKey)
                        Assert(DefinedProvider.NeedsExtraKey.Contains("mimo.plan"), "Settings was not offered the plan key.");
                }
                finally
                {
                    ApiKeys.Remove("mimo");
                    ClearOffers();
                }
            }
        }

        private static void SplitCredentials()
        {
            ClearOffers();
            using (var payg = new Recorder(PaygAnswer))
            using (var plan = new Recorder(Sample))
            using (new WithoutDiscovery())
            {
                ApiKeys.Save("mimo", PayAsYouGoKey);
                ApiKeys.Save("mimo.plan", TokenPlanKey("ams"));
                ApiKeys.Save("mimo.base", plan.Url + "/v1");
                try
                {
                    var p = Provider(payg.Url);
                    Fetch(p, Token(p));
                    var live = Live(p);
                    Assert(live != null && live.Windows.Count == 8, "The two accounts' rows did not join on one card: " + (live == null ? -1 : live.Windows.Count));
                    Assert(live.Windows.Count(w => w.Label == "Balance") == 1 && live.Windows.Count(w => w.Label == "Plan credits") == 1,
                        "The rows of the two accounts were not all there.");
                    Assert(live.Windows.Where(w => w.Label == "Credits left").All(w => w.AmountUnit == UsageWindow.CountPrefix + "credits"),
                        "The credits were not shown as counts.");

                    List<string> sent;
                    lock (payg.Requests) sent = payg.Requests.ToList();
                    Assert(sent.Count == 3, "The pay-as-you-go endpoints were not asked three times: " + sent.Count);
                    Assert(sent.All(r => r.Contains("Authorization: Bearer " + PayAsYouGoKey) && !r.Contains("tp-")),
                        "The tp- key reached a pay-as-you-go endpoint.");
                    lock (plan.Requests) sent = plan.Requests.ToList();
                    Assert(sent.Count == 1 && sent[0].Contains("GET /v1/platform/token_plan")
                        && sent[0].Contains("Authorization: Bearer " + TokenPlanKey("ams")) && !sent[0].Contains("sk-"),
                        "The tp- key did not go to the cluster's token_plan path alone.");
                }
                finally
                {
                    ApiKeys.Remove("mimo");
                    ApiKeys.Remove("mimo.plan");
                    ApiKeys.Remove("mimo.base");
                    ClearOffers();
                }
            }
        }

        private static void RefusedPlanKey()
        {
            ClearOffers();
            using (var payg = new Recorder(PaygAnswer))
            using (var plan = new Recorder(Sample, path => path.Contains("token_plan") ? 401 : 200))
            using (new WithoutDiscovery())
            {
                ApiKeys.Save("mimo", PayAsYouGoKey);
                ApiKeys.Save("mimo.plan", TokenPlanKey("ams"));
                ApiKeys.Save("mimo.base", plan.Url + "/v1");
                try
                {
                    var p = Provider(payg.Url);
                    Fetch(p, Token(p));
                    var live = Live(p);
                    Assert(live != null && live.Windows.Count == 5 && !live.Windows.Any(w => w.Label == "Plan credits"),
                        "A refused Token Plan answer still showed rows.");
                    lock (plan.Requests) Assert(plan.Requests.Count == 1, "The refused request was not sent once.");
                    lock (DefinedProvider.NeedsExtraKey)
                        Assert(DefinedProvider.NeedsExtraKey.Contains("mimo.plan"), "Settings was not offered the plan key after the refusal.");
                }
                finally
                {
                    ApiKeys.Remove("mimo");
                    ApiKeys.Remove("mimo.plan");
                    ApiKeys.Remove("mimo.base");
                    ClearOffers();
                }
            }
        }

        private static void MissingBaseAddress()
        {
            ClearOffers();
            using (var payg = new Recorder(PaygAnswer))
            using (var plan = new Recorder(Sample))
            using (new WithoutDiscovery())
            {
                ApiKeys.Save("mimo", PayAsYouGoKey);
                ApiKeys.Save("mimo.plan", TokenPlanKey("ams"));
                try
                {
                    var p = Provider(payg.Url);
                    Fetch(p, Token(p));
                    var live = Live(p);
                    Assert(live != null && live.Windows.Count == 5 && !live.Windows.Any(w => w.Label == "Plan credits"),
                        "Rows appeared for a request that was never sent.");
                    lock (plan.Requests) Assert(plan.Requests.Count == 0, "A Token Plan request went out without its cluster address.");
                    lock (DefinedProvider.NeedsExtraKey)
                        Assert(DefinedProvider.NeedsExtraKey.Contains("mimo.base"), "Settings was not offered the cluster address.");
                }
                finally
                {
                    ApiKeys.Remove("mimo");
                    ApiKeys.Remove("mimo.plan");
                    ClearOffers();
                }
            }
        }

        private static void SavedKeyFindsOwnCluster()
        {
            var d = Definition();
            var planSpec = Json.Obj(Json.Obj(d.Raw, "keys"), "plan");
            var planIds = ServiceDefinition.Strings(planSpec, "ids").ToList();
            // The file lists the ams entry first; the key saved in Settings belongs to sgp.
            string json = "{\"xiaomi-token-plan-ams\":{\"type\":\"api\",\"key\":\"" + TokenPlanKey("ams") + "\",\"metadata\":{\"base_url\":\"" + ClusterBase("ams") + "\"}},"
                + "\"xiaomi-token-plan-sgp\":{\"type\":\"api\",\"key\":\"" + TokenPlanKey("sgp") + "\",\"metadata\":{\"base_url\":\"" + ClusterBase("sgp") + "\"}}}";
            string home = Home(@".local\share\mimocode\auth.json", json);

            var found = KeyFinder.SearchAccepted(d, planIds, null, home, false, DefinedProvider.BesideAccept(planSpec, TokenPlanKey("sgp")));
            Assert(found != null && found.Key == TokenPlanKey("sgp") && found.Alias == "xiaomi-token-plan-sgp",
                "The saved plan key's own entry was not found when another cluster was listed first.");
            Assert(KeyFinder.Beside(found, "metadata.base_url", null) == ClusterBase("sgp"),
                "The saved plan key did not get its own cluster's address.");

            // A saved key the file does not hold: no address is taken from another cluster's entry.
            Assert(KeyFinder.SearchAccepted(d, planIds, null, home, false, DefinedProvider.BesideAccept(planSpec, TokenPlanKey("cn"))) == null,
                "An address was taken from another cluster's entry for a key the file does not hold.");

            // No saved key: the first accepted entry, as before.
            var first = KeyFinder.SearchAccepted(d, planIds, null, home, false, DefinedProvider.BesideAccept(planSpec, null));
            Assert(first != null && first.Key == TokenPlanKey("ams"), "Without a saved key the first cluster's entry was not used.");
        }

        private static void PlanFailureNotice()
        {
            ClearOffers();
            // A refused Token Plan key and no pay-as-you-go key: the card names the plan key, not a pay-as-you-go key.
            using (var plan = new Recorder(Sample, path => path.Contains("token_plan") ? 401 : 200))
            using (new WithoutDiscovery())
            {
                ApiKeys.Save("mimo.plan", TokenPlanKey("ams"));
                ApiKeys.Save("mimo.base", plan.Url + "/v1");
                try
                {
                    var p = Provider(plan.Url);
                    Fetch(p, null);
                    Assert(Live(p) == null, "A refused Token Plan still showed rows.");
                    Assert(Problem(p) != null && Problem(p).Contains("Token Plan key") && Problem(p).Contains("not accepted"),
                        "The plan-only card did not name the refused Token Plan key: " + Problem(p));
                    Assert(ProblemFix(p) == "slot:plan", "The notice did not offer the plan key slot: " + ProblemFix(p));
                    var state = Collect(p);
                    Assert(state.Notice == L.T(Problem(p)) && state.NeedsLogin, "The plan refusal notice did not reach the card.");
                }
                finally
                {
                    ApiKeys.Remove("mimo.plan");
                    ApiKeys.Remove("mimo.base");
                    ClearOffers();
                }
            }

            // No cluster address saved and no pay-as-you-go key: the card asks for the cluster address.
            using (var plan = new Recorder(Sample))
            using (new WithoutDiscovery())
            {
                ApiKeys.Save("mimo.plan", TokenPlanKey("ams"));
                try
                {
                    var p = Provider(plan.Url);
                    Fetch(p, null);
                    Assert(Live(p) == null, "Rows appeared for a request that was never sent.");
                    Assert(Problem(p) == "Add the cluster address of your Token Plan in Settings to see its credits",
                        "The plan-only card did not ask for the cluster address: " + Problem(p));
                    Assert(ProblemFix(p) == "slot:base", "The notice did not offer the cluster address slot: " + ProblemFix(p));
                    lock (plan.Requests) Assert(plan.Requests.Count == 0, "A Token Plan request went out without its cluster address.");
                }
                finally
                {
                    ApiKeys.Remove("mimo.plan");
                    ClearOffers();
                }
            }
        }

        private static void MainKeyChangeKeepsPlanCache()
        {
            NetworkBackoff.Clear();
            ClearOffers();
            int planCalls = 0;
            using (var payg = new Recorder(PaygAnswer))
            using (var plan = new Recorder(Sample, path => ++planCalls == 1 ? 200 : 429))
            using (new WithoutDiscovery())
            {
                ApiKeys.Save("mimo", PayAsYouGoKey);
                ApiKeys.Save("mimo.plan", TokenPlanKey("ams"));
                ApiKeys.Save("mimo.base", plan.Url + "/v1");
                try
                {
                    var p = Provider(payg.Url);
                    Fetch(p, Token(p));
                    Assert(Live(p).Windows.Count == 8, "The fixture did not start with both accounts.");

                    Fetch(p, Token(p));   // The plan answers 429 now; its rows stay, cached.
                    Assert(Live(p).Windows.Count == 8, "The plan's rate limit dropped its cached rows.");

                    ApiKeys.Save("mimo", "sk-" + new string('8', 48));   // A different pay-as-you-go key.
                    Fetch(p, Token(p));
                    var live = Live(p);
                    Assert(live.Windows.Count == 8, "A changed pay-as-you-go key dropped the plan's cached rows: " + live.Windows.Count);
                    Assert(live.Windows.Where(w => w.Label == "Plan credits" || w.Label == "Credits left" || w.Label == "Monthly credits")
                            .All(w => w.CachedAt.HasValue),
                        "The plan's rows were not marked cached through its own backoff.");
                    lock (plan.Requests) Assert(plan.Requests.Count == 2, "The plan was asked again through its own rate-limit backoff.");
                }
                finally
                {
                    ApiKeys.Remove("mimo");
                    ApiKeys.Remove("mimo.plan");
                    ApiKeys.Remove("mimo.base");
                    NetworkBackoff.Clear();
                    ClearOffers();
                }
            }
        }

        private static void ChangedPlanKeyAfterRateLimit()
        {
            NetworkBackoff.Clear();
            ClearOffers();
            int planCalls = 0;
            using (var payg = new Recorder(PaygAnswer))
            using (var plan = new Recorder(Sample, path => ++planCalls == 1 ? 429 : 200))
            using (new WithoutDiscovery())
            {
                ApiKeys.Save("mimo", PayAsYouGoKey);
                ApiKeys.Save("mimo.plan", TokenPlanKey("ams"));
                ApiKeys.Save("mimo.base", plan.Url + "/v1");
                try
                {
                    var p = Provider(payg.Url);
                    Fetch(p, Token(p));
                    lock (plan.Requests) Assert(plan.Requests.Count == 1, "The rate-limited plan was not asked once.");
                    Assert(Live(p).Windows.Count == 5, "A rate-limited plan showed rows it never read.");

                    Fetch(p, Token(p));
                    lock (plan.Requests) Assert(plan.Requests.Count == 1, "The plan ignored its own rate-limit backoff.");

                    ApiKeys.Save("mimo.plan", TokenPlanKey("sgp"));
                    Fetch(p, Token(p));
                    lock (plan.Requests) Assert(plan.Requests.Count == 2, "A changed plan key kept the old key's rate-limit backoff.");
                    Assert(Live(p).Windows.Count == 8, "The plan rows did not return for the changed key.");
                }
                finally
                {
                    ApiKeys.Remove("mimo");
                    ApiKeys.Remove("mimo.plan");
                    ApiKeys.Remove("mimo.base");
                    NetworkBackoff.Clear();
                    ClearOffers();
                }
            }
        }

        /// <summary>The text of every TextBlock in a control tree.</summary>
        private static List<string> Texts(DependencyObject root)
        {
            var list = new List<string>();
            var text = root as TextBlock;
            if (text != null)
            {
                list.Add(text.Text);
                foreach (var run in text.Inlines.OfType<System.Windows.Documents.Run>()) list.Add(run.Text);
            }
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) list.AddRange(Texts(child));
            return list;
        }

        /// <summary>A loopback server that answers every request with one body and records each request; status may refuse a path.</summary>
        private sealed class Recorder : IDisposable
        {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly Func<string, int> status;
            private readonly Thread thread;
            public readonly string Url;
            public readonly List<string> Requests = new List<string>();

            public Recorder(string body, Func<string, int> status = null)
            {
                this.status = status;
                listener.Start();
                Url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
                thread = new Thread(() =>
                {
                    try
                    {
                        while (true)
                            using (var client = listener.AcceptTcpClient())
                            using (var stream = client.GetStream())
                            {
                                client.ReceiveTimeout = 3000;
                                var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true);
                                var request = new StringBuilder();
                                string header;
                                while (!string.IsNullOrEmpty(header = reader.ReadLine())) request.AppendLine(header);
                                var text = request.ToString();
                                lock (Requests) Requests.Add(text);
                                int code = 200;
                                if (status != null)
                                {
                                    var parts = text.Split(' ');
                                    code = status(parts.Length > 1 ? parts[1] : "");
                                }
                                byte[] head;
                                if (code == 200)
                                {
                                    var bytes = Encoding.UTF8.GetBytes(body);
                                    head = Encoding.ASCII.GetBytes("HTTP/1.1 200 Fixture\r\nContent-Type: application/json\r\nContent-Length: "
                                        + bytes.Length + "\r\nConnection: close\r\n\r\n");
                                    stream.Write(head, 0, head.Length);
                                    stream.Write(bytes, 0, bytes.Length);
                                }
                                else
                                {
                                    head = Encoding.ASCII.GetBytes("HTTP/1.1 " + code.ToString(CultureInfo.InvariantCulture)
                                        + " Refused\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                                    stream.Write(head, 0, head.Length);
                                }
                            }
                    }
                    catch (SocketException) { }
                    catch (IOException) { }
                    catch (ObjectDisposedException) { }
                });
                thread.IsBackground = true;
                thread.Start();
            }

            public void Dispose()
            {
                listener.Stop();
                thread.Join(3000);
            }
        }
    }
}
