using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace AIMeter
{
    /// <summary>Xiaomi MiMo (providers\mimo.json) against answers shaped as its documentation, and amounts that are counts.</summary>
    internal static class MimoTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("MiMo's balance names its bonus credit only when there is some", Balance);
            test("MiMo's daily records add up to usage in money and to request and token counts", Consumption);
            test("A count is not money in the MCP spend report, while its limit still names its unit", CountsAreNotMoney);
        }

        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;

        private const string Records = "{\"object\":\"list\",\"data\":["
            + "{\"date\":\"2026-12-01\",\"resource_type\":\"model\",\"currency\":\"USD\",\"consumed_amount\":\"1.250000\",\"request_count\":10,\"total_tokens\":12000},"
            + "{\"date\":\"2026-12-02\",\"resource_type\":\"plugin\",\"currency\":\"USD\",\"consumed_amount\":\"0.500000\",\"request_count\":3}]}";

        private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

        private static ServiceDefinition Definition()
        {
            string repository = Environment.GetEnvironmentVariable("AIMETER_REPOSITORY") ?? Environment.CurrentDirectory;
            return ServiceDefinition.FromJson(File.ReadAllText(Path.Combine(repository, @"providers\mimo.json"), Encoding.UTF8), "test");
        }

        /// <summary>Map an answer with the main block, or with an additional request's block.</summary>
        private static Usage Map(string answer, int more = -1)
        {
            var d = Definition();
            var block = more < 0 ? d.Raw : Json.Items(d.Raw, "more").ToList()[more];
            return (Usage)typeof(DefinedProvider).GetMethod("Map", Private).Invoke(new DefinedProvider(d), new object[] { Json.ParseAny(answer), block });
        }

        private static string Bonus(string gift)
        {
            return "{\"balance_infos\":[{\"currency\":\"USD\",\"gift_balance\":\"" + gift + "\",\"total_available\":\"2.72\"}]}";
        }

        private static void Balance()
        {
            var with = Map(Bonus("0.72"));
            Assert(Math.Abs(with.Windows.Single().Amount.Value - 2.72) < 1e-9 && with.Windows.Single().AmountUnit == "USD", "The balance was not read as money.");
            Assert(with.CreditsNote != null && with.CreditsNote().Contains("0.72"), "The bonus credit is not named.");
            Assert(Map(Bonus("0.00")).CreditsNote == null, "A bonus of nothing is still named.");
        }

        private static void Consumption()
        {
            var month = Map(Records, 0).Windows;
            Assert(month.Count == 3 && Math.Abs(month[0].Amount.Value - 1.75) < 1e-9 && month[0].AmountUnit == "USD", "The month's usage was not added up.");
            Assert(month[1].Amount == 13 && month[1].AmountUnit == "count:requests", "The requests are not a count.");
            Assert(month[2].Amount == 12000 && month[2].AmountUnit == "count:tokens", "The tokens are not a count.");
            Assert(month.All(w => !w.ResetsAt.HasValue), "Usage reads as if it renewed.");
            Assert(Math.Abs(Map(Records, 1).Windows.Single().Amount.Value - 1.75) < 1e-9, "Today's usage was not added up.");
            Assert(Map("{\"data\":[]}", 0).Windows.All(w => w.Amount == 0), "An empty month is not zero.");
        }

        private static void CountsAreNotMoney()
        {
            var state = new ProviderState { Id = "mimo", Name = "Xiaomi MiMo", Usage = Map(Records, 0) };
            var spend = (List<object>)typeof(McpServer).GetMethod("Spend", Private).Invoke(null, new object[] { new[] { state } });
            var money = (IList)((Dictionary<string, object>)spend.Single())["money"];
            Assert(money.Count == 1 && (string)((Dictionary<string, object>)money[0])["unit"] == "USD", "A count was reported as money.");
            var limit = (Dictionary<string, object>)typeof(McpServer).GetMethod("Limit", Private).Invoke(null, new object[] { state.Usage, state.Usage.Windows[2] });
            Assert((string)limit["unit"] == "tokens", "The count's unit is not named plainly.");
            Assert(Ui.Balance(state).AmountUnit == "USD", "The value shown for the service is not its money.");
        }
    }
}
