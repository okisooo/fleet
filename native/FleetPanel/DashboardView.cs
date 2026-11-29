using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace FleetPanel
{
    // The detailed dashboard page inside the fixed-width Aetherware tray flyout.
    internal sealed partial class PanelView
    {
        private FrameworkElement DashboardPage()
        {
            var body = new StackPanel { Margin = new Thickness(0, 2, 0, 4) };
            var status = Text("", 11, theme.TextSecondary);
            status.Margin = new Thickness(2, 0, 2, 8);
            tickers.Add(() => status.Text = data.Live + " live · " + data.Cached + " cached · Updated " + Clock.Ago(data.Ts));
            body.Children.Add(status);

            var stale = DashNote("Readings are older than two minutes. Fleet may be offline or still collecting. Try Refresh.");
            tickers.Add(() => stale.Visibility = data.Ts > 0 && Clock.Now() - data.Ts > 120 ? Visibility.Visible : Visibility.Collapsed);
            body.Children.Add(stale);

            var history = data.History.Where(p => p.Spend != null).ToList();
            if (!data.Cost || data.Summary?.State == "off")
                body.Children.Add(DashNote("Local usage estimates are turned off. Enable API-price estimates in Settings to see activity and token history."));
            else if (data.Summary?.State == "indexing")
                body.Children.Add(DashNote("Reading local agent logs… Provider limits remain available while history is indexed."));
            else if (history.Count == 0)
                body.Children.Add(DashNote("No local token history yet. Activity and API-price estimates appear after Claude Code or Codex writes usage to its local logs."));
            else
            {
                var kpiStack = new StackPanel();
                var band = new Grid { Margin = new Thickness(0, 2, 0, 6) };
                band.ColumnDefinitions.Add(new ColumnDefinition());
                band.ColumnDefinitions.Add(new ColumnDefinition());
                var totals = new[] { history.Sum(p => p.Spend.Today?.Cost ?? 0), history.Sum(p => p.Spend.Week?.Cost ?? 0), history.Sum(p => p.Spend.Month?.Cost ?? 0), history.Sum(p => p.Spend.Today?.Tokens ?? 0) };
                var labels = new[] { "Today", "Last 7 days", "Last 30 days", "Tokens today" };
                for (var i = 0; i < labels.Length; i++)
                {
                    if (i % 2 == 0) band.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var cell = new StackPanel { Margin = new Thickness(i % 2 == 0 ? 0 : 4, 0, i % 2 == 0 ? 4 : 0, 7) };
                    var lbl = Text(labels[i], 10.5, theme.TextSecondary, FontWeights.SemiBold);
                    lbl.Margin = new Thickness(1, 0, 0, 3);
                    cell.Children.Add(lbl);

                    var figureText = i == 3 ? Format.Tokens(totals[i]) : Format.Money(totals[i]);
                    var lcd = LcdPanel(figureText, 16);
                    cell.Children.Add(lcd);
                    Grid.SetColumn(cell, i % 2);
                    Grid.SetRow(cell, i / 2);
                    band.Children.Add(cell);
                }
                kpiStack.Children.Add(band);
                var basis = Text("Claude Code and Codex tokens at API list prices. Subscriptions are not billed per token.", 10.5, theme.TextTertiary);
                basis.TextWrapping = TextWrapping.Wrap;
                kpiStack.Children.Add(basis);
                body.Children.Add(DashCard("API value from local logs", kpiStack, inlayKey: "antigrav"));

                var charts = new List<FrameworkElement>();
                var days = history.SelectMany(p => p.Spend.Daily).GroupBy(d => d.Label).OrderBy(g => g.Key)
                    .Select(g => new Day { Label = g.Key, Cost = g.Sum(d => d.Cost), Tokens = g.Sum(d => d.Tokens) }).ToList();
                if (days.Count > 0)
                    charts.Add(DashChart("Daily activity · last 14 days", days, days[0].Label, days[days.Count - 1].Label));
                var hours = Enumerable.Range(0, 24).Select(i => new Day { Label = (24 - i) + " h ago", Cost = history.Sum(p => p.Spend.Hourly.ElementAtOrDefault(i)) }).ToList();
                charts.Add(DashChart("Hourly activity · last 24 hours", hours, "24 h ago", "now"));
                body.Children.Add(DashStack(charts));
            }

            var upcoming = UpcomingResets();
            if (upcoming.Count > 0 || data.Tokens.Count > 0)
            {
                var list = new StackPanel();
                if (data.Tokens.Count > 0) list.Children.Add(TokensRow());
                foreach (var line in upcoming) list.Children.Add(ResetRow(line));
                body.Children.Add(DashCard("Resets", list, inlayKey: "lilac"));
            }

            body.Children.Add(DashTitle("Providers and limits"));
            if (data.Providers.Count == 0 && data.Inactive.Count == 0)
                body.Children.Add(DashNote("No providers connected yet. Sign in to a supported client or connect a Claude API key in Settings."));
            body.Children.Add(DashStack(data.Providers.Select(DashProvider).ToList()));
            foreach (var item in data.Inactive)
            {
                var row = new DockPanel { Margin = new Thickness(2, 4, 2, 6) };
                if (item.Action != "")
                {
                    var action = Button(item.Action == "api-settings" ? "Settings" : item.Action == "claude-sign-in" ? "Sign in" : "Reconnect",
                        item.Tooltip, () => ActionClicked?.Invoke(item.Action));
                    DockPanel.SetDock(action, Dock.Right); row.Children.Add(action);
                }
                var note = Text(item.Name + " · " + item.Label, 11.5, theme.TextSecondary);
                note.TextWrapping = TextWrapping.Wrap; note.ToolTip = item.Tooltip;
                row.Children.Add(note); body.Children.Add(row);
            }

            if (history.Count > 0)
            {
                body.Children.Add(DashTitle("Local usage detail"));
                foreach (var provider in history)
                {
                    var spend = provider.Spend;
                    var detail = new StackPanel();
                    var table = DashTable(new[] { "Period", "API value", "Tokens" }, 1.25, 1.15, 1.0);
                    foreach (var pair in new[] { ("Today", spend.Today), ("7 days", spend.Week), ("30 days", spend.Month) })
                        if (pair.Item2 != null)
                        {
                            var t = pair.Item2;
                            DashRow(table, pair.Item1, Format.Money(t.Cost), Format.Tokens(t.Tokens));
                        }
                    detail.Children.Add(table);
                    var tokens = DashTable(new[] { "Token type", "Today", "7 d", "30 d" }, 1.45, 1, 1, 1);
                    Func<Func<Totals, double>, string[]> values = select => new[] { spend.Today, spend.Week, spend.Month }
                        .Select(t => t == null ? "—" : Format.Tokens(select(t))).ToArray();
                    foreach (var pair in new[] { ("Input", (Func<Totals, double>)(t => t.Input)), ("Output", (Func<Totals, double>)(t => t.Output)),
                        ("Cache read", (Func<Totals, double>)(t => t.CacheRead)), ("Cache write", (Func<Totals, double>)(t => t.CacheWrite)) })
                        DashRow(tokens, new[] { pair.Item1 }.Concat(values(pair.Item2)).ToArray());
                    detail.Children.Add(tokens);
                    if (spend.CostPerHour != null)
                        detail.Children.Add(Text("Recent pace: " + Format.Money(spend.CostPerHour.Value) + "/h · " + Format.Tokens(spend.TokensPerMin ?? 0) + " tokens/min", 11, theme.TextSecondary));
                    body.Children.Add(DashCard(provider.Name + " · token breakdown", detail, provider));
                    body.Children.Add(DashStack(new List<FrameworkElement> {
                        DashShares(provider.Name + " · top models, 7 d", spend.Models, true, provider.Id),
                        DashShares(provider.Name + " · top projects, 7 d", spend.Projects, false, provider.Id)
                    }));
                }
                if (history.Any(p => p.Spend.Estimated))
                    body.Children.Add(DashNote("Some models use an estimated family price. These figures can change when published prices change."));
                var unpriced = history.Sum(p => p.Spend.Unpriced);
                if (unpriced > 0)
                    body.Children.Add(DashNote(unpriced.ToString("N0", CultureInfo.InvariantCulture) + " messages have no known model price and are excluded from the API-value estimate."));
            }
            if (data.Cost && data.LogFiles != null)
            {
                var coverage = "Local log coverage: " + data.LogFiles.Value.ToString("N0", CultureInfo.InvariantCulture) + " files";
                if (data.PendingFiles > 0) coverage += " · " + data.PendingFiles + " pending";
                if (data.SkippedArchives > 0) coverage += " · " + data.SkippedArchives + " compressed Codex archives not indexed; totals are incomplete";
                var note = Text(coverage, 11, data.SkippedArchives > 0 ? theme.CautionText : theme.TextTertiary);
                note.TextWrapping = TextWrapping.Wrap; note.Margin = new Thickness(2, 8, 2, 0);
                body.Children.Add(note);
            }
            Tick();
            return body;
        }

        private Border LcdPanel(string text, double fontSize)
        {
            var inner = new Grid();
            inner.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = theme.LcdGlass });
            inner.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = theme.LcdScan, Opacity = theme.Light ? 0.55 : 0.40, IsHitTestVisible = false });
            var readout = new TextBlock
            {
                Text = text,
                FontFamily = LcdFont,
                FontSize = fontSize,
                Foreground = Brush(theme.LcdText),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(8, 2, 8, 3),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Typography.SetNumeralAlignment(readout, FontNumeralAlignment.Tabular);
            inner.Children.Add(readout);
            return new Border
            {
                Height = 28,
                Padding = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Background = Brush(theme.LcdWellEdge),
                BorderBrush = theme.RecessRim,
                BorderThickness = new Thickness(1),
                Child = inner,
            };
        }

        private FrameworkElement DashProvider(Provider p)
        {
            var body = new StackPanel();
            var status = Text("", 11, p.FreshStale ? theme.CautionText : theme.TextSecondary);
            status.TextWrapping = TextWrapping.Wrap;
            tickers.Add(() => status.Text = (p.Plan != "" ? p.Plan + " · " : "") +
                (p.FreshKind != "" ? "Cached " + Clock.Ago(p.FreshAt ?? data.Ts) + (p.FreshReason != "" ? " · " + p.FreshReason : "") : "Live reading"));
            body.Children.Add(status);
            var rows = (p.AllGroups.Count > 0 ? p.AllGroups : p.Groups).SelectMany(g => g.Rows.Select(r => new { Group = g.Title, Row = r })).ToList();
            if (rows.Count > 0)
            {
                var table = DashTable(new[] { "Limit", data.Units == "left" ? "Left" : "Used", "Resets" }, 1.85, 0.75, 1.9);
                foreach (var item in rows)
                {
                    var row = item.Row;
                    var label = (item.Group != "" ? item.Group + " · " : "") + row.Label;
                    if (row.Pct == null)
                    {
                        DashRow(table, label, row.Value);
                        var fact = table.Children.OfType<TextBlock>().Last();
                        Grid.SetColumnSpan(fact, 2);
                        if (row.Tokens.Count > 0) fact.ToolTip = TokenExpiries(row);
                        continue;
                    }
                    var index = DashRow(table, label, Figure(row), row.ResetAt == null ? "—" : Clock.Day(row.ResetAt));
                    var reset = table.Children.OfType<TextBlock>().Last();
                    if (row.ResetAt != null)
                    {
                        tickers.Add(() => reset.Text = Clock.Day(row.ResetAt) + " · " + Clock.Left(row.ResetAt));
                        reset.ToolTip = Clock.Full(ResetVerb(row), row.ResetAt);
                    }
                    if (row.Pct != null)
                    {
                        var used = row.Pct.Value;
                        var valueCell = table.Children.OfType<TextBlock>().First(c => Grid.GetRow(c) == index && Grid.GetColumn(c) == 1);
                        valueCell.Foreground = Brush(used >= 95 ? theme.CriticalText : used >= 80 ? theme.CautionText : theme.Text);
                        valueCell.FontWeight = FontWeights.Bold;
                        var pace = Pace(row, out var tone);
                        valueCell.ToolTip = pace;
                        foreach (var cell in table.Children.OfType<TextBlock>().Where(c => Grid.GetRow(c) == index))
                            cell.Margin = new Thickness(0, 4, cell == reset ? 0 : 8, 10);
                        var gauge = new DashboardGauge(theme, Shown(used), used)
                        {
                            Height = 4, VerticalAlignment = VerticalAlignment.Bottom,
                            Margin = new Thickness(0, 0, 0, 3), ToolTip = Math.Round(used) + "% used · " + pace,
                        };
                        Grid.SetRow(gauge, index); Grid.SetColumnSpan(gauge, 3); table.Children.Add(gauge);
                    }
                }
                body.Children.Add(table);
            }
            else if (p.Balance != null)
            {
                var bal = LcdPanel(p.Balance.Value + " · " + p.Balance.Label, 14);
                bal.Margin = new Thickness(0, 6, 0, 2);
                body.Children.Add(bal);
            }
            if (p.AccountMode == "connection")
            {
                var note = Text("Key connected. Promotional credit balance and expiry are shown in Claude Console.", 11, theme.TextSecondary);
                note.TextWrapping = TextWrapping.Wrap; body.Children.Add(note);
            }
            if (p.AccountMode == "spend")
            {
                var note = Text("Organization spending · UTC days. Reports can lag and exclude Priority Tier. This is separate from local API-value estimates.", 11, theme.TextSecondary);
                note.TextWrapping = TextWrapping.Wrap; body.Children.Add(note);
            }
            if (p.AccountMode != "")
            {
                var billing = Button("Open billing", "View promotional credits and billing in Claude Console", () => ActionClicked?.Invoke("anthropic-billing"));
                billing.HorizontalAlignment = HorizontalAlignment.Left; billing.Margin = new Thickness(0, 8, 0, 0); body.Children.Add(billing);
            }
            if (p.Detail != "" && p.FreshKind != "") body.ToolTip = p.Detail;
            return DashCard(p.Name, body, p);
        }

        private FrameworkElement DashShares(string title, IList<Share> shares, bool models, string inlayKey = null)
        {
            var table = DashTable(models ? new[] { "Model", "API value", "Tokens" } : new[] { "Project", "API value" }, models ? new[] { 2.1, 1.0, 1.0 } : new[] { 2.2, 1.0 });
            foreach (var share in shares)
                if (models) DashRow(table, share.Name, Format.Money(share.Cost), Format.Tokens(share.Tokens));
                else DashRow(table, share.Name, Format.Money(share.Cost));
            return DashCard(title, shares.Count > 0 ? (FrameworkElement)table : Text("No recorded usage in this period.", 11, theme.TextSecondary), inlayKey: inlayKey);
        }

        private FrameworkElement DashChart(string title, IList<Day> days, string first, string last)
        {
            var body = new StackPanel();
            body.Children.Add(Text("API value · peak " + Format.Money(days.Max(d => d.Cost)), 11, theme.TextSecondary));
            if (days.All(d => d.Cost <= 0))
            {
                var empty = Text("No priced activity in this period.", 11.5, theme.TextSecondary);
                empty.Margin = new Thickness(0, 22, 0, 22); body.Children.Add(empty);
            }
            else
            {
                var well = new Border
                {
                    Child = new DashboardChart(theme, days) { Height = 82 },
                    Padding = new Thickness(6, 6, 6, 4),
                    Margin = new Thickness(0, 6, 0, 4),
                    CornerRadius = new CornerRadius(5),
                    Background = theme.SubWellFill,
                    BorderBrush = theme.RecessRim,
                    BorderThickness = new Thickness(1),
                };
                body.Children.Add(well);
            }
            var axis = new DockPanel();
            var end = Text(last, 10.5, theme.TextTertiary); DockPanel.SetDock(end, Dock.Right); axis.Children.Add(end);
            axis.Children.Add(Text(first, 10.5, theme.TextTertiary)); body.Children.Add(axis);
            return DashCard(title, body, inlayKey: "antigrav");
        }

        private StackPanel DashStack(IList<FrameworkElement> items)
        {
            var stack = new StackPanel();
            foreach (var item in items) stack.Children.Add(item);
            return stack;
        }

        private Border DashCard(string title, FrameworkElement child, Provider provider = null, string inlayKey = null)
        {
            var body = new StackPanel();
            var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            if (provider != null)
            {
                var icon = InlayIcon(provider.Icon, provider.Mark, 15, provider.Id);
                icon.Margin = new Thickness(0, 0, 7, 0);
                DockPanel.SetDock(icon, Dock.Left);
                heading.Children.Add(icon);
            }
            else
            {
                var bar = new Border
                {
                    Width = 8, Height = 3, CornerRadius = new CornerRadius(1.5),
                    Background = Brush(theme.Inlay(inlayKey ?? "antigrav")),
                    Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                };
                DockPanel.SetDock(bar, Dock.Left);
                heading.Children.Add(bar);
            }
            var label = Text(title, 12.5, theme.Text, FontWeights.Bold);
            label.TextWrapping = TextWrapping.Wrap;
            heading.Children.Add(label);
            body.Children.Add(heading);
            body.Children.Add(child);
            return new Border
            {
                Child = body,
                Padding = new Thickness(10, 8, 10, 9),
                Margin = new Thickness(0, 0, 0, 8),
                CornerRadius = new CornerRadius(7),
                Background = theme.BayFill,
                BorderBrush = theme.RecessRim,
                BorderThickness = new Thickness(1),
            };
        }

        private FrameworkElement DashTitle(string title)
        {
            var label = Text(title, 12, theme.TextSecondary, FontWeights.Bold);
            label.Margin = new Thickness(2, 4, 2, 6);
            return label;
        }

        private FrameworkElement DashNote(string text)
        {
            var label = Text(text, 11, theme.TextSecondary);
            label.TextWrapping = TextWrapping.Wrap;
            return new Border
            {
                Child = label, Padding = new Thickness(10, 8, 10, 8),
                Background = theme.SubWellFill, BorderBrush = theme.RecessRim, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 0, 10),
            };
        }

        private Grid DashTable(string[] headers, params double[] widths)
        {
            var table = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            foreach (var width in widths) table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
            DashRow(table, headers);
            foreach (var label in table.Children.OfType<TextBlock>()) { label.Foreground = Brush(theme.TextTertiary); label.FontSize = 10.5; }
            return table;
        }

        private int DashRow(Grid table, params string[] cells)
        {
            var row = table.RowDefinitions.Count; table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < cells.Length; i++)
            {
                var label = Text(cells[i], 11, i == 0 ? theme.TextSecondary : theme.Text, tabular: i > 0);
                label.TextWrapping = i == 0 ? TextWrapping.Wrap : TextWrapping.NoWrap;
                label.TextTrimming = i == 0 ? TextTrimming.None : TextTrimming.CharacterEllipsis;
                label.Margin = new Thickness(0, 4, i == cells.Length - 1 ? 0 : 8, 4);
                label.TextAlignment = i == 0 ? TextAlignment.Left : TextAlignment.Right;
                if (i > 0) label.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetRow(label, row); Grid.SetColumn(label, i); table.Children.Add(label);
            }
            return row;
        }

        private sealed class DashboardGauge : FrameworkElement
        {
            private readonly Theme theme;
            private readonly double shown, used;
            public DashboardGauge(Theme theme, double shown, double used) { this.theme = theme; this.shown = shown; this.used = used; SnapsToDevicePixels = true; }
            protected override void OnRender(DrawingContext dc)
            {
                dc.DrawRoundedRectangle(Brush(theme.LedOff), null, new Rect(0, 0, ActualWidth, 4), 2, 2);
                var width = ActualWidth * Math.Max(0, Math.Min(100, shown)) / 100;
                if (width > 0)
                {
                    var fill = used >= 95 ? theme.Critical : used >= 80 ? theme.Caution : theme.Cyan;
                    dc.DrawRoundedRectangle(Brush(fill), null, new Rect(0, 0, Math.Max(4, width), 4), 2, 2);
                }
            }
        }

        private sealed class DashboardChart : FrameworkElement
        {
            private readonly Theme theme;
            private readonly IList<Day> days;
            public DashboardChart(Theme theme, IList<Day> days)
            {
                this.theme = theme; this.days = days;
                SnapsToDevicePixels = true;
                AutomationName(this, "API-price activity chart; " + days.Count + " buckets. Hover a bar for its value.");
                MouseMove += (s, e) => { var i = Math.Max(0, Math.Min(days.Count - 1, (int)(e.GetPosition(this).X / Math.Max(1, ActualWidth) * days.Count))); ToolTip = days[i].Label + " · " + Format.Money(days[i].Cost); };
            }
            protected override void OnRender(DrawingContext dc)
            {
                base.OnRender(dc);
                var max = days.Max(d => d.Cost);
                if (max <= 0 || ActualWidth <= 0) return;
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
                for (var i = 1; i <= 3; i++) dc.DrawLine(new Pen(Brush(theme.Divider), 1), new Point(0, Math.Round(ActualHeight * i / 3)), new Point(ActualWidth, Math.Round(ActualHeight * i / 3)));
                var step = ActualWidth / days.Count;
                for (var i = 0; i < days.Count; i++)
                {
                    if (days[i].Cost <= 0) continue;
                    var h = Math.Max(2, Math.Round((ActualHeight - 3) * days[i].Cost / max));
                    var x = Math.Round(i * step + 1.5);
                    var barW = Math.Max(2, Math.Round(step - 3));
                    dc.DrawRoundedRectangle(Brush(i == days.Count - 1 ? theme.Cyan : Theme.WithAlpha(theme.Cyan, theme.Light ? 0.68 : 0.62)), null,
                        new Rect(x, ActualHeight - h, barW, h), 1.5, 1.5);
                }
            }
        }
    }
}
