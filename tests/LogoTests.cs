using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AIMeter
{
    /// <summary>Service logos on a PC without the Claude, Codex or Copilot apps: every service still draws something readable.</summary>
    internal static class LogoTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("Without installed apps every service shows a readable logo or monogram", NoInstalledApps);
            test("An unknown service gets its own initial, not another app's icon", UnknownService);
            test("Without the apps, Copilot, ChatGPT, Grok and Modal show their bundled official logos and Claude its initial", BundledLogos);
            test("Built-in brand colours stay readable against the bar track and pick contrasting monogram letters", BrandContrast);
        }

        private static void BundledLogos()
        {
            // The assets live in the repository; the tests otherwise run from PowerShell's folder.
            string previous = Environment.GetEnvironmentVariable("AIMETER_HOME");
            ClearCache();
            Ui.NoInstalledApps = true;
            try
            {
                Environment.SetEnvironmentVariable("AIMETER_HOME", Environment.GetEnvironmentVariable("AIMETER_REPOSITORY") ?? Environment.CurrentDirectory);
                foreach (bool dark in new[] { true, false })
                {
                    foreach (string id in new[] { "openai", "copilot", "grok", "modal" })
                    {
                        var image = Ui.Logo(id, 16, dark) as Image;
                        Assert(image != null && image.Source != null, "The bundled " + id + " logo was not used (" + (dark ? "dark" : "light") + ").");
                    }
                    // xAI allows its Grok mark only unaltered, and it reaches the corners of its square.
                    Assert(((Image)Ui.Logo("grok", 16, dark)).Clip == null, "The Grok mark has its corners rounded off.");
                    var claude = Ui.Logo("claude", 16, dark) as Border;
                    Assert(claude != null && ((TextBlock)claude.Child).Text == "C", "Claude did not fall back to its initial.");
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("AIMETER_HOME", previous);
                Ui.NoInstalledApps = false;
                ClearCache();
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static void NoInstalledApps()
        {
            ClearCache();
            Ui.NoInstalledApps = true;
            try
            {
                foreach (bool dark in new[] { true, false })
                    foreach (string id in new[] { "claude", "openai", "copilot", "antigravity", "grok", "modal" })
                        AssertReadable(id, dark);
                var letters = new[] { "claude", "openai", "copilot", "antigravity", "grok", "modal" }.Select(Ui.MonogramText).ToList();
                Assert(letters.Distinct().Count() == letters.Count, "Two built-in services share a monogram: " + string.Join(", ", letters));
                var modal = Ui.Logo("modal", 16, true) as Border;
                Assert(modal != null && ((TextBlock)modal.Child).Text == "Mo", "Modal did not fall back to its Mo monogram.");
            }
            finally
            {
                Ui.NoInstalledApps = false;
                ClearCache();
            }
        }

        private static void UnknownService()
        {
            ClearCache();
            try
            {
                var logo = Ui.Logo("fixture", 16, true) as Border;
                Assert(logo != null && ((TextBlock)logo.Child).Text == "F", "An unknown service did not fall back to its initial.");
                AssertReadable("fixture", true);
            }
            finally { ClearCache(); }
        }

        /// <summary>The logo must be an image with a source or a monogram with real letters, and cover most of its square once rendered.</summary>
        private static void AssertReadable(string id, bool dark)
        {
            string where = id + (dark ? " (dark)" : " (light)");
            var logo = Ui.Logo(id, 16, dark);
            var image = logo as Image;
            var monogram = logo as Border;
            if (image != null) Assert(image.Source != null, "The " + where + " logo has no image.");
            else
            {
                var text = monogram == null ? null : monogram.Child as TextBlock;
                Assert(text != null && !string.IsNullOrWhiteSpace(text.Text) && text.Text != "?", "The " + where + " monogram is not readable.");
            }

            // Render with the same palette the taskbar pill uses: a missing brand colour would leave only white letters.
            var host = new Border { Child = logo };
            host.Resources.MergedDictionaries.Add(Theme.BuildPalette(dark));
            host.Measure(new Size(16, 16));
            host.Arrange(new Rect(0, 0, 16, 16));
            var bitmap = new RenderTargetBitmap(16, 16, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(host);
            var pixels = new byte[16 * 16 * 4];
            bitmap.CopyPixels(pixels, 16 * 4, 0);
            int opaque = 0;
            for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] > 0) opaque++;
            Assert(opaque >= 128, "The " + where + " logo is almost empty when drawn (" + opaque + " of 256 pixels).");
        }

        private static void BrandContrast()
        {
            ClearCache();
            Ui.NoInstalledApps = true;
            try
            {
                foreach (bool dark in new[] { true, false })
                {
                    var pal = Theme.BuildPalette(dark);
                    // Effective track colour: Flyout -> Card -> Track composite.
                    Color trackBg = Blend(Blend(((SolidColorBrush)pal["Flyout"]).Color, ((SolidColorBrush)pal["Card"]).Color), ((SolidColorBrush)pal["Track"]).Color);
                    foreach (string id in new[] { "claude", "openai", "copilot", "antigravity", "grok", "modal" })
                    {
                        var brush = pal[Ui.BrandBrush(id)] as SolidColorBrush;
                        Assert(brush != null, "Missing brand brush for " + id);
                        double ratio = Theme.ContrastRatio(brush.Color, trackBg);
                        Assert(ratio >= 2.0, "Low track contrast for " + id + (dark ? " (dark)" : " (light)") + ": " + ratio.ToString("0.00"));
                    }
                    // Verify resolved Border.Background (including opposite palette vs Theme.Dark) on monogram badges.
                    AssertMonogramContrast("grok", dark, 4.5);
                    AssertMonogramContrast("modal", dark, 4.5);
                    AssertMonogramContrast("claude", dark, 4.0);
                    foreach (var d in Definitions.All)
                        if (Ui.Logo(d.Id, 16, dark) is Border) AssertMonogramContrast(d.Id, dark, 3.0);
                    // Default JSON definition colour (#A9ACF5 dark / #5B5FC7 light) also flips foreground cleanly.
                    Assert(Theme.IsLight(0xFFA9ACF5) && !Theme.IsLight(0xFF5B5FC7), "Default definition colour contrast selection was wrong.");
                }
            }
            finally
            {
                Ui.NoInstalledApps = false;
                ClearCache();
            }
        }

        private static void AssertMonogramContrast(string id, bool dark, double minRatio)
        {
            var host = new Border();
            host.Resources.MergedDictionaries.Add(Theme.BuildPalette(dark));
            var badge = Ui.Logo(id, 16, dark) as Border;
            Assert(badge != null, "Expected a monogram badge for " + id);
            host.Child = badge;
            host.Measure(new Size(16, 16));
            host.Arrange(new Rect(0, 0, 16, 16));
            var text = badge.Child as TextBlock;
            var fg = text == null ? null : text.Foreground as SolidColorBrush;
            var bg = badge.Background as SolidColorBrush;
            Assert(fg != null && bg != null, "Missing resolved monogram colours for " + id);
            double ratio = Theme.ContrastRatio(fg.Color, bg.Color);
            Assert(ratio >= minRatio, "Low monogram contrast for " + id + (dark ? " (dark)" : " (light)") + ": " + ratio.ToString("0.00"));
        }

        private static Color Blend(Color under, Color over)
        {
            double a = over.A / 255.0;
            return Color.FromRgb(
                (byte)Math.Round(over.R * a + under.R * (1 - a)),
                (byte)Math.Round(over.G * a + under.G * (1 - a)),
                (byte)Math.Round(over.B * a + under.B * (1 - a)));
        }

        private static void ClearCache()
        {
            ((IDictionary)typeof(Ui).GetField("Logos", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null)).Clear();
        }
    }
}
