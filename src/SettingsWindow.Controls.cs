using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace AIMeter
{
    internal partial class SettingsWindow
    {
        // ------------------------------------------------------------ Settings-style controls
        private void Section(string title)
        {
            var t = Ui.Text(title, 14, "Text", FontWeights.SemiBold);
            t.Margin = new Thickness(0, 28, 0, 8);
            page.Children.Add(t);
        }

        /// <summary>
        /// Keep help text 8 px from its heading and associated card.
        /// After a previous card, use 12 px of combined spacing to separate the groups.
        /// </summary>
        private void Hint(string text)
        {
            var t = Ui.Text(text, 12, "Text3");
            t.TextWrapping = TextWrapping.Wrap;
            bool afterTitle = page.Children.Count > 0 && page.Children[page.Children.Count - 1] is TextBlock;
            t.Margin = new Thickness(2, afterTitle ? 0 : 8, 0, 8);
            page.Children.Add(t);
        }

        /// <summary>
        /// A hint whose first mention of another settings page, such as MCP, opens it. A translation that does
        /// not name the page as its navigation label does stays plain text.
        /// </summary>
        private void Hint(string text, string pageName, string pageId)
        {
            Hint(text);
            int at = text.IndexOf(pageName, StringComparison.Ordinal);
            if (at < 0) return;
            var t = (TextBlock)page.Children[page.Children.Count - 1];
            var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(pageName));
            link.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "AccentText");
            link.Click += (o, e) => Open(pageId);
            t.Inlines.Clear();
            t.Inlines.Add(new System.Windows.Documents.Run(text.Substring(0, at)));
            t.Inlines.Add(link);
            t.Inlines.Add(new System.Windows.Documents.Run(text.Substring(at + pageName.Length)));
        }

        private void Group(params FrameworkElement[] rows) { page.Children.Add(Card(rows)); }

        /// <summary>A settings card: rows separated by dividers on the card background.</summary>
        internal static Border Card(params FrameworkElement[] rows)
        {
            var stack = new StackPanel();
            for (int i = 0; i < rows.Length; i++)
            {
                if (i > 0)
                {
                    var div = new Border { Height = 1 };
                    div.SetResourceReference(Border.BackgroundProperty, "Divider");
                    stack.Children.Add(div);
                }
                stack.Children.Add(rows[i]);
            }
            var card = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Child = stack, Margin = new Thickness(0, 0, 0, 4) };
            card.SetResourceReference(Border.BackgroundProperty, "Card");
            card.SetResourceReference(Border.BorderBrushProperty, "CardStroke");
            return card;
        }

        /// <summary>
        /// Build a Settings-style navigation row with a logo, name, status, toggle and chevron.
        /// The entire row navigates except for the toggle.
        /// </summary>
        private static FrameworkElement Link(FrameworkElement icon, string title, string description, FrameworkElement control, Action open)
        {
            var chev = Ui.Glyph("", 12, "Text2");
            chev.VerticalAlignment = VerticalAlignment.Center;
            chev.Margin = new Thickness(16, 0, 0, 0);
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            if (control != null) right.Children.Add(control);
            right.Children.Add(chev);
            var host = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Child = Row(icon, title, description, right) };
            host.MouseEnter += (o, e) => host.SetResourceReference(Border.BackgroundProperty, "SubtleHover");
            host.MouseLeave += (o, e) => host.Background = Brushes.Transparent;
            host.MouseLeftButtonUp += (o, e) =>
            {
                // Do not navigate when the toggle or a reorder button is clicked.
                var d = e.OriginalSource as DependencyObject;
                while (d != null && d != host) { if (d is CheckBox || d is Button) return; d = VisualTreeHelper.GetParent(d); }
                open();
            };
            System.Windows.Automation.AutomationProperties.SetName(host, title);
            return host;
        }

        internal static FrameworkElement Row(FrameworkElement icon, string title, string description, FrameworkElement control, FrameworkElement extra = null)
        {
            // Match Windows Settings card heights: 68 px with an icon, 56 px without, including margins.
            var g = new Grid { MinHeight = icon != null ? 48 : 36, Margin = new Thickness(16, 10, 16, 10) };
            // Reserve a 44 px icon column, widened for service-detail logos.
            double iw = icon != null && !double.IsNaN(icon.Width) ? icon.Width + 16 : 44;
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(44, iw)) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (icon != null)
            {
                icon.HorizontalAlignment = HorizontalAlignment.Left;
                icon.VerticalAlignment = VerticalAlignment.Center;
                g.Children.Add(icon);
            }
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            texts.Children.Add(Ui.Text(title, 14, "Text"));
            if (!string.IsNullOrEmpty(description))
            {
                var d = Ui.Text(description, 12, "Text2");
                d.TextWrapping = TextWrapping.Wrap;
                d.TextTrimming = TextTrimming.None;
                texts.Children.Add(d);
            }
            if (extra != null) { extra.Margin = new Thickness(0, 2, 0, 0); texts.Children.Add(extra); }
            Grid.SetColumn(texts, 1);
            g.Children.Add(texts);
            if (control != null)
            {
                control.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(control, 2);
                g.Children.Add(control);
            }
            return g;
        }

        private static FrameworkElement Pair(FrameworkElement a, FrameworkElement b)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            a.Margin = new Thickness(0, 0, 16, 0);
            a.VerticalAlignment = VerticalAlignment.Center;
            sp.Children.Add(a);
            sp.Children.Add(b);
            return sp;
        }

        internal static CheckBox Toggle(bool value, Action<bool> changed)
        {
            var cb = new CheckBox { IsChecked = value };
            cb.SetResourceReference(FrameworkElement.StyleProperty, "ToggleSwitch");
            cb.Checked += (o, e) => changed(true);
            cb.Unchecked += (o, e) => changed(false);
            return cb;
        }

        private static Button Button(string label, Action click, bool accent)
        {
            var b = new Button { Content = label };
            b.SetResourceReference(FrameworkElement.StyleProperty, accent ? "AccentButton" : "StdButton");
            b.Click += (o, e) => click();
            return b;
        }

        /// <summary>The label and timer of a button that is showing "Copied".</summary>
        private sealed class CopiedState { public object Label; public double MinWidth; public DispatcherTimer Timer; }

        /// <summary>A check mark and "Copied", shown on a copy button after a successful copy.</summary>
        private static FrameworkElement CopiedContent()
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            var check = Ui.Glyph("", 12, "Text");
            check.Margin = new Thickness(0, 0, 6, 0);
            content.Children.Add(check);
            content.Children.Add(new TextBlock { Text = L.T("Copied"), VerticalAlignment = VerticalAlignment.Center });
            return content;
        }

        /// <summary>
        /// Give a copy button, once laid out, room for both its label and the "Copied" confirmation, so showing the
        /// confirmation never moves the buttons beside it. Measuring both contents draws nothing.
        /// </summary>
        internal static void ReserveCopiedWidth(Button button)
        {
            RoutedEventHandler loaded = null;
            loaded = (o, e) =>
            {
                button.Loaded -= loaded;
                button.MinWidth = Math.Max(button.MinWidth, CopiedWidth(button));
            };
            button.Loaded += loaded;
        }

        /// <summary>The width a button needs for the wider of its label and the "Copied" confirmation.</summary>
        internal static double CopiedWidth(Button button)
        {
            // A new content invalidates only the presenter inside the button's template; a direct Measure of the
            // button would return the size cached for the previous content. UpdateLayout runs the pending layout
            // from the presenter up, as rendering would, and draws nothing in between.
            var label = button.Content;
            button.Content = CopiedContent();
            button.UpdateLayout();
            double copied = button.DesiredSize.Width;
            button.Content = label;
            button.UpdateLayout();
            return Math.Max(copied, button.DesiredSize.Width);
        }

        /// <summary>
        /// Confirm a copy on the button itself: for a moment it reads "Copied" with a check mark, then returns to its
        /// label. Screen readers hear the change as a live region. Clicking again while it shows "Copied" restarts
        /// the moment. Use ReserveCopiedWidth so the wider confirmation does not shift the row.
        /// </summary>
        internal static void ShowCopied(Button button, TimeSpan duration)
        {
            var state = button.Tag as CopiedState;
            if (state == null)
            {
                state = new CopiedState { Label = button.Content, MinWidth = button.MinWidth, Timer = new DispatcherTimer { Interval = duration } };
                button.Tag = state;
                state.Timer.Tick += (o, e) =>
                {
                    state.Timer.Stop();
                    button.Tag = null;
                    button.Content = state.Label;
                    button.MinWidth = state.MinWidth;
                    button.ClearValue(AutomationProperties.NameProperty);
                };
                button.MinWidth = Math.Max(state.MinWidth, button.ActualWidth);
                button.Content = CopiedContent();
                AutomationProperties.SetName(button, L.T("Copied"));
                AutomationProperties.SetLiveSetting(button, AutomationLiveSetting.Polite);
                var peer = UIElementAutomationPeer.FromElement(button) ?? UIElementAutomationPeer.CreatePeerForElement(button);
                if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
            state.Timer.Stop();
            state.Timer.Start();
        }

        private static ComboBox Combo(Tuple<string, string>[] options, string selected, Action<string> changed)
        {
            var cb = new ComboBox();
            cb.SetResourceReference(FrameworkElement.StyleProperty, "Combo");
            foreach (var o in options)
            {
                var item = new ComboBoxItem { Content = o.Item2, Tag = o.Item1 };
                cb.Items.Add(item);
                if (o.Item1 == selected) cb.SelectedItem = item;
            }
            if (cb.SelectedIndex < 0 && cb.Items.Count > 0) cb.SelectedIndex = 0;
            cb.SelectionChanged += (o, e) => { var it = cb.SelectedItem as ComboBoxItem; if (it != null) changed((string)it.Tag); };
            return cb;
        }
    }
}
