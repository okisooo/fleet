using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FleetPanel
{
    // RunPod in the "API & credits" card. A GPU pod bills by the second while it
    // runs, so the row answers two questions at a glance: is a GPU running right
    // now (red, with its burn per hour and how long it has run), and how long the
    // credit lasts. Opened, it lists the spend and every pod.
    internal sealed partial class PanelView
    {
        /// <summary>"41m", "1h 12m", "2d 3h": how long a pod has run.</summary>
        private static string Duration(double seconds)
        {
            var s = (long)Math.Max(0, seconds);
            if (s < 3600) return Math.Max(1, s / 60) + "m";
            if (s < 86400) return s / 3600 + "h" + (s / 60 % 60 > 0 ? " " + s / 60 % 60 + "m" : "");
            return s / 86400 + "d" + (s / 3600 % 24 > 0 ? " " + s / 3600 % 24 + "h" : "");
        }

        /// <summary>How long a pod has run now: its uptime at the reading plus the time since,
        /// unless the reading is old, when it stays as it was last seen.</summary>
        private Func<double?> Uptime(Provider p, Pod pod)
        {
            var read = p.FreshAt ?? data.Ts;
            var stale = p.Gpu.Stale;
            return () => pod.Uptime == null ? (double?)null : pod.Uptime.Value + (stale ? 0 : Math.Max(0, Clock.Now() - read));
        }

        private static string PodGpu(Pod pod) =>
            (pod.GpuName != "" ? pod.GpuName : "GPU") + (pod.Count > 1 ? " ×" + pod.Count : "");

        private static double? RunsOutAt(Gpu gpu) =>
            gpu.HoursLeft == null ? (double?)null : Clock.Now() + gpu.HoursLeft.Value * 3600;

        private FrameworkElement GpuSummary(Provider p, Gpu gpu)
        {
            var grid = new Grid { Background = Brushes.Transparent };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Indent) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TimeColumn) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(21) });

            grid.Children.Add(InlayIcon(p.Icon, p.Mark, 15, p.Id));

            var running = gpu.Pods.Where(x => x.Running).ToList();
            var name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            name.Inlines.Add(Run(p.Name, 12.5, theme.Text, FontWeights.Bold));
            name.Inlines.Add(Run("  GPU", 11, theme.TextSecondary));
            Grid.SetColumn(name, 1);
            grid.Children.Add(name);

            // The burn per hour sits where other rows keep their reset time.
            var burn = Text(gpu.SpendHr != null ? Format.Money(gpu.SpendHr.Value) + "/h" : "", 11.5,
                running.Count > 0 ? theme.CriticalText : theme.TextSecondary, running.Count > 0 ? FontWeights.Bold : (FontWeight?)null, tabular: true);
            burn.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(burn, 2);
            grid.Children.Add(burn);

            var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (running.Count > 0)
            {
                var pod = running[0];
                line.Children.Add(new Ellipse
                {
                    Width = 7, Height = 7, Fill = Brush(theme.Critical), VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 5, 0),
                });
                var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                label.Inlines.Add(Run(PodGpu(pod) + " running", 11, theme.CriticalText, FontWeights.Bold));
                if (running.Count > 1) label.Inlines.Add(Run(" +" + (running.Count - 1), 11, theme.CriticalText, FontWeights.Bold));
                var since = Run("", 11, theme.TextSecondary);
                label.Inlines.Add(since);
                var uptime = Uptime(p, pod);
                tickers.Add(() => since.Text = uptime() is double up ? " · " + Duration(up) : "");
                line.Children.Add(label);
            }
            else
            {
                var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                label.Inlines.Add(Run("No GPU running", 11, theme.TextSecondary));
                if (gpu.Today != null) label.Inlines.Add(Run(" · " + Format.Money(gpu.Today.Value) + " today", 11, theme.TextTertiary));
                line.Children.Add(label);
            }
            Grid.SetRow(line, 1);
            Grid.SetColumn(line, 1);
            grid.Children.Add(line);

            var balance = LcdBadge(gpu.Balance != null ? Format.Money(gpu.Balance.Value, compact: true) : "—", gpu.Low ? "high" : "calm", minWidth: 48);
            balance.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetRow(balance, 1);
            Grid.SetColumn(balance, 2);
            grid.Children.Add(balance);
            if (p.FreshStale || gpu.Stale)
            {
                line.Opacity = 0.55;
                balance.Opacity = 0.55;
            }

            var alerts = new List<FrameworkElement>();
            if (gpu.Low)
            {
                var low = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var warn = Sprite("warning.png", 11);
                if (warn != null)
                {
                    warn.Margin = new Thickness(0, 0, 4, 0);
                    low.Children.Add(warn);
                }
                var hours = gpu.HoursLeft != null && running.Count > 0 ? " · lasts about " + Math.Max(1, Math.Round(gpu.HoursLeft.Value)) + " h at this rate" : "";
                low.Children.Add(Text("Low balance" + hours, 11, theme.CriticalText, FontWeights.SemiBold));
                alerts.Add(low);
            }
            alerts.AddRange(AlertLines(p));
            foreach (var alert in alerts.Take(2))
            {
                var r = grid.RowDefinitions.Count;
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(18) });
                Grid.SetRow(alert, r);
                Grid.SetColumn(alert, 1);
                Grid.SetColumnSpan(alert, 2);
                grid.Children.Add(alert);
            }

            grid.ToolTip = GpuTip(p, gpu);
            ToolTipService.SetInitialShowDelay(grid, 400);
            AutomationName(grid, p.Name + ", " + (running.Count > 0 ? PodGpu(running[0]) + " running" : "no GPU running")
                + (gpu.SpendHr != null ? ", " + Format.Money(gpu.SpendHr.Value) + " an hour" : "")
                + (gpu.Balance != null ? ", " + Format.Money(gpu.Balance.Value) + " left" : "")
                + (gpu.Low ? ", balance low" : ""));
            return grid;
        }

        private string GpuTip(Provider p, Gpu gpu)
        {
            var tip = new List<string>();
            if (gpu.Balance != null)
            {
                var lasts = RunsOutAt(gpu);
                tip.Add(Format.Money(gpu.Balance.Value) + " credit"
                    + (gpu.SpendHr != null && gpu.SpendHr > 0 ? ", burning " + Format.Money(gpu.SpendHr.Value) + " an hour" : "")
                    + (lasts != null ? ": lasts until about " + Clock.When(lasts) : "") + ".");
            }
            if (gpu.Today != null || gpu.Month != null)
            {
                tip.Add("Spent " + (gpu.Today != null ? Format.Money(gpu.Today.Value) + " today" : "")
                    + (gpu.Today != null && gpu.Month != null ? ", " : "")
                    + (gpu.Month != null ? Format.Money(gpu.Month.Value) + " this month" : "") + " (UTC days).");
            }
            foreach (var pod in gpu.Pods.Take(4))
            {
                tip.Add(pod.Name + ": " + PodGpu(pod)
                    + (pod.CostHr != null ? ", " + Format.Money(pod.CostHr.Value) + "/h" : "")
                    + ", " + (pod.Running ? "running" + (Uptime(p, pod)() is double up ? " for " + Duration(up) : "") : pod.Status.ToLowerInvariant()));
            }
            if (gpu.Pods.Count == 0) tip.Add("No pods.");
            tip.Add("Stopped pods still bill for their disk. Click for details.");
            return string.Join("\n", tip);
        }

        private FrameworkElement GpuExpanded(Provider p, Gpu gpu)
        {
            var inner = new StackPanel { Background = Brushes.Transparent };
            var sheet = new Grid();
            sheet.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(KeyColumn) });
            sheet.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (gpu.Balance != null) Pair(sheet, "Balance", Value(Format.Money(gpu.Balance.Value)));
            if (gpu.SpendHr != null) Pair(sheet, "Burn rate", Value(Format.Money(gpu.SpendHr.Value) + " an hour"));
            var lasts = RunsOutAt(gpu);
            if (lasts != null) Pair(sheet, "Lasts until", Value("about " + Clock.When(lasts)));
            if (gpu.Today != null) Pair(sheet, "Today (UTC)", Value(Format.Money(gpu.Today.Value)));
            if (gpu.Month != null) Pair(sheet, "This month", Value(Format.Money(gpu.Month.Value)));
            inner.Children.Add(sheet);

            var pods = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            pods.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pods.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var head = Text(gpu.Pods.Count == 0 ? "No pods" : gpu.Pods.Count == 1 ? "1 pod" : gpu.Pods.Count + " pods", 11, theme.TextSecondary, FontWeights.SemiBold);
            pods.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            pods.Children.Add(head);
            foreach (var pod in gpu.Pods)
            {
                var r = pods.RowDefinitions.Count;
                pods.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var left = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 8, 2) };
                left.Inlines.Add(Run(pod.Name, 11, theme.Text, FontWeights.Bold));
                left.Inlines.Add(Run("  " + PodGpu(pod), 11, theme.TextSecondary));
                Grid.SetRow(left, r);
                pods.Children.Add(left);

                var right = new TextBlock { Margin = new Thickness(0, 2, 0, 2), HorizontalAlignment = HorizontalAlignment.Right };
                Typography.SetNumeralAlignment(right, FontNumeralAlignment.Tabular);
                if (pod.CostHr != null) right.Inlines.Add(Run(Format.Money(pod.CostHr.Value) + "/h · ", 11, theme.TextSecondary));
                if (pod.Running)
                {
                    var state = Run("Running", 11, theme.CriticalText, FontWeights.Bold);
                    right.Inlines.Add(state);
                    var uptime = Uptime(p, pod);
                    tickers.Add(() => state.Text = uptime() is double up ? "Running " + Duration(up) : "Running");
                }
                else
                {
                    right.Inlines.Add(Run(pod.Status, 11, theme.TextSecondary));
                }
                Grid.SetRow(right, r);
                Grid.SetColumn(right, 1);
                pods.Children.Add(right);
            }
            inner.Children.Add(pods);

            var note = Text("RunPod bills a pod by the second while it runs, and a stopped pod's disk by the hour. "
                + "Fleet reads RunPod every minute.", 11, theme.TextSecondary);
            note.TextWrapping = TextWrapping.Wrap;
            note.TextTrimming = TextTrimming.None;
            note.Margin = new Thickness(0, 6, 0, 7);
            inner.Children.Add(note);
            inner.Children.Add(Button("Open pods", "Open your pods in the RunPod console", () => ActionClicked?.Invoke("runpod-pods")));
            return WrapExpanded(inner);
        }
    }
}
