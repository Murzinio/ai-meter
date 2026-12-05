using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Microsoft.Win32;

namespace AIMeter
{
    internal partial class Ui
    {
        /// <summary>
        /// Draw concentric service rings, with Claude outside ChatGPT.
        /// Coloured arcs show remaining quota using the same thresholds as the bars.
        /// </summary>
        public static FrameworkElement RingIcon(IList<Tuple<ProviderState, UsageWindow>> items, double size)
        {
            var g = new Grid { Width = size, Height = size, Background = Brushes.Transparent };
            double t = size * 0.14, gap = size * 0.06, c = size / 2, r = c - t / 2;
            foreach (var it in items.Take(3))
            {
                var track = new System.Windows.Shapes.Ellipse { Width = 2 * r, Height = 2 * r, StrokeThickness = t, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                track.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Track");
                g.Children.Add(track);
                if (it.Item2 != null && it.Item2.Remaining > 0.5)
                {
                    double frac = it.Item2.Remaining / 100;
                    System.Windows.Shapes.Shape arc;
                    if (frac >= 0.995)
                        arc = new System.Windows.Shapes.Ellipse { Width = 2 * r, Height = 2 * r, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    else
                    {
                        double a = frac * 2 * Math.PI;
                        var start = new Point(c, c - r);
                        var end = new Point(c + r * Math.Sin(a), c - r * Math.Cos(a));
                        var fig = new PathFigure { StartPoint = start, IsClosed = false };
                        fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, frac > 0.5, SweepDirection.Clockwise, true));
                        var geo = new PathGeometry();
                        geo.Figures.Add(fig);
                        geo.Freeze();
                        arc = new System.Windows.Shapes.Path { Data = geo, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                    }
                    arc.StrokeThickness = t;
                    arc.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, LevelBrush(it.Item2.Remaining, BrandBrush(it.Item1.Id)));
                    g.Children.Add(arc);
                }
                r -= t + gap;
                if (r <= t) break;
            }
            return g;
        }

        /// <summary>
        /// The taskbar pill's loading state, from start-up until the first reading: two placeholders shaped like
        /// PillRow's items (logo, value and bar), pulsing gently unless Windows animations are turned off. Without it
        /// the pill stays empty, and so invisible, for the first seconds, or 15 s after sign-in.
        /// </summary>
        public static FrameworkElement PillSkeleton()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < 2; i++)
            {
                if (i > 0)
                {
                    var sep = new Border { Width = 1, Margin = new Thickness(10, 2, 10, 2) };
                    sep.SetResourceReference(Border.BackgroundProperty, "Divider");
                    row.Children.Add(sep);
                }
                var item = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var logo = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center };
                logo.SetResourceReference(Border.BackgroundProperty, "Track");
                item.Children.Add(logo);
                var stack = new StackPanel { Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                // The heights of a 12 px value and its 2 px bar, so the pill keeps its size when the reading arrives.
                var value = new Border { Width = 22, Height = 9, CornerRadius = new CornerRadius(2), Margin = new Thickness(2, 3, 2, 4), HorizontalAlignment = HorizontalAlignment.Center };
                value.SetResourceReference(Border.BackgroundProperty, "Track");
                stack.Children.Add(value);
                var bar = new Border { Width = 26, Height = 2, CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 1, 0, 0) };
                bar.SetResourceReference(Border.BackgroundProperty, "Track");
                stack.Children.Add(bar);
                item.Children.Add(stack);
                row.Children.Add(item);
            }
            if (SystemParameters.ClientAreaAnimation)
                row.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, 0.45, TimeSpan.FromMilliseconds(900))
                {
                    AutoReverse = true,
                    RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                    EasingFunction = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut },
                });
            return row;
        }

        /// <summary>Whether the user took this service out of the taskbar pill and the overlay (Settings.PillHidden).</summary>
        private static bool HiddenFromPill(ProviderState p) { return Settings.Current != null && Settings.Current.HiddenFromPill(p.Id); }

        /// <summary>
        /// The cloud services the taskbar pill and the overlay show, in order: those on every surface, without the
        /// ones the user keeps only in the panel, the desktop widget and tooltips.
        /// </summary>
        internal static IEnumerable<ProviderState> PillServices(Snapshot s)
        {
            return s.Shown.Where(p => p.Models == null && !HiddenFromPill(p));
        }

        /// <summary>
        /// Build compact logo, value and bar rows for the overlay and taskbar pill.
        /// The optional dark flag controls logo variants; null follows the app theme.
        /// With every service taken out of the pill, the app's name keeps it visible and clickable.
        /// </summary>
        public static StackPanel PillRow(Snapshot s, string metric, bool? dark)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var p in PillServices(s))
            {
                if (row.Children.Count > 0)
                {
                    var sep = new Border { Width = 1, Margin = new Thickness(10, 2, 10, 2) };
                    sep.SetResourceReference(Border.BackgroundProperty, "Divider");
                    row.Children.Add(sep);
                }
                var item = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var logoHost = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
                logoHost.Children.Add(Logo(p.Id, 16, dark ?? Theme.Dark));
                if (p.Busy > 0)
                {
                    var dot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -2, -2, 0), BorderThickness = new Thickness(1.2) };
                    dot.SetResourceReference(Border.BackgroundProperty, BrandBrush(p.Id));
                    dot.SetResourceReference(Border.BorderBrushProperty, "Fallback");
                    logoHost.Children.Add(dot);
                }
                if (p.OffPeak != null && p.OffPeak.Active)
                {
                    // At the bottom, clear of the working-session dot at the top.
                    var offPeak = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -2), BorderThickness = new Thickness(1.2) };
                    offPeak.SetResourceReference(Border.BackgroundProperty, "Success");
                    offPeak.SetResourceReference(Border.BorderBrushProperty, "Fallback");
                    logoHost.Children.Add(offPeak);
                }
                item.Children.Add(logoHost);

                bool any = false;
                foreach (var w in Shown(p, metric))
                {
                    // Show standalone spending values and cached readings without a live percentage bar.
                    if ((w.NoBar && w.RightText != null) || w.CachedAt.HasValue)
                    {
                        string value = Value(w, p.Usage, ValueStyle.Number);
                        var v = Text(w.CachedAt.HasValue ? L.F("{0} (cached)", value) : value, 12, "Text", FontWeights.SemiBold);
                        v.Margin = new Thickness(7, 0, 0, 0);
                        v.VerticalAlignment = VerticalAlignment.Center;
                        item.Children.Add(v);
                        any = true;
                        continue;
                    }
                    var stack = new StackPanel { Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    // The same value as the card, as a number: the percentage, or the money left on a credit limit.
                    double room = p.Usage.Room(w);
                    var t = Text(Value(w, p.Usage, ValueStyle.Number), 12, "Text", FontWeights.SemiBold);
                    t.HorizontalAlignment = HorizontalAlignment.Center;
                    stack.Children.Add(t);
                    var bar = LimitBar(room, room < w.Remaining ? LevelBrush(room, BrandBrush(p.Id)) : LevelBrush(w, BrandBrush(p.Id)), 2, w.Remaining);
                    bar.Width = 26;
                    bar.Margin = new Thickness(0, 1, 0, 0);
                    stack.Children.Add(bar);
                    item.Children.Add(stack);
                    any = true;
                }
                // Show a standalone balance instead of a percentage.
                var balance = Balance(p);
                if (!any && balance != null) { var t = Text(Value(balance, p.Usage, ValueStyle.Number), 12, "Text", FontWeights.SemiBold); t.Margin = new Thickness(7, 0, 0, 0); item.Children.Add(t); any = true; }
                if (!any) { var t = Text("–", 12, "Text3"); t.Margin = new Thickness(7, 0, 0, 0); item.Children.Add(t); }
                row.Children.Add(item);
            }
            var local = s.Providers.FirstOrDefault(x => x.Models != null);
            if (local != null && local.Running && !HiddenFromPill(local)) row.Children.Add(LocalPill(local, row.Children.Count > 0));
            if (row.Children.Count == 0) row.Children.Add(Text("AI Meter", 12, "Text2"));
            return row;
        }

        /// <summary>
        /// Keep local models separate from cloud services in the pill; show GPU memory usage when known.
        /// Otherwise show the loaded model count, with an activity dot while models are working.
        /// </summary>
        private static FrameworkElement LocalPill(ProviderState p, bool afterCloud)
        {
            var chip = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 2, 7, 2), Margin = new Thickness(afterCloud ? 12 : 0, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            chip.SetResourceReference(Border.BackgroundProperty, "SubtleHover");
            var item = new StackPanel { Orientation = Orientation.Horizontal };
            var iconHost = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
            iconHost.Children.Add(Glyph(LocalGlyph, 14, "Text"));
            if (p.Models.Any(m => m.Busy > 0))
            {
                var dot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -2, -3, 0), BorderThickness = new Thickness(1.2) };
                dot.SetResourceReference(Border.BackgroundProperty, "Success");
                dot.SetResourceReference(Border.BorderBrushProperty, "Fallback");
                iconHost.Children.Add(dot);
            }
            item.Children.Add(iconHost);
            long vram = p.Models.Sum(m => m.Vram), total = p.GpuTotal;
            var stack = new StackPanel { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            // Like a limit: the video memory free (or in use) out of the total, with the bar that matches it.
            string text = vram > 0 && total > 0 ? GpuMemory.Value(p.GpuUsed, total, ValueStyle.Number)
                        : vram > 0 ? GpuMemory.Format(vram) : p.Models.Count.ToString(It);
            var t = Text(text, 12, "Text", FontWeights.SemiBold);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(t);
            if (vram > 0 && total > 0)
            {
                double free = 100 - Math.Min(100, p.GpuUsed * 100.0 / total);
                var bar = LimitBar(free, LevelBrush(free, "Info"), 2);
                bar.Width = 26;
                bar.Margin = new Thickness(0, 1, 0, 0);
                stack.Children.Add(bar);
            }
            item.Children.Add(stack);
            chip.Child = item;
            chip.ToolTip = LocalSummary(p);
            return chip;
        }

        public const string LocalGlyph = "";
    }
}
