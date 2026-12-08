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
    // "Resets": waiting reset tokens + secondary/blocked resets that are not already
    // printed on the closed account cards above, with the soonest fleet-wide reset
    // ticking in the header and the full chronological schedule unfolding on click.
    internal sealed partial class PanelView
    {
        private const int ResetsClosedMax = 3;
        private const double CountdownColumn = 60;
        private bool resetsOpen;

        public void ShowResetsOpen()
        {
            resetsOpen = true;
            Rebuild();
        }

        private List<ResetLine> UpcomingResets()
        {
            var now = Clock.Now();
            return data.Resets.Where(r => r.At > now).ToList();
        }

        /// <summary>
        /// Collects (providerId + "|" + label) pairs whose exact reset time and live
        /// countdown are already visible on the closed Accounts or API &amp; credits bays.
        /// </summary>
        private HashSet<string> ClosedShownResets()
        {
            var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in data.Providers)
            {
                if (p.Glance != null)
                {
                    if (IsMultiPool(p))
                    {
                        foreach (var g in p.Groups)
                        {
                            var unused = g.Rows.All(r => (r.Pct ?? 0) <= 0.001 && r.State != "full");
                            if (unused) continue;
                            foreach (var r in g.Rows.Where(r => r.ResetAt != null))
                            {
                                var shortName = ShortLabel(r);
                                var combined = string.IsNullOrEmpty(g.Title) ? shortName : g.Title + " " + LowerFirst(shortName);
                                shown.Add(p.Id + "|" + combined);
                            }
                        }
                    }
                    else if (p.Glance.Row?.ResetAt != null && !string.IsNullOrEmpty(p.Glance.Row.Short))
                    {
                        shown.Add(p.Id + "|" + p.Glance.Row.Short);
                    }
                }
                else
                {
                    var credits = CreditsRow(p);
                    if (credits?.ResetAt != null)
                    {
                        shown.Add(p.Id + "|Credits renew");
                    }
                }
            }
            return shown;
        }

        private FrameworkElement ResetsCard()
        {
            var lines = UpcomingResets();
            var tokens = data.Tokens.Count > 0;
            if (lines.Count == 0 && !tokens)
            {
                return null;
            }

            var alreadyShown = ClosedShownResets();
            var keep = new HashSet<ResetLine>();
            var closedLabels = new Dictionary<ResetLine, string>();
            var candidates = tokens ? lines.Where(l => l.Kind != "expiry").ToList() : lines;

            foreach (var line in candidates)
            {
                var unshown = line.Labels.Where(lbl => !alreadyShown.Contains(line.Id + "|" + lbl)).ToList();
                if (line.State == "full" || unshown.Count > 0)
                {
                    if (keep.Count < ResetsClosedMax)
                    {
                        keep.Add(line);
                        if (unshown.Count > 0 && unshown.Count < line.Labels.Count)
                        {
                            closedLabels[line] = string.Join(", ", unshown);
                        }
                    }
                }
            }
            // If no reset tokens exist and every limit was already shown above, keep the
            // single soonest reset visible so the bay still anchors the timeline.
            if (!tokens && keep.Count == 0 && lines.Count > 0)
            {
                keep.Add(lines[0]);
            }

            var more = lines.Count - keep.Count;
            var soonest = lines.FirstOrDefault();

            var head = new Grid { MinHeight = 20, Margin = new Thickness(RowPad, 1, RowPad, 2) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leftHead = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            leftHead.Children.Add(new Border
            {
                Width = 8, Height = 3, CornerRadius = new CornerRadius(1.5),
                Background = Brush(theme.Inlay("lilac")),
                Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
            });
            var clockIcon = Sprite("clock.png", 12);
            if (clockIcon != null)
            {
                clockIcon.Margin = new Thickness(0, 0, 5, 0);
                leftHead.Children.Add(clockIcon);
            }
            leftHead.Children.Add(Text("Resets", 11, theme.TextSecondary, FontWeights.Bold));
            head.Children.Add(leftHead);

            var list = new StackPanel();
            if (tokens)
            {
                var tokRow = TokensRow();
                tokRow.Margin = new Thickness(RowPad, 2, RowPad, 2);
                list.Children.Add(tokRow);
            }

            var folded = new List<Reveal>();
            var dynamicLabelSetters = new List<Action<bool>>();
            foreach (var line in lines)
            {
                closedLabels.TryGetValue(line, out var trimmed);
                var row = ResetRow(line, trimmed, dynamicLabelSetters);
                row.Margin = new Thickness(RowPad, 2, RowPad, 2);
                if (keep.Contains(line))
                {
                    list.Children.Add(row);
                    continue;
                }
                var reveal = new Reveal { Progress = resetsOpen ? 1 : 0, Child = row };
                folded.Add(reveal);
                list.Children.Add(reveal);
            }
            foreach (var setter in dynamicLabelSetters) setter(resetsOpen);

            var stack = new StackPanel();
            stack.Children.Add(head);
            stack.Children.Add(list);

            var card = new Border
            {
                Child = stack,
                Padding = new Thickness(4, 4, 4, 5),
                Margin = new Thickness(0, 0, 0, 7),
                CornerRadius = new CornerRadius(7),
                Background = theme.BayFill,
                BorderBrush = theme.RecessRim,
                BorderThickness = new Thickness(1),
            };
            AutomationName(card, "Resets");
            if (more == 0)
            {
                return card;
            }

            var summaryText = Text("", 10.5, theme.TextTertiary, tabular: true);
            Grid.SetColumn(summaryText, 2);
            head.Children.Add(summaryText);

            var turn = new RotateTransform(resetsOpen ? 180 : 0);
            var chevron = new TextBlock
            {
                Text = "▾", FontFamily = UiFont, FontSize = 11, FontWeight = FontWeights.Bold,
                Foreground = Brush(theme.TextSecondary),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, -1, 0, 0),
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = turn,
            };
            Grid.SetColumn(chevron, 3);
            head.Children.Add(chevron);

            Action updateHeader = () =>
            {
                if (resetsOpen)
                {
                    summaryText.Text = "All shown";
                    AutomationName(card, "Resets, all shown");
                }
                else
                {
                    var nextPart = soonest != null ? "Next " + Clock.Left(soonest.At) + " · " : "";
                    summaryText.Text = nextPart + more + " more";
                    AutomationName(card, "Resets, show " + more + " more");
                }
            };
            updateHeader();
            if (soonest != null)
            {
                tickers.Add(() => { if (!resetsOpen) updateHeader(); });
            }

            card.Cursor = Cursors.Hand;
            card.MouseEnter += (s, e) => card.BorderBrush = Brush(theme.HoverBorder);
            card.MouseLeave += (s, e) => card.BorderBrush = theme.RecessRim;
            OnClick(card, () =>
            {
                resetsOpen = !resetsOpen;
                updateHeader();
                foreach (var setter in dynamicLabelSetters) setter(resetsOpen);
                var to = resetsOpen ? 1.0 : 0.0;
                if (!Motion)
                {
                    turn.BeginAnimation(RotateTransform.AngleProperty, null);
                    turn.Angle = resetsOpen ? 180 : 0;
                    foreach (var reveal in folded)
                    {
                        reveal.BeginAnimation(Reveal.ProgressProperty, null);
                        reveal.Progress = to;
                    }
                    return;
                }
                busyUntil = DateTime.UtcNow.AddMilliseconds(300);
                turn.BeginAnimation(RotateTransform.AngleProperty, Anim(turn.Angle, resetsOpen ? 180 : 0, 200, 0, Decelerate));
                foreach (var reveal in folded)
                {
                    reveal.BeginAnimation(Reveal.ProgressProperty,
                        Anim(reveal.Progress, to, resetsOpen ? 260 : 200, 0, resetsOpen ? Decelerate : Standard));
                    reveal.Child.BeginAnimation(UIElement.OpacityProperty, resetsOpen
                        ? Anim(0, 1, 160, 60, Decelerate) : Anim(reveal.Child.Opacity, 0, 100, 0, Standard));
                }
            });
            return card;
        }

        /// <summary>
        /// One reset line: provider mark + name, which limits reset, exact local time,
        /// and a live countdown column with guaranteed separation.
        /// </summary>
        private FrameworkElement ResetRow(ResetLine line, string closedLabelOverride = null, List<Action<bool>> openListeners = null)
        {
            var full = line.State == "full";
            var grid = new Grid { Height = 21, Background = Brushes.Transparent };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Indent) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CountdownColumn) });

            var icon = InlayIcon(line.Icon, line.Mark, 13, line.Id);
            grid.Children.Add(icon);

            var allLabels = string.Join(", ", line.Labels);
            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            text.Inlines.Add(Run(line.Name, 11.5, theme.Text, FontWeights.Bold));
            text.Inlines.Add(Run("  ", 11, theme.TextSecondary));
            if (full)
            {
                text.Inlines.Add(new Run(" ")
                {
                    FontFamily = IconFont, FontSize = 10, Foreground = Brush(theme.CriticalText),
                    BaselineAlignment = BaselineAlignment.Center,
                });
            }
            var labelRun = Run(closedLabelOverride ?? allLabels, 11, full ? theme.CriticalText : theme.TextSecondary);
            text.Inlines.Add(labelRun);
            if (closedLabelOverride != null && openListeners != null)
            {
                openListeners.Add(isOpen => labelRun.Text = isOpen ? allLabels : closedLabelOverride);
            }
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var when = Text(Clock.When(line.At), 11, full ? theme.CriticalText : theme.TextSecondary, tabular: true);
            when.HorizontalAlignment = HorizontalAlignment.Right;
            when.Margin = new Thickness(8, 0, 8, 0);
            Grid.SetColumn(when, 2);
            grid.Children.Add(when);

            var left = Text("", 11, full ? theme.CriticalText : theme.Text, FontWeights.Bold, tabular: true);
            left.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(left, 3);
            grid.Children.Add(left);
            var at = line.At;
            tickers.Add(() => left.Text = Clock.Left(at));

            string tip;
            switch (line.Kind)
            {
                case "expiry":
                    tip = line.Name + " · " + Clock.Full(allLabels.Length > 0 ? allLabels : "Reset tokens expire", at)
                        + ".\nRedeem it in " + RedeemIn(line.Name) + " before then.";
                    break;
                case "credits":
                    tip = line.Name + " credits: " + line.Value + "\n"
                        + Clock.Full("Renew", at) + ". Unused credits don't roll over.";
                    break;
                default:
                    tip = line.Name + " · " + allLabels + (full ? " · limit reached" : "") + "\n" + Clock.Full("Resets", at);
                    break;
            }
            grid.ToolTip = tip;
            ToolTipService.SetInitialShowDelay(grid, 400);
            AutomationName(grid, line.Name + ", " + allLabels + (full ? ", limit reached" : "") + ", " + Clock.When(at));
            return grid;
        }

        /// <summary>
        /// Pinned reset-tokens line: waiting counts per account, next expiry or usable-now
        /// state, and countdown.
        /// </summary>
        private FrameworkElement TokensRow()
        {
            var grid = new Grid { Height = 21, Background = Brushes.Transparent };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Indent) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CountdownColumn) });

            var sparkle = Sprite("sparkle.png", 13);
            if (sparkle != null)
            {
                sparkle.HorizontalAlignment = HorizontalAlignment.Left;
                sparkle.Margin = new Thickness(4, 0, 0, 0);
                grid.Children.Add(sparkle);
            }
            else
            {
                grid.Children.Add(new TextBlock
                {
                    Text = "", FontFamily = IconFont, FontSize = 12, Foreground = Brush(theme.Text),
                    VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
                });
            }

            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            text.Inlines.Add(Run("Reset tokens", 11.5, theme.Text, FontWeights.Bold));
            var first = true;
            foreach (var account in data.Tokens)
            {
                text.Inlines.Add(Run(first ? "  " : " · ", 11, theme.TextTertiary));
                text.Inlines.Add(Run(account.Name + " ", 11, theme.TextSecondary));
                text.Inlines.Add(Run(account.Count.ToString(CultureInfo.InvariantCulture), 11.5, theme.Text, FontWeights.Bold));
                first = false;
            }
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var usable = data.Tokens.Sum(t => t.Usable);
            var next = data.Tokens.Select(t => t.Next).Min();
            if (usable > 0)
            {
                var usableBadge = LcdBadge("usable", "calm", minWidth: 50);
                usableBadge.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(usableBadge, 2);
                Grid.SetColumnSpan(usableBadge, 2);
                grid.Children.Add(usableBadge);
            }
            else
            {
                var when = Text(Clock.When(next), 11, theme.TextSecondary, tabular: true);
                when.HorizontalAlignment = HorizontalAlignment.Right;
                when.Margin = new Thickness(8, 0, 8, 0);
                Grid.SetColumn(when, 2);
                grid.Children.Add(when);

                var left = Text("", 11, theme.Text, FontWeights.Bold, tabular: true);
                left.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(left, 3);
                grid.Children.Add(left);
                if (next != null)
                {
                    tickers.Add(() => left.Text = Clock.Left(next));
                }
            }

            var tip = new List<string>();
            foreach (var account in data.Tokens)
            {
                tip.Add(account.Name + ": " + account.Count + (account.Count == 1 ? " reset token" : " reset tokens")
                    + (account.Usable == 0 ? "" : account.Usable >= account.Count ? ", usable now" : ", " + account.Usable + " usable now"));
                foreach (var token in account.Tokens)
                {
                    tip.Add("    " + (token.Kind != "" ? token.Kind + ": " : "") + Clock.Full(token.Count == 1 ? "1 expires" : token.Count + " expire", token.Expires));
                }
                tip.Add("    Redeem in " + RedeemIn(account.Name) + ".");
            }
            grid.ToolTip = string.Join("\n", tip);
            ToolTipService.SetInitialShowDelay(grid, 400);
            AutomationName(grid, "Reset tokens, " + string.Join(", ", data.Tokens.Select(t => t.Name + " " + t.Count))
                + (usable > 0 ? ", usable now" : next != null ? ", next expires " + Clock.When(next) : ""));
            return grid;
        }

        /// <summary>Where an account's reset tokens are redeemed; Fleet only reads them.</summary>
        private static string RedeemIn(string account) =>
            account.StartsWith("Codex", StringComparison.Ordinal) ? "Codex with /usage" : "Claude Code";
    }
}
