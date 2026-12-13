using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace FleetPanel
{
    // The usage page, laid out as recessed Aetherware studio bays:
    // 1) Accounts: each single-pool account on two compact lines (provider + window +
    //    inline pace warning + reset clock; recessed segmented LED meter + cyan LCD
    //    readout + countdown), and multi-pool accounts (Antigravity) showing both model
    //    pools and windows directly without repeating a summary header or table.
    // 2) Resets: waiting reset tokens + unshown secondary resets, with the full
    //    cross-account timeline unfolding in place (ResetsView).
    // 3) API & credits: local API-equivalent telemetry strip (opens Dashboard) +
    //    included API credits and prepaid/monthly API balances.
    internal sealed partial class PanelView
    {
        /// <summary>Wide enough for "Mon 12:26 PM" and "Dec 13 7:48 AM".</summary>
        private const double TimeColumn = 94;
        private const double RowPad = 7;

        private static bool IsMultiPool(Provider p) =>
            p.Groups.Count > 1 && p.Groups.Any(g => !string.IsNullOrEmpty(g.Title));

        private Border BayCard(string title, string rightHint, UIElement child, string automationName, string inlayKey = null)
        {
            var stack = new StackPanel();
            if (!string.IsNullOrEmpty(title))
            {
                var head = new Grid { Height = 18, Margin = new Thickness(RowPad, 1, RowPad, 2) };
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                left.Children.Add(new Border
                {
                    Width = 8, Height = 3, CornerRadius = new CornerRadius(1.5),
                    Background = Brush(theme.Inlay(inlayKey ?? "antigrav")),
                    Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                });
                left.Children.Add(Text(title, 11, theme.TextSecondary, FontWeights.Bold));
                head.Children.Add(left);

                if (!string.IsNullOrEmpty(rightHint))
                {
                    var hint = Text(rightHint, 10.5, theme.TextTertiary);
                    Grid.SetColumn(hint, 1);
                    head.Children.Add(hint);
                }
                stack.Children.Add(head);
            }
            stack.Children.Add(child);

            var bay = new Border
            {
                Child = stack,
                Padding = new Thickness(4, 4, 4, 4),
                Margin = new Thickness(0, 0, 0, 7),
                CornerRadius = new CornerRadius(7),
                Background = theme.BayFill,
                BorderBrush = theme.RecessRim,
                BorderThickness = new Thickness(1),
            };
            AutomationName(bay, automationName);
            return bay;
        }

        private Border ListDivider() => new Border
        {
            Height = 1, Margin = new Thickness(RowPad, 1, RowPad, 1), Background = Brush(theme.Divider), IsHitTestVisible = false,
        };

        /// <summary>Every account with limits, then logins that need attention.</summary>
        private FrameworkElement AccountsCard(List<Provider> accounts)
        {
            var inactive = data.Inactive.Where(item => item.Id != "venice").ToList();
            if (accounts.Count == 0 && inactive.Count == 0)
            {
                return null;
            }
            var list = new StackPanel();
            foreach (var p in accounts)
            {
                if (list.Children.Count > 0) list.Children.Add(ListDivider());
                list.Children.Add(Section(p, AccountSummary(p)));
            }
            foreach (var item in inactive)
            {
                if (list.Children.Count > 0) list.Children.Add(ListDivider());
                var row = InactiveRow(item);
                row.Margin = new Thickness(RowPad, 2, RowPad, 2);
                list.Children.Add(row);
            }
            var unitLabel = Units == "left" ? "Left" : "Used";
            return BayCard("Accounts", accounts.Count > 0 ? unitLabel + " · Resets" : null, list, "Accounts");
        }

        private FrameworkElement InlayIcon(string path, string mark, double size, string inlayKey, double opacity = 1.0)
        {
            var host = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Opacity = opacity };
            host.Children.Add(new Border
            {
                Width = 3, Height = Math.Max(10, size - 2), CornerRadius = new CornerRadius(1.5),
                Background = Brush(theme.Inlay(inlayKey)), Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            host.Children.Add(Icon(path, mark, size));
            return host;
        }

        private FrameworkElement PaceChip(double? runoutAt, string prefix = "out ")
        {
            if (runoutAt == null) return null;
            var chip = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0),
            };
            var warn = Sprite("warning.png", 11);
            if (warn != null)
            {
                warn.Margin = new Thickness(0, 0, 3, 0);
                chip.Children.Add(warn);
            }
            chip.Children.Add(Text(prefix + Clock.Day(runoutAt), 10.5, theme.CautionText, FontWeights.SemiBold, tabular: true));
            var tip = "At this pace it runs out " + Clock.In(runoutAt) + ", " + Clock.Full("on", runoutAt) + ", before it resets.";
            chip.ToolTip = tip;
            ToolTipService.SetInitialShowDelay(chip, 400);
            return chip;
        }

        private static string WindowShortLabel(Row row)
        {
            var s = ShortLabel(row);
            if (string.Equals(s, "5-hour", StringComparison.OrdinalIgnoreCase)) return "5-hour";
            if (string.Equals(s, "Weekly", StringComparison.OrdinalIgnoreCase)) return "Weekly";
            return s.Length > 0 ? char.ToUpperInvariant(s[0]) + s.Substring(1) : "Limit";
        }

        /// <summary>
        /// Multi-pool account (Antigravity): shows header once, then each model pool
        /// (Gemini, Claude &amp; GPT) with both windows directly — active pools get
        /// segmented meters, cyan LCD readouts, pace chips and reset countdowns; unused
        /// pools fold onto one crisp line with both window badges visible.
        /// </summary>
        private FrameworkElement MultiPoolSummary(Provider p)
        {
            var blocked = p.Glance != null && p.Glance.Blocked;
            var outer = new StackPanel { Background = Brushes.Transparent };

            var head = new Grid { Height = 20 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Indent) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            head.Children.Add(InlayIcon(p.Icon, p.Mark, 15, p.Id));

            var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            title.Inlines.Add(Run(p.Name, 13, theme.Text, FontWeights.Bold));
            if (!string.IsNullOrEmpty(p.Plan))
            {
                title.Inlines.Add(Run("  " + p.Plan, 11, theme.TextTertiary));
            }
            Grid.SetColumn(title, 1);
            head.Children.Add(title);

            if (blocked)
            {
                var stopRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var stopIcon = Sprite("stop.png", 11);
                if (stopIcon != null) { stopIcon.Margin = new Thickness(0, 0, 4, 0); stopRow.Children.Add(stopIcon); }
                stopRow.Children.Add(Text("Limit reached", 11, theme.CriticalText, FontWeights.Bold));
                Grid.SetColumn(stopRow, 2);
                head.Children.Add(stopRow);
            }
            else if (p.FreshKind != "" && (p.FreshStale || p.FreshKind != "cached" || p.FreshReason != ""))
            {
                var why = p.FreshKind != "cached" ? p.FreshKind : p.FreshReason != "" ? p.FreshReason : "Cached";
                var stale = Text(why + " · " + Clock.Age(p.FreshAt ?? Clock.Now()), 10.5, theme.TextTertiary, tabular: true);
                Grid.SetColumn(stale, 2);
                head.Children.Add(stale);
            }
            outer.Children.Add(head);

            var wellList = new StackPanel();
            for (var gi = 0; gi < p.Groups.Count; gi++)
            {
                var group = p.Groups[gi];
                if (group.Rows.Count == 0) continue;
                if (wellList.Children.Count > 0)
                {
                    wellList.Children.Add(new Border
                    {
                        Height = 1, Margin = new Thickness(0, 4, 0, 4),
                        Background = Brush(theme.Divider), IsHitTestVisible = false,
                    });
                }

                var unused = group.Rows.All(r => (r.Pct ?? 0) <= 0.001 && r.State != "full");
                if (unused)
                {
                    var line = new Grid { MinHeight = 20 };
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var poolName = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    poolName.Children.Add(new Border
                    {
                        Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
                        Background = Brush(theme.Inlay(group.Title)), Margin = new Thickness(0, 0, 6, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    poolName.Children.Add(Text(group.Title, 11.5, theme.Text, FontWeights.Bold));
                    // The badges already read 100% (or 0%); "unused" goes in the tooltip so
                    // whole-pixel Tahoma never truncates it.
                    poolName.ToolTip = group.Title + " · unused";
                    line.Children.Add(poolName);

                    var badges = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    foreach (var r in group.Rows)
                    {
                        var pill = CalmBadge(WindowShortLabel(r) + " " + Figure(r));
                        pill.Margin = new Thickness(4, 0, 0, 0);
                        if (r.ResetAt != null)
                        {
                            pill.ToolTip = group.Title + " " + LowerFirst(WindowShortLabel(r)) + " · unused\n" + Clock.Full("Resets", r.ResetAt);
                            ToolTipService.SetInitialShowDelay(pill, 400);
                        }
                        badges.Children.Add(pill);
                    }
                    Grid.SetColumn(badges, 1);
                    line.Children.Add(badges);
                    wellList.Children.Add(line);
                    continue;
                }

                var poolHead = new StackPanel { Orientation = Orientation.Horizontal, Height = 17, Margin = new Thickness(0, 0, 0, 1) };
                poolHead.Children.Add(new Border
                {
                    Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
                    Background = Brush(theme.Inlay(group.Title)), Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                poolHead.Children.Add(Text(group.Title, 11.5, theme.Text, FontWeights.Bold));
                wellList.Children.Add(poolHead);

                foreach (var row in group.Rows)
                {
                    var wgrid = new Grid { Height = 22 };
                    wgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
                    wgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    wgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    wgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    wgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(102) });

                    var wlabel = Text(WindowShortLabel(row), 11, theme.TextSecondary);
                    wgrid.Children.Add(wlabel);

                    if (row.State == "full")
                    {
                        var fullText = Text("Limit reached", 11, theme.CriticalText, FontWeights.Bold);
                        Grid.SetColumn(fullText, 1);
                        Grid.SetColumnSpan(fullText, 3);
                        wgrid.Children.Add(fullText);
                    }
                    else
                    {
                        var meter = new Meter(theme, Shown(row.Pct ?? 0), theme.ForState(row.State), Units == "left" ? null : row.Elapsed)
                        {
                            Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
                        };
                        if (p.FreshStale) meter.Opacity = 0.55;
                        Grid.SetColumn(meter, 1);
                        wgrid.Children.Add(meter);

                        if (row.RunoutAt != null)
                        {
                            var chip = PaceChip(row.RunoutAt, "");
                            if (chip != null)
                            {
                                chip.Margin = new Thickness(0, 0, 5, 0);
                                Grid.SetColumn(chip, 2);
                                wgrid.Children.Add(chip);
                            }
                        }

                        var lcd = LcdBadge(Figure(row), row.State, minWidth: 38);
                        if (p.FreshStale) lcd.Opacity = 0.6;
                        Grid.SetColumn(lcd, 3);
                        wgrid.Children.Add(lcd);
                    }

                    var timing = new TextBlock
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    };
                    Typography.SetNumeralAlignment(timing, FontNumeralAlignment.Tabular);
                    var at = row.ResetAt;
                    if (at != null)
                    {
                        var whenRun = Run(Clock.When(at) + " ", 10.5, row.State == "full" ? theme.CriticalText : theme.TextSecondary);
                        var leftRun = Run("", 11, row.State == "full" ? theme.CriticalText : theme.Text, FontWeights.Bold);
                        timing.Inlines.Add(whenRun);
                        timing.Inlines.Add(leftRun);
                        tickers.Add(() => leftRun.Text = Clock.Left(at));
                        timing.ToolTip = Clock.Full(ResetVerb(row), at);
                        ToolTipService.SetInitialShowDelay(timing, 400);
                    }
                    else
                    {
                        timing.Inlines.Add(Run("unused", 10.5, theme.TextTertiary));
                    }
                    Grid.SetColumn(timing, 4);
                    wgrid.Children.Add(timing);
                    wellList.Children.Add(wgrid);
                }
            }

            var subWell = new Border
            {
                Child = wellList,
                Margin = new Thickness(0, 4, 0, 0),
                Padding = new Thickness(7, 4, 7, 5),
                CornerRadius = new CornerRadius(5.5),
                Background = theme.SubWellFill,
                BorderBrush = Brush(theme.Divider),
                BorderThickness = new Thickness(1),
            };
            outer.Children.Add(subWell);

            var summaryRow = p.Glance?.Row;
            AutomationName(outer, p.Name + (summaryRow != null ? ", " + summaryRow.Short + ", " + Figure(summaryRow) + " " + Units : ""));
            return outer;
        }

        /// <summary>
        /// Single-pool closed account: name + binding window + inline pace chip + exact
        /// reset time on line 1; recessed segmented meter + cyan LCD figure + live
        /// countdown on line 2; extra lines only for distinct non-duplicate alerts.
        /// </summary>
        private FrameworkElement AccountSummary(Provider p)
        {
            if (IsMultiPool(p))
            {
                return MultiPoolSummary(p);
            }

            var glance = p.Glance;
            var row = glance.Row;
            var blocked = glance.Blocked;
            var binding = row.Short ?? "";
            var bindingRunout = !blocked
                ? glance.Alerts.FirstOrDefault(a => a.Kind == "runout" && a.Label == binding)
                : null;

            var grid = new Grid { Background = Brushes.Transparent };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Indent) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TimeColumn) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });

            grid.Children.Add(InlayIcon(p.Icon, p.Mark, 15, p.Id));

            var topMid = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            if (bindingRunout != null)
            {
                var chip = PaceChip(bindingRunout.At, "out ");
                if (chip != null)
                {
                    DockPanel.SetDock(chip, Dock.Right);
                    topMid.Children.Add(chip);
                }
            }
            var name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            name.Inlines.Add(Run(p.Name, 13, theme.Text, FontWeights.Bold));
            name.Inlines.Add(Run("  " + row.Short, 11, theme.TextSecondary));
            topMid.Children.Add(name);
            Grid.SetColumn(topMid, 1);
            grid.Children.Add(topMid);

            var reset = ResetVerb(row);
            var when = Text(Clock.When(row.ResetAt), 11.5, blocked ? theme.CriticalText : theme.Text, blocked ? FontWeights.Bold : (FontWeight?)null, tabular: true);
            when.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(when, 2);
            grid.Children.Add(when);

            if (blocked)
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var stopIcon = Sprite("stop.png", 12);
                if (stopIcon != null) { stopIcon.Margin = new Thickness(0, 0, 4, 0); line.Children.Add(stopIcon); }
                else line.Children.Add(new TextBlock { Inlines = { Glyph("", theme.CriticalText) } });
                line.Children.Add(Text("Limit reached", 11.5, theme.CriticalText, FontWeights.Bold));
                Grid.SetRow(line, 1);
                Grid.SetColumn(line, 1);
                grid.Children.Add(line);
            }
            else
            {
                var bar = new Grid { VerticalAlignment = VerticalAlignment.Center };
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var meter = new Meter(theme, Shown(row.Pct ?? 0), theme.ForState(row.State), Units == "left" ? null : row.Elapsed)
                {
                    Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center,
                };
                bar.Children.Add(meter);

                var lcd = LcdBadge(Figure(row), row.State, minWidth: 44);
                Grid.SetColumn(lcd, 1);
                bar.Children.Add(lcd);

                Grid.SetRow(bar, 1);
                Grid.SetColumn(bar, 1);
                grid.Children.Add(bar);
                if (p.FreshStale)
                {
                    bar.Opacity = 0.55;
                }
            }

            var left = Text("", 11, blocked ? theme.CriticalText : theme.TextSecondary, FontWeights.Bold, tabular: true);
            left.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetRow(left, 1);
            Grid.SetColumn(left, 2);
            grid.Children.Add(left);
            var at = row.ResetAt;
            tickers.Add(() => left.Text = Clock.Left(at));
            if (at != null)
            {
                var tip = Clock.Full(reset, at) + (blocked ? ". Until then this account can't be used." : ".");
                when.ToolTip = tip;
                left.ToolTip = tip;
                ToolTipService.SetInitialShowDelay(when, 400);
                ToolTipService.SetInitialShowDelay(left, 400);
            }

            foreach (var alert in AlertLines(p, skipBindingRunout: bindingRunout != null))
            {
                var r = grid.RowDefinitions.Count;
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(18) });
                Grid.SetRow(alert, r);
                Grid.SetColumn(alert, 1);
                Grid.SetColumnSpan(alert, 2);
                grid.Children.Add(alert);
            }
            AutomationName(grid, p.Name + ", " + row.Short + ", " + (blocked ? "limit reached" : Figure(row) + " " + Units)
                + (at != null ? ", resets " + Clock.When(at) : ""));
            return grid;
        }

        /// <summary>Where to redeem, short enough to share a line.</summary>
        private static string RedeemShort(string account) =>
            account.StartsWith("Codex", StringComparison.Ordinal) ? "/usage in Codex" : "in Claude Code";

        private Run Glyph(string glyph, Color color) => new Run(glyph)
        {
            FontFamily = IconFont, FontSize = 11, Foreground = Brush(color), BaselineAlignment = BaselineAlignment.Center,
        };

        /// <summary>
        /// Secondary attention lines under an account: stale/borrowed cache, usable
        /// reset token, or a non-binding model limit near/at exhaustion.
        /// </summary>
        private IEnumerable<FrameworkElement> AlertLines(Provider p, bool skipBindingRunout = false)
        {
            var lines = new List<(string SpriteName, string FallbackGlyph, Color Tone, string Text, string Tip)>();
            if (p.FreshKind != "" && (p.FreshStale || p.FreshKind != "cached" || p.FreshReason != ""))
            {
                var why = p.FreshKind != "cached" ? "From " + p.FreshKind + " app" : p.FreshReason != "" ? p.FreshReason : "Cached";
                lines.Add(("clock.png", "", theme.TextSecondary, why + " · " + Clock.Age(p.FreshAt ?? Clock.Now()) + " old", p.Detail));
            }
            if (TokenUsable(p))
            {
                lines.Add(("sparkle.png", "", theme.Accent, "Reset token usable · " + RedeemShort(p.Name),
                    "The provider would accept one of your reset tokens now. Redeem it in " + RedeemIn(p.Name) + "; Fleet only reads them."));
            }
            var binding = p.Glance?.Row.Short ?? "";
            foreach (var alert in p.Glance?.Alerts ?? new List<GlanceAlert>())
            {
                if (skipBindingRunout && alert.Kind == "runout" && alert.Label == binding)
                {
                    continue;
                }
                switch (alert.Kind)
                {
                    case "full":
                        lines.Add(("stop.png", "", theme.CriticalText, alert.Label + " full · resets " + Clock.When(alert.At),
                            Clock.Full(alert.Label + " resets", alert.At)));
                        break;
                    case "high":
                        lines.Add(("warning.png", "", theme.CriticalText, alert.Label + " nearly full · resets " + Clock.When(alert.At),
                            Clock.Full(alert.Label + " resets", alert.At)));
                        break;
                    case "runout":
                        lines.Add(("warning.png", "", theme.CautionText,
                            (alert.Label == binding ? "Runs out " : alert.Label + " out ") + Clock.Day(alert.At),
                            "At this pace " + LowerFirst(alert.Label) + " is used up " + Clock.In(alert.At) + ", "
                            + Clock.Full("on", alert.At) + ", before it resets."));
                        break;
                }
            }
            foreach (var line in lines.Take(2))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var sprite = Sprite(line.SpriteName, 11);
                if (sprite != null)
                {
                    sprite.Margin = new Thickness(0, 0, 4, 0);
                    row.Children.Add(sprite);
                }
                var accent = line.Tone == theme.Accent;
                var text = Text(line.Text, 11, accent ? theme.Accent : line.Tone == theme.CriticalText ? theme.CriticalText : theme.TextSecondary,
                    accent ? FontWeights.Bold : (FontWeight?)null);
                if (sprite == null)
                {
                    text.Inlines.Clear();
                    text.Inlines.Add(Glyph(line.FallbackGlyph, line.Tone));
                    text.Inlines.Add(Run(" " + line.Text, 11, accent ? theme.Accent : theme.TextSecondary));
                }
                row.Children.Add(text);
                if (!string.IsNullOrEmpty(line.Tip))
                {
                    row.ToolTip = line.Tip;
                    ToolTipService.SetInitialShowDelay(row, 400);
                }
                yield return row;
            }
        }

        /// <summary>
        /// API-equivalent telemetry value and accounts measured in dollars (included
        /// API credits, prepaid balances, monthly spend).
        /// </summary>
        private FrameworkElement MoneyCard(List<Provider> others)
        {
            var list = new StackPanel();
            var value = ValueRow();
            if (value != null)
            {
                list.Children.Add(value);
            }
            foreach (var p in others)
            {
                if (list.Children.Count > 0) list.Children.Add(ListDivider());
                list.Children.Add(Section(p, MoneySummary(p)));
            }
            foreach (var item in data.Inactive.Where(item => item.Id == "venice"))
            {
                if (list.Children.Count > 0) list.Children.Add(ListDivider());
                var row = InactiveRow(item);
                row.Margin = new Thickness(RowPad, 2, RowPad, 2);
                list.Children.Add(row);
            }
            return list.Children.Count == 0 ? null : BayCard("API & credits", "Spend · balances", list, "Spend and balances", "openai");
        }

        /// <summary>"API value  [$337] today · 7d $3.9k · 30d $13.4k ›", opening Dashboard.</summary>
        private FrameworkElement ValueRow()
        {
            var summary = data.Summary;
            if (!data.Cost || summary == null || summary.State == "off")
            {
                return null;
            }
            var grid = new Grid { MinHeight = 24, Background = Brushes.Transparent };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Indent) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var plug = Sprite("plug.png", 14);
            if (plug != null)
            {
                plug.HorizontalAlignment = HorizontalAlignment.Left;
                plug.Margin = new Thickness(3, 0, 0, 0);
                grid.Children.Add(plug);
            }
            else
            {
                grid.Children.Add(new TextBlock
                {
                    Text = "", FontFamily = IconFont, FontSize = 14, Foreground = Brush(theme.Text),
                    VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
                });
            }

            var name = Text("API value", 12.5, theme.Text, FontWeights.Bold);
            Grid.SetColumn(name, 1);
            grid.Children.Add(name);

            var right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
            };
            if (summary.Today == null)
            {
                right.Children.Add(Text("Indexing logs…", 11, theme.TextSecondary));
            }
            else
            {
                right.Children.Add(LcdBadge(Format.Money(summary.Today.Value, compact: true), "calm", minWidth: 44));
                var spans = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
                Typography.SetNumeralAlignment(spans, FontNumeralAlignment.Tabular);
                spans.Inlines.Add(Run("today", 10.5, theme.TextSecondary));
                if (summary.Week != null)
                {
                    spans.Inlines.Add(Run(" · 7d ", 10.5, theme.TextTertiary));
                    spans.Inlines.Add(Run(Format.Money(summary.Week.Value, compact: true), 11, theme.TextSecondary, FontWeights.SemiBold));
                }
                if (summary.Month != null)
                {
                    spans.Inlines.Add(Run(" · 30d ", 10.5, theme.TextTertiary));
                    spans.Inlines.Add(Run(Format.Money(summary.Month.Value, compact: true), 11, theme.TextSecondary, FontWeights.SemiBold));
                }
                right.Children.Add(spans);
            }
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);

            var chevron = Text("›", 14, theme.TextTertiary, FontWeights.Bold);
            chevron.Margin = new Thickness(5, -1, 0, 0);
            Grid.SetColumn(chevron, 3);
            grid.Children.Add(chevron);

            var hit = new Border { Child = grid, Padding = new Thickness(RowPad, 5, RowPad, 5), CornerRadius = new CornerRadius(5), Background = Brushes.Transparent };
            hit.ToolTip = CostNote + "\nOpen the dashboard for spend by day, model and project.";
            ToolTipService.SetInitialShowDelay(hit, 400);
            Hoverable(hit, ShowDashboard);
            AutomationName(hit, "API value, open the dashboard");
            return hit;
        }

        private const string CreditsLabel = "API credits";

        /// <summary>An included API allowance (OpenAI API), if the account has one.</summary>
        private static Row CreditsRow(Provider p) =>
            p.AllGroups.Concat(p.Groups).SelectMany(g => g.Rows).FirstOrDefault(r => r.Label == CreditsLabel);

        /// <summary>
        /// Included API allowance: segmented meter + cyan LCD dollar readout + renewal
        /// time &amp; countdown when tracked, or grant + admin-key prompt when untracked.
        /// </summary>
        private FrameworkElement CreditsSummary(Provider p, Row row)
        {
            var grid = new Grid { Background = Brushes.Transparent };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Indent) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TimeColumn) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(21) });

            grid.Children.Add(InlayIcon(p.Icon, p.Mark, 15, p.Id));

            var topMid = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            var tracked = row.Pct != null && row.Amount != null && row.AmountTotal != null;
            if (tracked && row.RunoutAt != null && row.State != "full")
            {
                var chip = PaceChip(row.RunoutAt, "out ");
                if (chip != null)
                {
                    DockPanel.SetDock(chip, Dock.Right);
                    topMid.Children.Add(chip);
                }
            }
            var name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            name.Inlines.Add(Run(p.Name, 12.5, theme.Text, FontWeights.Bold));
            name.Inlines.Add(Run("  Credits", 11, theme.TextSecondary));
            topMid.Children.Add(name);
            Grid.SetColumn(topMid, 1);
            grid.Children.Add(topMid);

            var when = Text(Clock.When(row.ResetAt), 11.5, theme.Text, tabular: true);
            when.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(when, 2);
            grid.Children.Add(when);

            FrameworkElement line;
            if (tracked)
            {
                var bar = new Grid { VerticalAlignment = VerticalAlignment.Center };
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                bar.Children.Add(new Meter(theme, Shown(row.Pct.Value), theme.ForState(row.State), Units == "left" ? null : row.Elapsed)
                {
                    Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center,
                });
                var lcd = LcdBadge(Figure(row), row.State, minWidth: 48);
                Grid.SetColumn(lcd, 1);
                bar.Children.Add(lcd);
                if (p.FreshStale) bar.Opacity = 0.55;
                line = bar;
            }
            else
            {
                var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                text.Inlines.Add(Run(row.Value, 11, theme.TextSecondary));
                text.Inlines.Add(Run(" · ", 11, theme.TextTertiary));
                text.Inlines.Add(Run("add admin key", 11, theme.Accent, FontWeights.Bold));
                line = text;
            }
            Grid.SetRow(line, 1);
            Grid.SetColumn(line, 1);
            grid.Children.Add(line);

            var left = Text("", 11, theme.TextSecondary, FontWeights.Bold, tabular: true);
            left.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetRow(left, 1);
            Grid.SetColumn(left, 2);
            grid.Children.Add(left);
            var at = row.ResetAt;
            tickers.Add(() => left.Text = Clock.Left(at));

            var tip = new List<string>();
            if (tracked)
            {
                tip.Add(Format.Money(row.Amount.Value) + " of " + Format.Money(row.AmountTotal.Value) + " used"
                    + (row.Since != null ? " since " + Clock.Date(row.Since) : "")
                    + (row.Today != null ? ", " + Format.Money(row.Today.Value) + " of it today (UTC)" : "") + ".");
            }
            if (at != null) tip.Add(Clock.Full("Renews", at) + ". Unused credits don't roll over.");
            if (!tracked) tip.Add("OpenAI reports API spend only to an admin key. Click for details.");
            grid.ToolTip = string.Join("\n", tip);
            ToolTipService.SetInitialShowDelay(grid, 400);

            foreach (var alert in AlertLines(p, skipBindingRunout: true).Take(1))
            {
                var r = grid.RowDefinitions.Count;
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(18) });
                Grid.SetRow(alert, r);
                Grid.SetColumn(alert, 1);
                Grid.SetColumnSpan(alert, 2);
                grid.Children.Add(alert);
            }
            AutomationName(grid, p.Name + " credits, " + (tracked ? Figure(row) + " " + Units : row.Value)
                + (at != null ? ", renews " + Clock.When(at) : ""));
            return grid;
        }

        /// <summary>
        /// Monthly API spend laid out like the credits row: name and kind with the reset
        /// time on top, the figures and a live countdown below. Organization spend is
        /// reported per calendar month in UTC, so it resets on the 1st at 00:00 UTC.
        /// </summary>
        private FrameworkElement SpendSummary(Provider p)
        {
            var rows = p.AllGroups.Concat(p.Groups).SelectMany(g => g.Rows).ToList();
            var month = rows.FirstOrDefault(r => r.Label == "This month");
            var today = rows.FirstOrDefault(r => r.Label.StartsWith("Today"));
            var now = DateTime.UtcNow;
            var next = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1);
            double? resetAt = (next - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

            var grid = new Grid { Background = Brushes.Transparent };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Indent) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TimeColumn) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(21) });

            grid.Children.Add(InlayIcon(p.Icon, p.Mark, 15, p.Id));
            var name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            name.Inlines.Add(Run(p.Name, 12.5, theme.Text, FontWeights.Bold));
            name.Inlines.Add(Run("  Spend", 11, theme.TextSecondary));
            Grid.SetColumn(name, 1);
            grid.Children.Add(name);

            var when = Text(Clock.When(resetAt), 11.5, theme.Text, tabular: true);
            when.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(when, 2);
            grid.Children.Add(when);

            var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (month != null)
            {
                line.Children.Add(CalmBadge(month.Value, minWidth: 48));
                var detail = Text(" this month" + (today != null ? " · " + today.Value + " today (UTC)" : ""), 11, theme.TextSecondary);
                detail.Margin = new Thickness(6, 0, 0, 0);
                line.Children.Add(detail);
            }
            if (p.FreshStale) line.Opacity = 0.55;
            Grid.SetRow(line, 1);
            Grid.SetColumn(line, 1);
            grid.Children.Add(line);

            var left = Text("", 11, theme.TextSecondary, FontWeights.Bold, tabular: true);
            left.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetRow(left, 1);
            Grid.SetColumn(left, 2);
            grid.Children.Add(left);
            tickers.Add(() => left.Text = Clock.Left(resetAt));

            grid.ToolTip = "Organization spend for the calendar month in UTC. " + Clock.Full("Resets", resetAt)
                + ". Reports can lag by 5 minutes or more.";
            ToolTipService.SetInitialShowDelay(grid, 400);
            AutomationName(grid, p.Name + " spend, " + (month != null ? month.Value + " this month" : "no report yet")
                + ", resets " + Clock.When(resetAt));
            return grid;
        }

        /// <summary>A balance or spend account on one compact line with a recessed readout.</summary>
        private FrameworkElement MoneySummary(Provider p)
        {
            if (p.Gpu != null)
            {
                return GpuSummary(p, p.Gpu);
            }
            var credits = CreditsRow(p);
            if (credits != null)
            {
                return CreditsSummary(p, credits);
            }
            if (p.AccountMode == "spend")
            {
                return SpendSummary(p);
            }
            var grid = new Grid { MinHeight = 23, Background = Brushes.Transparent };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Indent) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            grid.Children.Add(InlayIcon(p.Icon, p.Mark, 15, p.Id));
            var name = Text(p.Name, 12.5, theme.Text, FontWeights.Bold);
            Grid.SetColumn(name, 1);
            grid.Children.Add(name);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            if (p.AccountMode == "connection")
            {
                right.Children.Add(Text("View balance ›", 11, theme.Accent, FontWeights.SemiBold));
            }
            else if (p.Balance != null)
            {
                var suffix = p.Balance.Label == "Credit balance" ? "credit" : p.Balance.Label.ToLowerInvariant();
                right.Children.Add(Text(suffix, 10.5, theme.TextSecondary));
                var badge = p.Balance.Low ? LcdBadge(p.Balance.Value, "high", minWidth: 46)
                    : CalmBadge(p.Balance.Value, minWidth: 46);
                badge.Margin = new Thickness(6, 0, 0, 0);
                right.Children.Add(badge);
            }
            else
            {
                var first = p.Groups.SelectMany(g => g.Rows).FirstOrDefault(r => r.Value != "");
                if (first != null) right.Children.Add(CalmBadge(first.Value, minWidth: 46));
            }
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
            if (p.Id == "vast")
            {
                var rows = p.AllGroups.SelectMany(group => group.Rows).ToList();
                var count = rows.FirstOrDefault(row => row.Label == "Running instances");
                if (count != null)
                {
                    var spend = rows.FirstOrDefault(row => row.Label == "Running spend");
                    var detail = count.Value + " running";
                    if (spend != null) detail += " · " + spend.Value;
                    var line = Text(detail, 11, theme.TextSecondary);
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 23 });
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    Grid.SetRow(line, 1);
                    Grid.SetColumn(line, 1);
                    Grid.SetColumnSpan(line, 2);
                    grid.Children.Add(line);
                }
            }
            if (p.Id == "venice" && p.Balance != null)
            {
                var rows = p.Groups.SelectMany(g => g.Rows).ToList();
                var today = rows.FirstOrDefault(r => r.Label == "Today");
                var month = rows.FirstOrDefault(r => r.Label == "This month");
                var creditsLeft = rows.Where(r => r.Label == "DIEM" || r.Label == "Bundled credits")
                    .Select(r => r.Value + (r.Label == "DIEM" ? " DIEM" : " bundled credits"));
                var lines = new StackPanel { Margin = new Thickness(0, 0, 0, 2) };
                if (today != null && month != null)
                    lines.Children.Add(Text("Spent " + today.Value + " today · " + month.Value + " this month", 11, theme.TextSecondary));
                var extras = string.Join(" · ", creditsLeft);
                if (extras != "")
                    lines.Children.Add(Text(extras, 11, theme.TextSecondary));
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 23 });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(lines, 1);
                Grid.SetColumn(lines, 1);
                Grid.SetColumnSpan(lines, 2);
                grid.Children.Add(lines);
                grid.ToolTip = "Estimated USD spend from balance changes since Fleet began tracking, grouped by UTC day and month.";
                AutomationName(grid, p.Name + ", " + p.Balance.Value + " credit left"
                    + (p.Balance.Low ? ", low balance" : "")
                    + (today != null && month != null ? ", spent " + today.Value + " today, " + month.Value + " this month" : "")
                    + (extras != "" ? ", " + extras : ""));
            }
            if (p.FreshStale)
            {
                right.Opacity = 0.55;
            }
            return grid;
        }

        private void Hoverable(Border hit, Action click)
        {
            hit.Cursor = System.Windows.Input.Cursors.Hand;
            hit.MouseEnter += (s, e) => hit.Background = Brush(theme.Hover);
            hit.MouseLeave += (s, e) => hit.Background = Brushes.Transparent;
            OnClick(hit, click);
        }
    }
}
