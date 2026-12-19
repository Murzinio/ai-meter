using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;

namespace AIMeter
{
    /// <summary>The Token Plan rows of the Xiaomi MiMo card (providers\mimo.json) against the endpoint's answer of 2026-12-19, and the keys the MiMo Code CLI keeps.</summary>
    internal static class MimoTokenPlanTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("The Token Plan rows of the MiMo card map to credits with their window, reset and no money", PlanCredits);
            test("Each cluster's tp- key is found under its own id, with its address beside it, and a pay-as-you-go key is never used", ClusterKeys);
            test("The cluster address is one of the service's three, so a key is never sent elsewhere", ClusterAllowlist);
            test("An address beside a found plan key goes only with that key, not with one saved in Settings", BesideFollowsKey);
            test("Without a pay-as-you-go key the Token Plan rows still show, without the notice", NoMainKey);
            test("With a pay-as-you-go key saved and no plan key, no Token Plan cluster is asked and the slot is offered", MainKeyOnly);
            test("Each key reaches only its own host", SplitCredentials);
            test("A refused Token Plan request shows no rows and offers its slot", RefusedPlanKey);
            test("A Token Plan request without its cluster address is not sent", MissingBaseAddress);
            test("A Token Plan key is never taken for the pay-as-you-go key", KeyTypes);
            test("A refused pay-as-you-go key does not hide the Token Plan", RefusedMainKey);
            test("Without a main key, an additional request on a key saved beside it is not sent", NoMainReadingForSavedSideKey);
            test("A changed cluster address is asked at once, whatever an earlier refusal blocked", ChangedAddressAsksAgain);
            test("The card's identity joins the pay-as-you-go key and the Token Plan key", IdentityFollowsBothKeys);
            test("Cached rows of an additional request end at their reset", CachedRowsEndAtReset);
        }

        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;

        /// <summary>The endpoint's real answer of 2026-12-19, which holds nothing sensitive.</summary>
        private const string Sample =
            "{\"object\":\"token_plan\",\"plan_code\":\"lite\",\"period\":{\"start_at\":\"2026-12-19 09:15:55\",\"end_at\":\"2027-01-19 23:59:59\"}," +
            "\"quota\":{\"total_credits\":4100000000,\"used_credits\":0,\"remaining_credits\":4100000000},\"auto_renew\":true,\"claw_enabled\":false}";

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
            Assert(w.StartedAt.HasValue && w.StartedAt.Value.ToUniversalTime() == new DateTime(2026, 12, 19, 9, 15, 55, DateTimeKind.Utc),
                "The period's start was not read as UTC.");
            Assert(w.ResetsAt.HasValue && w.ResetsAt.Value.ToUniversalTime() == new DateTime(2027, 1, 19, 23, 59, 59, DateTimeKind.Utc),
                "The period's end was not read as the UTC reset.");
            Assert(w.Spent == null, "The credits row became money.");
            // Without a currency the bar is a percentage only: the credit figures are the two count rows beside it.
            var all = MapPlan(Sample).Windows;
            var left = all.Single(x => x.Label == "Credits left");
            var total = all.Single(x => x.Label == "Monthly credits");
            Assert(all.Count == 3 && left.NoBar && total.NoBar && left.AmountUnit == UsageWindow.CountPrefix + "credits" && total.AmountUnit == UsageWindow.CountPrefix + "credits",
                "The credit figures are not two counts beside the bar.");
            Assert(Math.Abs(left.Amount.Value - 4100000000d) < 1d && Math.Abs(total.Amount.Value - 4100000000d) < 1d, "The credit counts were not read.");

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
            using (var payg = new Recorder("{\"error\":\"invalid_api_key\"}", r => 401))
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
                    Assert(live != null && live.Windows.Count == 3 && live.Windows[0].Label == "Plan credits",
                        "A refused pay-as-you-go key hid the Token Plan.");
                    Assert(Problem(p) == null, "The refusal of the pay-as-you-go key was shown as if the card had nothing.");
                    lock (plan.Requests) Assert(plan.Requests.Count == 1, "The Token Plan was not read.");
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

        private static void IdentityFollowsBothKeys()
        {
            using (var payg = new Recorder(PaygAnswer))
            using (var plan = new Recorder(Sample))
            using (new WithoutDiscovery())
            {
                ApiKeys.Save("mimo", PayAsYouGoKey);
                var p = Provider(payg.Url);
                try
                {
                    Fetch(p, Token(p));
                    string paygOnly = Live(p).Identity;
                    ApiKeys.Save("mimo.plan", TokenPlanKey("ams"));
                    ApiKeys.Save("mimo.base", plan.Url + "/v1");
                    Fetch(p, Token(p));
                    string both = Live(p).Identity;
                    ApiKeys.Save("mimo.plan", TokenPlanKey("sgp"));
                    Fetch(p, Token(p));
                    string other = Live(p).Identity;
                    Assert(both == SpendTracker.Scope("mimo", PayAsYouGoKey, "") + "+" + SpendTracker.Scope("mimo", TokenPlanKey("ams"), ""),
                        "The card's identity does not join the main key and the plan key.");
                    Assert(both != paygOnly && both != other && other.Contains(SpendTracker.Scope("mimo", TokenPlanKey("sgp"), "")),
                        "Another plan key kept the first account's identity.");
                }
                finally
                {
                    ApiKeys.Remove("mimo");
                    ApiKeys.Remove("mimo.plan");
                    ApiKeys.Remove("mimo.base");
                }
            }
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
                    Assert(live.Identity != null && live.Identity.StartsWith("mimo|", StringComparison.Ordinal),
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
