using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace AIMeter
{
    /// <summary>OrcaRouter (providers\orcarouter.json) against answers shaped as its documentation describes.</summary>
    internal static class OrcaRouterTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("OrcaRouter's total usage is in cents, and zero is usage too", TotalUsage);
            test("OrcaRouter's wallet and spendable amounts are read, with the agent cap only when set", Wallet);
            test("OrcaRouter's free requests show against the limit the user chose, and not without one", FreeRequests);
            test("A limitSetting choice that is not a positive finite number shows nothing", InvalidLimitSetting);
            test("OrcaRouter's spend balance and pill value come from the wallet", SpendAndPill);
        }

        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;

        private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

        private static ServiceDefinition Definition()
        {
            string repository = Environment.GetEnvironmentVariable("AIMETER_REPOSITORY") ?? Environment.CurrentDirectory;
            return ServiceDefinition.FromJson(File.ReadAllText(Path.Combine(repository, @"providers\orcarouter.json"), Encoding.UTF8), "test");
        }

        /// <summary>Map an answer with the main block, or with an additional request's block.</summary>
        private static Usage Map(string answer, int more = -1)
        {
            var d = Definition();
            var block = more < 0 ? d.Raw : Json.Items(d.Raw, "more").ToList()[more];
            return (Usage)typeof(DefinedProvider).GetMethod("Map", Private).Invoke(new DefinedProvider(d), new object[] { Json.ParseAny(answer), block });
        }

        private const string WalletJson = "{\"success\":true,\"data\":{\"wallet_usd\":12.40,\"spendable_usd\":8.10}}";
        private const string CappedJson = "{\"success\":true,\"data\":{\"wallet_usd\":12.40,\"spendable_usd\":8.10,\"agent_month_left_usd\":41.20}}";

        private static void TotalUsage()
        {
            var usage = Map("{\"total_usage\":1234}", 0);
            Assert(usage != null && usage.Windows.Count == 1, "The total usage was not read.");
            var window = usage.Windows.Single();
            Assert(window.Label == "Total usage" && window.Amount == 12.34 && window.AmountUnit == "USD",
                "The cents were not turned into dollars.");
            var zero = Map("{\"total_usage\":0}", 0);
            Assert(zero != null && zero.Windows.Count == 1 && zero.Windows.Single().Amount == 0,
                "A workspace without usage lost its total row.");
            Assert(Map("{}", 0) == null, "An empty answer still showed usage.");
        }

        private static void Wallet()
        {
            var wallet = Map(WalletJson);
            Assert(wallet != null && wallet.Windows.Count == 2, "The wallet or the spendable amount was not read.");
            Assert(wallet.Windows[0].Label == "Wallet balance" && wallet.Windows[0].Amount == 12.40 && wallet.Windows[0].AmountUnit == "USD",
                "The wallet balance was not read as money.");
            Assert(wallet.Windows[1].Label == "Spendable" && wallet.Windows[1].Amount == 8.10,
                "The spendable amount was not read.");

            var capped = Map(CappedJson);
            Assert(capped.Windows.Count == 3 && capped.Windows[2].Label == "Agent monthly cap left" && capped.Windows[2].Amount == 41.20,
                "The agent monthly cap was not read when set.");

            var spent = Map("{\"success\":true,\"data\":{\"wallet_usd\":12.40,\"spendable_usd\":8.10,\"agent_month_left_usd\":0}}");
            Assert(spent.Windows.Count == 3 && spent.Windows[2].Amount == 0,
                "An exhausted agent cap lost its row.");
        }

        private const string StatsJson = "{\"day\":\"2026-12-06\",\"free_used\":12,\"free_rejected\":0,\"paid_used\":3,\"paid_rejected\":0}";

        private static void FreeRequests()
        {
            // Without a choice the row is not shown.
            Assert(Map(StatsJson, 1) == null, "The free requests show before the user chose a limit.");

            Settings.Current.SetChoice("orcarouter", "orcarouter-free-limit", "50");
            Assert(Settings.Current.Choice("orcarouter", "orcarouter-free-limit") == "50", "The choice was not kept.");
            var free = Map(StatsJson, 1);
            Assert(free != null && free.Windows.Count == 1, "The free requests did not show against the chosen limit.");
            var window = free.Windows.Single();
            Assert(window.Label == "Free requests today" && window.Short == UsageWindow.ShortDay && window.HasPercent && window.Used == 24,
                "The free requests are not a percentage of the chosen limit.");
            Assert(window.ResetsAt.HasValue && window.StartedAt.HasValue, "A daily counter has no reset.");

            Settings.Current.SetChoice("orcarouter", "orcarouter-free-limit", "800");
            Assert(Map(StatsJson, 1).Windows.Single().Spent == null, "A count has no money behind it.");
            Assert(Math.Abs(Map(StatsJson, 1).Windows.Single().Used - 1.5) < 0.01, "The 800 limit is not used.");

            Settings.Current.SetChoice("orcarouter", "orcarouter-free-limit", "");
            Assert(Settings.Current.Choice("orcarouter", "orcarouter-free-limit") == null, "Clearing kept the choice.");
            Assert(Map(StatsJson, 1) == null, "The free requests show after the user cleared the choice.");
        }

        private static void InvalidLimitSetting()
        {
            foreach (string bad in new[] { "0", "-5", "abc", "NaN", "Infinity", "-Infinity" })
            {
                Settings.Current.SetChoice("orcarouter", "orcarouter-free-limit", bad);
                Assert(Map(StatsJson, 1) == null, "The choice \"" + bad + "\" should show nothing.");
            }
            // Boundaries: zero usage is 0%, over-limit clamps to 100%.
            Settings.Current.SetChoice("orcarouter", "orcarouter-free-limit", "50");
            Assert(Math.Abs(Map("{\"free_used\":0}", 1).Windows.Single().Used) < 0.01, "Zero usage is not 0%.");
            Assert(Map("{\"free_used\":999}", 1).Windows.Single().Used == 100, "Over-limit is not clamped to 100%.");
            Settings.Current.SetChoice("orcarouter", "orcarouter-free-limit", "");
        }

        private static void SpendAndPill()
        {
            var provider = new DefinedProvider(Definition());
            var spend = typeof(DefinedProvider).GetMethod("ReadSpend", Private).Invoke(provider,
                new object[] { Json.ParseAny(WalletJson) });
            Assert(spend != null && (double?)spend.GetType().GetField("Balance").GetValue(spend) == 12.40,
                "The spend balance is not the wallet.");

            var combined = Map(WalletJson);
            foreach (var extra in new[] { Map("{\"total_usage\":1234}", 0) })
                combined.Windows.AddRange(extra.Windows);
            var pill = Ui.Balance(new ProviderState { Id = "orcarouter", Name = "OrcaRouter", Usage = combined });
            Assert(pill != null && pill.Label == "Wallet balance" && pill.Amount == 12.40,
                "The pill value is not the wallet balance.");
        }
    }
}
