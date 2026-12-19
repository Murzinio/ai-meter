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
    /// <summary>MiMo Token Plan (providers\mimo-token-plan.json) against the endpoint's answer of 2026-12-19, and the keys the MiMo Code CLI keeps.</summary>
    internal static class MimoTokenPlanTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("MiMo Token Plan's answer maps to credits with its window, reset and no money", PlanCredits);
            test("Each cluster's key finds only its own base URL, and a pay-as-you-go key is never used", ClusterKeys);
            test("The saved key and cluster address reach the endpoint, and credits stay out of the spend report", SavedKeyRequest);
            test("The cluster address is one of the service's three, so a key is never sent elsewhere", ClusterAllowlist);
            test("An address beside a found key goes only with that key, not with one saved in Settings", BesideFollowsKey);
        }

        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;

        /// <summary>The endpoint's real answer of 2026-12-19, which holds nothing sensitive.</summary>
        private const string Sample =
            "{\"object\":\"token_plan\",\"plan_code\":\"lite\",\"period\":{\"start_at\":\"2026-12-19 09:15:55\",\"end_at\":\"2027-01-19 23:59:59\"}," +
            "\"quota\":{\"total_credits\":4100000000,\"used_credits\":0,\"remaining_credits\":4100000000},\"auto_renew\":true,\"claw_enabled\":false}";

        private static readonly string[] Clusters = { "ams", "sgp", "cn" };

        /// <summary>The only addresses the definition accepts for the cluster, as its "pattern" says.</summary>
        private const string Allowlist = "^https://token-plan-(?:ams|sgp|cn)[.]xiaomimimo[.]com/v1$";

        private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

        private static ServiceDefinition Definition()
        {
            string repository = Environment.GetEnvironmentVariable("AIMETER_REPOSITORY") ?? Environment.CurrentDirectory;
            return ServiceDefinition.FromJson(File.ReadAllText(Path.Combine(repository, @"providers\mimo-token-plan.json"), Encoding.UTF8), "test");
        }

        private static Usage Map(string answer)
        {
            var d = Definition();
            return (Usage)typeof(DefinedProvider).GetMethod("Map", Private).Invoke(new DefinedProvider(d), new object[] { Json.ParseAny(answer), d.Raw });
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
            var w = Map(Sample).Windows.Single(x => x.Label == "Plan credits");
            Assert(Math.Abs(w.Used) < 1e-9, "Full credits did not map to an empty bar.");
            Assert(Math.Abs(Map(SampleWith("2050000000", "2050000000")).Windows.Single(x => x.Label == "Plan credits").Used - 50) < 1e-6,
                "The used credits were not read against the plan's total.");
            Assert(Math.Abs(Map(Sample.Replace("\"used_credits\":0,", "").Replace("\"remaining_credits\":4100000000", "\"remaining_credits\":1025000000")).Windows.Single(x => x.Label == "Plan credits").Used - 75) < 1e-6,
                "The remaining credits were not read when used is left out.");
            // The timestamps are UTC with a space instead of "T" (yyyy-MM-dd HH:mm:ss); a local reading shifts them.
            Assert(w.StartedAt.HasValue && w.StartedAt.Value.ToUniversalTime() == new DateTime(2026, 12, 19, 9, 15, 55, DateTimeKind.Utc),
                "The period's start was not read as UTC.");
            Assert(w.ResetsAt.HasValue && w.ResetsAt.Value.ToUniversalTime() == new DateTime(2027, 1, 19, 23, 59, 59, DateTimeKind.Utc),
                "The period's end was not read as the UTC reset.");
            Assert(w.Spent == null, "The credits row became money.");
            // Without a currency the bar is a percentage only: the credit figures are the two count rows beside it.
            var all = Map(Sample).Windows;
            var left = all.Single(x => x.Label == "Credits left");
            var total = all.Single(x => x.Label == "Monthly credits");
            Assert(all.Count == 3 && left.NoBar && total.NoBar && left.AmountUnit == UsageWindow.CountPrefix + "credits" && total.AmountUnit == UsageWindow.CountPrefix + "credits",
                "The credit figures are not two counts beside the bar.");
            Assert(Math.Abs(left.Amount.Value - 4100000000d) < 1d && Math.Abs(total.Amount.Value - 4100000000d) < 1d, "The credit counts were not read.");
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

        private static void ClusterKeys()
        {
            var agent = Agents.Get("mimocode");
            Assert(agent != null && agent.Name == "MiMo Code" && agent.Order == 50 && agent.Dispatch == null
                && agent.Folders.SequenceEqual(new[] { @".local\share\mimocode", @".config\mimocode" })
                && agent.Keys.Count == 1 && agent.Keys[0].File == @".local\share\mimocode\auth.json" && agent.Keys[0].Path == "{id}.key",
                "The MiMo Code agent did not load in the minimal shape.");
            var d = Definition();
            foreach (var cluster in Clusters)
            {
                string id = "xiaomi-token-plan-" + cluster;
                string tp = TokenPlanKey(cluster);
                var found = KeyFinder.SearchAll(d, Home(@".local\share\mimocode\auth.json", AuthJson(id, tp, ClusterBase(cluster))), true).First();
                Assert(found.Key == tp && found.Alias == id && found.Source.StartsWith("MiMo Code"), "The cluster's tp- key was not found.");
                Assert(KeyFinder.Beside(found, "metadata.base_url", null) == ClusterBase(cluster),
                    "The key was not paired with the cluster address stored beside it.");
            }

            // A file with only the pay-as-you-go key: the Token Plan service must not take it.
            string only = Home(@".local\share\mimocode\auth.json",
                "{\"xiaomi\":{\"type\":\"api\",\"key\":\"" + PayAsYouGoKey + "\",\"metadata\":{\"uid\":\"u\",\"base_url\":\"https://api.xiaomimimo.com/v1\"}}}");
            Assert(!KeyFinder.SearchAll(d, only, true).Any(), "A pay-as-you-go key was taken for the Token Plan.");

            // With the agent definition, the same file also serves the pay-as-you-go card.
            string repository = Environment.GetEnvironmentVariable("AIMETER_REPOSITORY") ?? Environment.CurrentDirectory;
            var payg = ServiceDefinition.FromJson(File.ReadAllText(Path.Combine(repository, @"providers\mimo.json"), Encoding.UTF8), "test");
            var skFound = KeyFinder.SearchAll(payg, Home(@".local\share\mimocode\auth.json",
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
            var tampered = KeyFinder.SearchAll(d, Home(@".local\share\mimocode\auth.json",
                AuthJson("xiaomi-token-plan-ams", TokenPlanKey("ams"), "https://evil.example/v1")), true).First();
            Assert(tampered.Key == TokenPlanKey("ams") && DefinedProvider.FoundBeside(d, spec, tampered) == null,
                "A key was paired with an address outside the service's clusters.");
            var own = KeyFinder.SearchAll(d, Home(@".local\share\mimocode\auth.json",
                AuthJson("xiaomi-token-plan-sgp", TokenPlanKey("sgp"), ClusterBase("sgp"))), true).First();
            Assert(DefinedProvider.FoundBeside(d, spec, own) == ClusterBase("sgp"), "A cluster's address was refused beside its key.");
        }

        private static void BesideFollowsKey()
        {
            var d = Definition();
            var spec = Json.Obj(Json.Obj(d.Raw, "keys"), "base");
            var found = KeyFinder.SearchAll(d, Home(@".local\share\mimocode\auth.json",
                AuthJson("xiaomi-token-plan-ams", TokenPlanKey("ams"), ClusterBase("ams"))), true).First();
            try
            {
                Assert(DefinedProvider.FoundBeside(d, spec, found) == ClusterBase("ams"), "The address was not read beside the key that is sent.");
                // A key of another cluster saved in Settings: the address beside the found key belongs to another key.
                ApiKeys.Save("mimo-token-plan", TokenPlanKey("sgp"));
                Assert(DefinedProvider.FoundBeside(d, spec, found) == null, "The address beside a found key was taken for another key saved in Settings.");
                ApiKeys.Save("mimo-token-plan", TokenPlanKey("ams"));
                Assert(DefinedProvider.FoundBeside(d, spec, found) == ClusterBase("ams"), "The address was refused beside the very key that is saved.");
            }
            finally { ApiKeys.Remove("mimo-token-plan"); }
        }

        private static void SavedKeyRequest()
        {
            using (var server = new Recorder(Sample))
            {
                ApiKeys.Save("mimo-token-plan", TokenPlanKey("ams"));
                ApiKeys.Save("mimo-token-plan.base", server.Url + "/v1");
                try
                {
                    // The loopback fixture is not one of the service's clusters: ClusterAllowlist checks the shipped
                    // allowlist, which is left out of the copy that reaches the fixture.
                    string repository = Environment.GetEnvironmentVariable("AIMETER_REPOSITORY") ?? Environment.CurrentDirectory;
                    var p = new DefinedProvider(ServiceDefinition.FromJson(File.ReadAllText(Path.Combine(repository, @"providers\mimo-token-plan.json"), Encoding.UTF8)
                        .Replace("\"pattern\": \"" + Allowlist + "\",", ""), "test"));
                    var d = (ServiceDefinition)typeof(DefinedProvider).GetField("D", Private).GetValue(p);
                    object token = typeof(DefinedProvider).GetMethod("Token", Private).Invoke(p, null);
                    // Fetch takes the request alone on older sources, and the token and sign-in reading on newer ones.
var fetch = typeof(DefinedProvider).GetMethod("Fetch", Private);
var fetchArgs = new object[fetch.GetParameters().Length];
fetchArgs[0] = Json.Obj(d.Raw, "request");
if (fetchArgs.Length > 1) fetchArgs[1] = token;
fetch.Invoke(p, fetchArgs);
                    var live = (Usage)typeof(DefinedProvider).GetField("live", Private).GetValue(p);
                    Assert(live != null && live.Windows.Count == 3 && live.Windows[0].Label == "Plan credits" && Math.Abs(live.Windows[0].Used) < 1e-9,
                        "The endpoint's answer did not reach the card.");
                    Assert((string)typeof(DefinedProvider).GetField("plan", Private).GetValue(p) == "lite", "The plan badge was not read.");

                    string request;
                    lock (server.Requests) request = server.Requests.Single();
                    Assert(request.Contains("GET /v1/platform/token_plan"), "The request missed the cluster's token_plan path: " + request.Split('\n').First());
                    Assert(request.Contains("Authorization: Bearer " + TokenPlanKey("ams")), "The tp- key was not the credential.");
                    Assert(!request.Contains("sk-"), "A pay-as-you-go key reached the Token Plan endpoint.");

                    var state = new ProviderState { Id = "mimo-token-plan", Name = "MiMo Token Plan", Usage = live };
                    var spend = (List<object>)typeof(McpServer).GetMethod("Spend", Private).Invoke(null, new object[] { new[] { state } });
                    Assert(spend.Count == 0, "The credits were reported as money.");
                }
                finally
                {
                    ApiKeys.Remove("mimo-token-plan");
                    ApiKeys.Remove("mimo-token-plan.base");
                }
            }
        }

        /// <summary>A loopback server that answers every request with one body and records each request.</summary>
        private sealed class Recorder : IDisposable
        {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly Thread thread;
            public readonly string Url;
            public readonly List<string> Requests = new List<string>();

            public Recorder(string body)
            {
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
                                lock (Requests) Requests.Add(request.ToString());
                                var bytes = Encoding.UTF8.GetBytes(body);
                                var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 Fixture\r\nContent-Type: application/json\r\nContent-Length: "
                                    + bytes.Length + "\r\nConnection: close\r\n\r\n");
                                stream.Write(head, 0, head.Length);
                                stream.Write(bytes, 0, bytes.Length);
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
