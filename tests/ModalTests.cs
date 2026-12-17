using System;

namespace AIMeter
{
    /// <summary>
    /// Modal's spend comes from the Modal CLI's 'billing summary --json' (the control plane is gRPC-only, so the CLI
    /// is the only JSON surface). The answer must give an amount only when the service sent one; costs arrive as USD
    /// decimal strings and must parse as numbers, never as text or booleans. The window is the usage cost (metered
    /// cost after free allowances, before credits and the plan fee) against the monthly allowance, as a percentage
    /// bar with the money spent and left; without a budget, the amount is shown without a bar.
    /// </summary>
    internal static class ModalTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("Modal's billing answer gives one monthly window against the allowance, with its boundaries, note and breakdown", FullAnswer);
            test("A Modal answer without a metered cost is no answer, and a negative one neither", MissingMetered);
            test("A Modal answer that is not JSON gives no answer and never throws", Malformed);
            test("Modal costs arrive as decimal strings or as numbers, and a boolean is no cost", NumberForms);
            test("Usage past the allowance caps the bar at 100 but keeps the real amounts, and without a budget the amount is shown without a bar", Allowance);
            test("A budgeted Modal window is the default limit, and one without a budget is a balance", PrimaryLimit);
            test("Modal's allowance is only a positive monthly budget", MonthlyAllowance);
            test("A Modal month states its renewal as a date, and a reset within a week keeps the weekday", RenewalText);
            test("Modal's resources and adjustments are named in the interface language, and a new one in its own words", DetailNames);
            test("Modal usage counts the cost after free allowances but before credits, as the dashboard does", AdjustedUsage);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private const string Full = "{\"metered_cost\":\"12.345678901\",\"billed_cost\":\"0.987654321\","
            + "\"adjustments\":{\"credits\":\"-30.000000000\",\"plan_cost\":\"-8.333333333\",\"network_egress_allowance\":\"-0.5\"},"
            + "\"metered_cost_breakdown\":{\"deployed_apps\":\"10.0\",\"ephemeral_apps\":\"1.2\",\"volumes\":\"0.3\",\"gpu_h100\":\"0.845678901\"}}";

        private static void FullAnswer()
        {
            var u = ModalProvider.Parse(Full, 30.0);
            Assert(u != null, "A full answer gave no usage.");
            Assert(u.Windows.Count == 1, "The answer gave " + u.Windows.Count + " windows.");
            var w = u.Windows[0];
            Assert(Math.Abs(w.Used - 11.845678901 / 30.0 * 100) < 1e-9, "The percentage of the allowance is wrong: " + w.Used);
            Assert(w.Spent != null && Math.Abs(w.Spent.Used - 11.845678901) < 1e-9 && Math.Abs(w.Spent.Limit - 30.0) < 1e-9 && w.Spent.Currency == "USD",
                "The money spent/limit was not set: " + (w.Spent == null ? "null" : w.Spent.Used + "/" + w.Spent.Limit));
            Assert(w.Amount.HasValue && Math.Abs(w.Amount.Value - 11.845678901) < 1e-9 && w.AmountUnit == "USD", "The adjusted amount was not read.");
            Assert(!w.NoBar && w.RightText == null && w.HasPercent, "The bar with its percentage is not shown.");
            Assert(w.StartedAt.HasValue && w.ResetsAt.HasValue && w.ResetsAt.Value > w.StartedAt.Value
                && (w.ResetsAt.Value - w.StartedAt.Value).TotalDays >= 28, "The cycle boundaries are wrong.");
            Assert(u.SpendNote != null && u.SpendNote().Contains("0.99"), "The billed note was not set: " + (u.SpendNote == null ? "null" : u.SpendNote()));
            Assert(w.Detail != null && w.Detail().Contains("Credits: ") && w.Detail().Contains("Deployed apps: ") && w.Detail().Contains("Gpu h100: "),
                "The detail does not name each part in words: " + (w.Detail == null ? "null" : w.Detail()));
        }

        private static void AdjustedUsage()
        {
            // The workspace's real December 2026 answer: volumes and egress are fully covered by the free
            // storage and egress allowances, so the dashboard counts $6.91 of the $30 credits, not the
            // $13.51 gross metered cost. Billed stays $0.00.
            const string real = "{\"metered_cost\":\"13.50822763\",\"billed_cost\":\"0E-8\","
                + "\"adjustments\":{\"plan_cost\":\"0E-8\",\"free_storage\":\"-6.52044418\",\"credits\":\"-6.91000000\",\"reservation_adjustment\":\"-0E-8\",\"network_egress_allowance\":\"-0.07778345\"},"
                + "\"metered_cost_breakdown\":{\"network_egress\":\"0.07778345\",\"deployed_apps\":\"6.50765928\",\"volumes\":\"6.52044418\",\"llm_tokens\":\"0E-8\",\"ephemeral_apps\":\"0.40184820\"}}";
            var u = ModalProvider.Parse(real, 30.0);
            Assert(u != null, "The real answer gave no usage.");
            var w = u.Windows[0];
            Assert(w.Amount.HasValue && Math.Abs(w.Amount.Value - 6.91) < 1e-9, "The amount was not the cost before credits: " + w.Amount);
            Assert(w.Spent != null && Math.Abs(w.Spent.Used - 6.91) < 1e-9, "The spent amount was not the credits used.");
            Assert(Math.Abs(w.Used - 6.91 / 30.0 * 100) < 1e-9, "The percentage was not against the credits used: " + w.Used);
            Assert(u.SpendNote != null && u.SpendNote().Contains("0.00"), "The billed note was lost.");
            var plain = ModalProvider.Parse(real, null);
            Assert(plain != null && plain.Windows[0].Amount.HasValue && Math.Abs(plain.Windows[0].Amount.Value - 6.91) < 1e-9
                && plain.Windows[0].RightText != null && plain.Windows[0].RightText.Contains("6.91"),
                "Without a budget the amount was not the cost before credits.");

            // The plan fee is not compute usage, and a credit bucket under a longer name still pays for
            // usage rather than adding to it: neither moves the figure.
            var plan = ModalProvider.Parse("{\"metered_cost\":\"10\",\"adjustments\":{\"plan_cost\":\"250\",\"startup_credits\":\"-10\"}}", 30.0);
            Assert(plan != null && plan.Windows[0].Amount.HasValue && Math.Abs(plan.Windows[0].Amount.Value - 10) < 1e-9,
                "The plan fee or a named credit bucket moved the usage figure.");
            // Allowances past the metered cost clamp at zero, never a negative usage.
            var clamped = ModalProvider.Parse("{\"metered_cost\":\"5\",\"adjustments\":{\"free_storage\":\"-8\"}}", 30.0);
            Assert(clamped != null && clamped.Windows[0].Amount.HasValue && Math.Abs(clamped.Windows[0].Amount.Value) < 1e-9
                && Math.Abs(clamped.Windows[0].Used) < 1e-9, "Allowances past the metered cost gave a negative usage.");
            // Usage past both the credits and the allowance caps the bar but keeps the real amount.
            var over = ModalProvider.Parse("{\"metered_cost\":\"50\",\"adjustments\":{\"free_storage\":\"-5\",\"credits\":\"-30\"}}", 30.0);
            Assert(over != null && Math.Abs(over.Windows[0].Used - 100) < 1e-9 && over.Windows[0].Spent != null
                && Math.Abs(over.Windows[0].Spent.Used - 45) < 1e-9, "Usage past the credits and allowance was not kept in full.");
        }

        private static void MissingMetered()
        {
            Assert(ModalProvider.Parse("{\"billed_cost\":\"1.0\"}", 30.0) == null, "An answer without metered_cost gave a window.");
            Assert(ModalProvider.Parse("{\"metered_cost\":\"-1.0\"}", 30.0) == null, "A negative metered cost gave a window.");
            Assert(ModalProvider.Parse("{\"metered_cost\":null}", 30.0) == null, "A null metered cost gave a window.");
        }

        private static void Malformed()
        {
            Assert(ModalProvider.Parse("not json", 30.0) == null, "Non-JSON gave a window.");
            Assert(ModalProvider.Parse("[1,2]", 30.0) == null, "A JSON array gave a window.");
            Assert(ModalProvider.Parse("", 30.0) == null, "Empty text gave a window.");
            Assert(ModalProvider.Parse(null, 30.0) == null, "Null gave a window.");
        }

        private static void NumberForms()
        {
            var u = ModalProvider.Parse("{\"metered_cost\":7.5,\"billed_cost\":0}", 30.0);
            Assert(u != null && u.Windows[0].Amount == 7.5, "A numeric metered cost was not read.");
            Assert(ModalProvider.Parse("{\"metered_cost\":true}", 30.0) == null, "A boolean metered cost gave a window.");
            Assert(ModalProvider.Parse("{\"metered_cost\":\"high\"}", 30.0) == null, "A text metered cost gave a window.");
        }

        private static void Allowance()
        {
            var over = ModalProvider.Parse("{\"metered_cost\":\"45.5\"}", 30.0);
            Assert(over != null && over.Windows[0].Used == 100, "Usage past the allowance did not cap the bar at 100.");
            Assert(over.Windows[0].Spent.Used == 45.5 && over.Windows[0].Spent.Limit == 30.0, "The real amounts were lost past the allowance.");
            var noBar = ModalProvider.Parse("{\"metered_cost\":\"15\"}", null);
            Assert(noBar != null, "A null allowance with valid metered cost gave no usage.");
            var w = noBar.Windows[0];
            Assert(w.NoBar == true, "A null allowance did not set NoBar.");
            Assert(w.Budget == false, "A null allowance did not set Budget to false.");
            Assert(w.Spent == null && w.RightText != null && w.RightText.Contains("15"),
                "A null allowance did not show the amount as standalone text: " + (w.RightText ?? "null"));
            Assert(w.HasPercent == false, "A null allowance did not set HasPercent to false.");
            Assert(w.Amount == 15 && w.AmountUnit == "USD", "A null allowance did not keep the metered amount.");
        }

        /// <summary>
        /// The allowance is Modal's only limit. It has to be the pill, tray and settings default (Ui.Primary), and it
        /// must not be flagged as a side budget: those are skipped, and they get no pace or unused-credit tips.
        /// Without an allowance there is no percentage, so the amount is the balance instead.
        /// </summary>
        private static void PrimaryLimit()
        {
            var budgeted = ModalProvider.Parse("{\"metered_cost\":\"12\"}", 30.0);
            Assert(budgeted != null, "A budgeted answer gave no usage.");
            var w = budgeted.Windows[0];
            Assert(Ui.Primary(budgeted) == w, "A budgeted Modal window was not the default limit.");
            Assert(!w.Budget && w.HasPercent && w.Spent != null && w.ResetsAt.HasValue && w.Length.HasValue && w.Length.Value.TotalDays >= 28,
                "The budgeted window is not a renewing monthly limit pace and tips can use.");
            var state = new ProviderState { Id = "modal", Name = "Modal", Usage = budgeted };
            Assert(Ui.Primary(state) == w, "The provider's default limit was not the budgeted window.");

            var plain = ModalProvider.Parse("{\"metered_cost\":\"12\"}", null);
            Assert(plain != null && Ui.Primary(plain) == null, "Spending without a budget was treated as a percentage limit.");
            var open = new ProviderState { Id = "modal", Name = "Modal", Usage = plain };
            Assert(Ui.Primary(open) == null && Ui.Balance(open) == plain.Windows[0],
                "Spending without a budget was not shown as the balance.");
        }

        private static void MonthlyAllowance()
        {
            Settings.Current.Budgets["modal"] = "25|month";
            Assert(ModalProvider.Allowance() == 25, "A monthly budget was not the allowance.");
            Settings.Current.Budgets["modal"] = "10.5|month";
            Assert(ModalProvider.Allowance() == 10.5, "A fractional monthly budget was not the allowance.");
            Settings.Current.Budgets["modal"] = "10|week";
            Assert(ModalProvider.Allowance() == null, "A weekly budget was treated as the monthly allowance.");
            Settings.Current.Budgets["modal"] = "10|day";
            Assert(ModalProvider.Allowance() == null, "A daily budget was treated as the monthly allowance.");
            Settings.Current.Budgets["modal"] = "0|month";
            Assert(ModalProvider.Allowance() == null, "A zero budget was an allowance.");
            Settings.Current.Budgets.Remove("modal");
            Assert(ModalProvider.Allowance() == null, "No budget still produced an allowance.");
        }

        private static void DetailNames()
        {
            Assert(ModalProvider.DetailName("network_egress_allowance") == "Network egress allowance" && ModalProvider.DetailName("llm_tokens") == "LLM tokens",
                "A known key is not named in words.");
            Assert(ModalProvider.DetailName("sandbox_gpu_time") == "Sandbox gpu time" && ModalProvider.DetailName("_") == "_", "A new key is not read as its words.");
            try
            {
                L.Init("it");
                Assert(ModalProvider.DetailName("credits") == "Crediti" && ModalProvider.DetailName("free_storage") == "Spazio di archiviazione gratuito", "A known key is not translated.");
            }
            finally { L.Init("en"); }
        }

        private static void RenewalText()
        {
            var plain = ModalProvider.Parse("{\"metered_cost\":\"15\"}", null);
            Assert(plain != null && plain.Windows[0].Spent == null, "The no-budget window was not a plain amount.");
            var month = plain.Windows[0];
            string dated = L.F("renews {0}", month.ResetsAt.Value.ToString("d MMM", L.Culture));
            Assert(Ui.ResetText(month, plain) == dated, "A month with no budget did not use the date: " + Ui.ResetText(month, plain));

            var budgeted = ModalProvider.Parse("{\"metered_cost\":\"12\"}", 30.0);
            var money = budgeted.Windows[0];
            string moneyDated = L.F("renews {0}", money.ResetsAt.Value.ToString("d MMM", L.Culture));
            Assert(Ui.ResetText(money, budgeted) == moneyDated, "A budgeted month did not use the date: " + Ui.ResetText(money, budgeted));

            var week = new UsageWindow { Label = "Week", Short = UsageWindow.ShortWeek, StartedAt = DateTime.Now, ResetsAt = DateTime.Now.AddDays(6) };
            string weekText = Ui.ResetText(week, null);
            Assert(weekText.StartsWith("resets ") && weekText.IndexOf(week.ResetsAt.Value.ToString("d MMM", L.Culture)) < 0,
                "A reset within a week used the calendar date: " + weekText);
            var session = new UsageWindow { StartedAt = DateTime.Now, ResetsAt = DateTime.Now.AddHours(3) };
            Assert(Ui.ResetText(session, null).Contains("→"), "A short session lost its time span: " + Ui.ResetText(session, null));
        }
    }
}
