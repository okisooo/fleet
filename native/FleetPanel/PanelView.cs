using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;

namespace FleetPanel
{
    /// <summary>
    /// The Fleet tray flyout, built in native WPF with Aetherware Studio's curved
    /// cool-metal faceplate, recessed bays, segmented LED meters and cyan
    /// LCD readouts (Air in light mode, Dusk in dark mode). Shared by the live parked
    /// window and the offscreen renderer (--render).
    /// </summary>
    /// <summary>An animatable number whose every tick is handed to a callback.</summary>
    internal sealed class PixelSlide : Animatable
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            "Value", typeof(double), typeof(PixelSlide),
            new PropertyMetadata(0.0, (d, e) => ((PixelSlide)d).Tick?.Invoke((double)e.NewValue)));

        public Action<double> Tick;

        protected override Freezable CreateInstanceCore() => new PixelSlide();
    }

    internal sealed partial class PanelView
    {
        public const double CardWidth = 380;
        // Room for the drop shadow inside the offscreen/live column.
        public const double Margin = 28;
        public const double Width = CardWidth + 2 * Margin;
        public const double Radius = 9;
        private const double Pad = 10;
        // Meters and secondary rows line up past the inlay + provider mark.
        private const double Indent = 27;
        private const double KeyColumn = 90;

        private static readonly FontFamily UiFont = new FontFamily("Tahoma, Segoe UI");
        private static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        private static readonly IEasingFunction Decelerate = Frozen(new Bezier(0.1, 0.9, 0.2, 1.0));
        private static readonly IEasingFunction Standard = Frozen(new Bezier(0.55, 0.0, 0.1, 1.0));

        private readonly Theme theme;
        private readonly Grid card = new Grid { Width = CardWidth, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
        private readonly Pinned pinned = new Pinned();
        private readonly TranslateTransform slabShift = new TranslateTransform();
        private readonly TranslateTransform counterLift = new TranslateTransform();
        private readonly PixelSlide slider = new PixelSlide();
        private readonly RectangleGeometry glassClip = new RectangleGeometry { RadiusX = Radius, RadiusY = Radius };
        private readonly Image backdrop = new Image { Stretch = Stretch.Fill };
        private readonly GlassEffect glass;
        private readonly StackPanel content = new StackPanel { Margin = new Thickness(Pad, 8, Pad, 9) };
        private readonly StackPanel navigation = new StackPanel();
        private readonly ScrollViewer scroller;
        private readonly TranslateTransform lift = new TranslateTransform();
        private readonly List<Action> tickers = new List<Action>();
        private readonly Dictionary<string, SectionParts> sections = new Dictionary<string, SectionParts>();
        private readonly Dictionary<string, ImageSource> masks = new Dictionary<string, ImageSource>();
        private static readonly Dictionary<string, BitmapSource> sprites = new Dictionary<string, BitmapSource>();
        private static readonly Dictionary<Color, SolidColorBrush> brushes = new Dictionary<Color, SolidColorBrush>();
        private string renderedKey;
        private readonly RotateTransform spin = new RotateTransform();
        private PanelData data = new PanelData();
        private string page = "usage";
        private string selected = "";
        private string units;
        private string apiEditing = "", apiFeedback = "", apiFeedbackId = "";
        private PasswordBox apiInput;
        private double updated;
        private DateTime busyUntil = DateTime.MinValue;
        private EventHandler counting;

        public event Action RefreshClicked;
        public event Action<string> IntroMeasured;
        public event Action<string> ActionClicked;
        public event Action<string, object> SettingChanged;
        public event Func<string, string, string> CredentialChanged;
        public event Action<Rect> CardMoved;

        public Grid Root { get; } = new Grid { Width = Width };

        public bool Animating => DateTime.UtcNow < busyUntil;

        public Rect Card => new Rect(Margin, Math.Max(0, Root.ActualHeight - Margin - card.ActualHeight), card.ActualWidth, card.ActualHeight);

        public PanelView(Theme theme)
        {
            this.theme = theme;
            glass = new GlassEffect(theme);
            TextOptions.SetTextFormattingMode(Root, TextFormattingMode.Display);
            // One-bit, grid-fitted text like XP-era widgets: Tahoma's hinting at whole-pixel
            // sizes gives hard, even strokes instead of a grey fringe on the transparent window.
            TextOptions.SetTextRenderingMode(Root, TextRenderingMode.Aliased);
            Root.SnapsToDevicePixels = true;
            Root.UseLayoutRounding = true;
            card.Margin = new Thickness(Margin);
            card.RenderTransform = lift;
            Root.Children.Add(card);

            var shadow = new Border
            {
                CornerRadius = new CornerRadius(Radius),
                Background = new SolidColorBrush(theme.Fallback),
                Effect = new DropShadowEffect
                {
                    BlurRadius = 22, ShadowDepth = 4, Direction = 270, Opacity = theme.ShadowOpacity, Color = theme.Shadow,
                    RenderingBias = RenderingBias.Quality,
                },
                IsHitTestVisible = false,
            };
            card.Children.Add(Cached(shadow));

            backdrop.Effect = new BlurEffect { Radius = 30, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality };
            var frosted = new Grid { ClipToBounds = true };
            frosted.Children.Add(new Border { Background = new SolidColorBrush(theme.Fallback) });
            frosted.Children.Add(backdrop);
            var slab = new Grid { Effect = glass, CacheMode = new BitmapCache { SnapsToDevicePixels = true } };
            slab.Children.Add(frosted);
            pinned.Child = slab;
            pinned.RenderTransform = new TransformGroup { Children = { slabShift, counterLift } };
            var glassHost = new Grid { Clip = glassClip, IsHitTestVisible = false };
            glassHost.Children.Add(pinned);
            card.Children.Add(glassHost);

            // Continuous Aetherware brushed-metal faceplate + inner top-lit bevel rim.
            var faceplate = new Border
            {
                CornerRadius = new CornerRadius(Radius),
                Background = theme.Faceplate,
                BorderThickness = new Thickness(1),
                BorderBrush = Brush(theme.Edge),
                IsHitTestVisible = false,
            };
            card.Children.Add(faceplate);

            scroller = new ScrollViewer
            {
                Content = content,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                PanningMode = PanningMode.VerticalOnly,
                Focusable = false,
            };
            var pages = new DockPanel { Margin = new Thickness(1) };
            DockPanel.SetDock(navigation, Dock.Top);
            pages.Children.Add(navigation);
            pages.Children.Add(scroller);
            card.Children.Add(pages);

            // Top-most hit-transparent inner raised bevel so the title bar and corners
            // carry a continuous hardware highlight.
            var bevel = new Border
            {
                Margin = new Thickness(1),
                CornerRadius = new CornerRadius(Radius - 1),
                BorderThickness = new Thickness(1),
                BorderBrush = theme.RaisedRim,
                IsHitTestVisible = false,
            };
            card.Children.Add(bevel);

            card.SizeChanged += (s, e) => Reframe();
            Root.SizeChanged += (s, e) => Reframe();
        }

        public void SetFrame(double height, double clipBottom)
        {
            Root.Height = height;
            card.MaxHeight = Math.Max(120, height - 2 * Margin);
            Root.Clip = new RectangleGeometry(new Rect(0, 0, Width, clipBottom));
        }

        private void Reframe()
        {
            var w = card.ActualWidth;
            var h = card.ActualHeight;
            glassClip.Rect = new Rect(0, 0, w, h);
            var extent = new Size(Root.ActualWidth, Root.ActualHeight);
            if (pinned.Extent != extent)
            {
                pinned.Extent = extent;
                pinned.InvalidateMeasure();
                var dpi = VisualTreeHelper.GetDpi(Root);
                glass.Size = new Point4D(extent.Width * dpi.DpiScaleX, extent.Height * dpi.DpiScaleY, 0, 0);
            }
            slabShift.X = -Margin;
            slabShift.Y = -(Root.ActualHeight - Margin - h);
            CardMoved?.Invoke(Card);
        }

        private static Grid Cached(UIElement child)
        {
            var host = new Grid { CacheMode = new BitmapCache { SnapsToDevicePixels = true }, IsHitTestVisible = false };
            host.Children.Add(child);
            return host;
        }

        private static IEasingFunction Frozen(EasingFunctionBase ease)
        {
            ease.Freeze();
            return ease;
        }

        public void SetBackdrop(ImageSource source) => backdrop.Source = source;

        public void Tick()
        {
            foreach (var tick in tickers)
            {
                tick();
            }
        }

        // ---------- data ----------

        private string Units => units ?? data.Units;

        public void Show(PanelData next, bool animate = false)
        {
            data = next ?? new PanelData();
            updated = data.Ts;
            spin.BeginAnimation(RotateTransform.AngleProperty, null);
            spin.Angle = 0;
            if (selected != "" && data.Providers.All(p => p.Id != selected))
            {
                selected = "";
            }
            if (page == "settings" && apiEditing != "") return;
            var feedbackChanged = apiFeedback == "Key saved. Checking connection…";
            if (feedbackChanged) apiFeedback = "";
            if (!feedbackChanged && data.ContentKey != null && renderedKey == data.ContentKey)
            {
                Tick();
                return;
            }
            Rebuild(keepScroll: true);
        }

        public void ShowSettings()
        {
            page = "settings";
            Rebuild();
        }

        public void ShowDashboard()
        {
            ClearApiEditor();
            page = "dashboard";
            selected = "";
            Rebuild();
        }

        public void ShowUsage()
        {
            ClearApiEditor();
            if (page != "usage" || selected != "")
            {
                page = "usage";
                selected = "";
                Rebuild();
            }
            else scroller.ScrollToTop();
        }

        public void ClearApiEditor()
        {
            apiInput?.Clear();
            apiInput = null;
            apiEditing = apiFeedback = apiFeedbackId = "";
        }

        public void Select(string id)
        {
            selected = id ?? "";
            Rebuild();
        }

        private void Rebuild(bool keepScroll = false)
        {
            renderedKey = data.ContentKey;
            var offset = keepScroll ? scroller.VerticalOffset : 0;
            apiInput?.Clear();
            apiInput = null;
            content.Children.Clear();
            navigation.Children.Clear();
            tickers.Clear();
            sections.Clear();
            scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;

            if (page == "dashboard")
            {
                navigation.Children.Add(Header("Dashboard", back: true));
                content.Children.Add(DashboardPage());
                Tick();
                scroller.UpdateLayout();
                scroller.ScrollToVerticalOffset(offset);
                return;
            }
            if (page == "settings")
            {
                navigation.Children.Add(Header("Settings", back: true));
                content.Children.Add(SettingsPage());
                Tick();
                scroller.UpdateLayout();
                scroller.ScrollToVerticalOffset(offset);
                return;
            }

            navigation.Children.Add(Header("Fleet", back: false));
            var accounts = AccountsCard(data.Providers.Where(p => p.Glance != null).ToList());
            if (accounts != null)
            {
                content.Children.Add(accounts);
            }
            var resets = ResetsCard();
            if (resets != null)
            {
                content.Children.Add(resets);
            }
            var money = MoneyCard(data.Providers.Where(p => p.Glance == null).ToList());
            if (money != null)
            {
                content.Children.Add(money);
            }
            if (data.Providers.Count == 0 && data.Inactive.Count == 0)
            {
                var empty = Text("No usage to show yet", 11.5, theme.TextSecondary);
                empty.Margin = new Thickness(0, 14, 0, 14);
                empty.HorizontalAlignment = HorizontalAlignment.Center;
                content.Children.Add(BayCard(null, null, empty, "Empty state"));
            }
            content.Children.Add(Footer());
            Tick();
            scroller.ScrollToVerticalOffset(offset);
        }

        // ---------- motion ----------

        private static bool Motion => SystemParameters.ClientAreaAnimation;


        public void PrepareIntro()
        {
            slideRun++;
            slider.BeginAnimation(PixelSlide.ValueProperty, null);
            if (gate != null) { CompositionTarget.Rendering -= gate; gate = null; }
            card.BeginAnimation(UIElement.OpacityProperty, null);
            card.Opacity = 1;
            SetLift(Motion ? Hidden : 0);
        }

        public void PlayIntro(Action shown = null)
        {
            if (!Motion)
            {
                slideRun++;
                slider.BeginAnimation(PixelSlide.ValueProperty, null);
                SetLift(0);
                card.Opacity = 1;
                card.CacheMode = null;
                IntroMeasured?.Invoke("frames=0 motion=off");
                shown?.Invoke();
                return;
            }
            busyUntil = DateTime.UtcNow.AddMilliseconds(220);
            card.CacheMode = null;
            card.Opacity = 1;
            StartWhenSmooth(() =>
            {
                busyUntil = DateTime.UtcNow.AddMilliseconds(220);
                Slide(lift.Y, 0, 200, SlideOut, shown);
            });
            var started = DateTime.UtcNow;
            var frames = new List<TimeSpan>();
            if (counting != null)
            {
                CompositionTarget.Rendering -= counting;
            }
            counting = (s, e) =>
            {
                var at = ((RenderingEventArgs)e).RenderingTime;
                if (frames.Count == 0 || frames[frames.Count - 1] != at)
                {
                    frames.Add(at);
                }
                if ((DateTime.UtcNow - started).TotalMilliseconds > 360)
                {
                    CompositionTarget.Rendering -= counting;
                    counting = null;
                    IntroMeasured?.Invoke(Pacing(frames));
                }
            };
            CompositionTarget.Rendering += counting;
        }

        private static string Pacing(List<TimeSpan> frames)
        {
            if (frames.Count < 3)
            {
                return "frames=" + frames.Count;
            }
            var gaps = new List<double>();
            for (var i = 1; i < frames.Count; i++)
            {
                gaps.Add((frames[i] - frames[i - 1]).TotalMilliseconds);
            }
            gaps.Sort();
            var span = (frames[frames.Count - 1] - frames[0]).TotalSeconds;
            return string.Format(CultureInfo.InvariantCulture,
                "frames={0} fps={1:F0} median_ms={2:F2} p95_ms={3:F2} max_ms={4:F1}",
                frames.Count, (frames.Count - 1) / Math.Max(0.001, span), gaps[gaps.Count / 2],
                gaps[(int)(gaps.Count * 0.95)], gaps[gaps.Count - 1]);
        }

        public void Rest()
        {
            card.CacheMode = null;
            spin.BeginAnimation(RotateTransform.AngleProperty, null);
            spin.Angle = 0;
            if (counting != null)
            {
                CompositionTarget.Rendering -= counting;
                counting = null;
            }
        }

        public void PlayOutro(Action finished)
        {
            busyUntil = DateTime.UtcNow.AddMilliseconds(140);
            card.CacheMode = null;
            if (gate != null) { CompositionTarget.Rendering -= gate; gate = null; }
            Slide(lift.Y, Hidden, 140, SlideIn, finished);
        }

        private static readonly IEasingFunction SlideOut = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });
        private static readonly IEasingFunction SlideIn = Frozen(new CubicEase { EasingMode = EasingMode.EaseIn });

        /// <summary>How far below the taskbar edge the card starts: all of it, like an XP
        /// tray popup rising out of the taskbar.</summary>
        private double Hidden => Math.Max(card.ActualHeight, 120) + 8;

        /// <summary>Whole device pixels only, so the aliased text is never resampled; the
        /// glass moves the other way so it stays fixed to the desktop behind it.</summary>
        private void SetLift(double y)
        {
            var scale = VisualTreeHelper.GetDpi(Root).DpiScaleY;
            lift.Y = Math.Round(y * scale) / scale;
            counterLift.Y = -lift.Y;
        }

        /// <summary>
        /// Slide the card by its full height. The animation ticks at the display's
        /// refresh rate and every tick lands on a whole pixel, so the motion is smooth
        /// (dozens of distinct positions) and the text stays as crisp as at rest.
        /// </summary>
        private EventHandler gate;

        /// <summary>
        /// Coming back from its parking spot, the window's first frames can stall for
        /// a tenth of a second or more while Windows and WPF set up its surface on the
        /// monitor. A slide started then loses most of its motion to the stall and the
        /// card jumps into place. So the card waits, hidden, until two frames in a row
        /// arrive on time (or 300 ms pass), and only then slides.
        /// </summary>
        private void StartWhenSmooth(Action start)
        {
            if (gate != null) CompositionTarget.Rendering -= gate;
            var opened = DateTime.UtcNow;
            var last = TimeSpan.Zero;
            var onTime = 0;
            gate = (s, e) =>
            {
                var at = ((RenderingEventArgs)e).RenderingTime;
                if (at == last) return;
                if (last != TimeSpan.Zero) onTime = (at - last).TotalMilliseconds < 25 ? onTime + 1 : 0;
                last = at;
                if (onTime < 2 && (DateTime.UtcNow - opened).TotalMilliseconds < 300) return;
                CompositionTarget.Rendering -= gate;
                gate = null;
                start();
            };
            CompositionTarget.Rendering += gate;
        }

        /// <summary>The most one drawn frame may advance a slide. After the app has
        /// sat idle, Windows pages parts of it out and the first frames can stall for a
        /// tenth of a second; a time-based slide then jumped halfway. Capping each
        /// frame's step makes a stall pause the motion instead of skipping it.</summary>
        private const double MaxStepMs = 12;
        private int slideRun;

        private void Slide(double from, double to, double ms, IEasingFunction ease, Action done)
        {
            var run = ++slideRun;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double last = 0, elapsed = 0;
            var finished = false;
            slider.Tick = _ =>
            {
                if (finished || run != slideRun) return;
                var now = clock.Elapsed.TotalMilliseconds;
                elapsed += Math.Min(now - last, MaxStepMs);
                last = now;
                var t = Math.Min(1, elapsed / ms);
                SetLift(from + (to - from) * ease.Ease(t));
                if (t < 1) return;
                finished = true;
                Root.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (run != slideRun) return;
                    slider.BeginAnimation(PixelSlide.ValueProperty, null);
                    SetLift(to);
                    done?.Invoke();
                }), System.Windows.Threading.DispatcherPriority.Send);
            };
            SetLift(from);
            // The animation only paces the ticks at the display's refresh rate; the
            // position comes from the capped clock above.
            var pump = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(10)) { RepeatBehavior = RepeatBehavior.Forever };
            slider.BeginAnimation(PixelSlide.ValueProperty, pump);
        }

        public void Spin()
        {
            var turn = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(800)) { RepeatBehavior = RepeatBehavior.Forever };
            spin.BeginAnimation(RotateTransform.AngleProperty, turn);
        }

        private static DoubleAnimation Anim(double from, double to, double ms, double delay, IEasingFunction ease) =>
            new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
            {
                BeginTime = TimeSpan.FromMilliseconds(delay),
                EasingFunction = ease,
                FillBehavior = FillBehavior.HoldEnd,
            };

        // ---------- title bar & footer ----------

        private UIElement Header(string title, bool back)
        {
            var stack = new StackPanel();
            var grid = new Grid { Height = 36, Margin = new Thickness(Pad, 0, Pad, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (back)
            {
                var backBtn = BackButton("Back to usage", ShowUsage);
                backBtn.Margin = new Thickness(0, 0, 7, 0);
                left.Children.Add(backBtn);
            }
            else
            {
                var led = new Border
                {
                    Width = 4, Height = 15, CornerRadius = new CornerRadius(2),
                    Background = Brush(theme.Cyan),
                    Margin = new Thickness(1, 0, 7, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                left.Children.Add(led);
            }
            left.Children.Add(Text(title, 13.5, theme.Text, FontWeights.Bold));
            grid.Children.Add(left);

            if (!back || page == "dashboard")
            {
                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                if (!back)
                {
                    var dashboard = Button("Dashboard", "View more usage in this popup", ShowDashboard, compact: true);
                    dashboard.Margin = new Thickness(0, 0, 5, 0);
                    actions.Children.Add(dashboard);
                }
                var refresh = SpriteButton("refresh.png", "", "Refresh usage now", () => { Spin(); RefreshClicked?.Invoke(); }, spin);
                actions.Children.Add(refresh);
                if (!back)
                {
                    var settingsBtn = SpriteButton("gear.png", "", "Settings", ShowSettings);
                    settingsBtn.Margin = new Thickness(5, 0, 0, 0);
                    actions.Children.Add(settingsBtn);
                }
                else
                {
                    var settingsBtn = SpriteButton("gear.png", "", "Settings", ShowSettings);
                    settingsBtn.Margin = new Thickness(5, 0, 0, 0);
                    actions.Children.Add(settingsBtn);
                }
                Grid.SetColumn(actions, 1);
                grid.Children.Add(actions);
            }

            var bar = new Border
            {
                Background = theme.TitleBar,
                BorderBrush = Brush(theme.TitleSeam),
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(Radius - 1, Radius - 1, 0, 0),
                Child = grid,
            };
            stack.Children.Add(bar);
            stack.Children.Add(new Border
            {
                Height = 1,
                Background = Brush(theme.TitleHighlight),
                IsHitTestVisible = false,
            });
            return stack;
        }

        private const string CostNote =
            "What the tokens in your local Claude Code and Codex logs would cost at each model's public API price. "
            + "Subscriptions don't charge per token: this is the value your plans returned.";

        private Border Divider() => new Border
        {
            Height = 1, Margin = new Thickness(0, 3, 0, 3), Background = Brush(theme.Divider), IsHitTestVisible = false,
        };

        private UIElement Footer()
        {
            var grid = new Grid { Margin = new Thickness(2, 2, 2, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var when = Text("", 10.5, theme.TextTertiary, tabular: true);
            tickers.Add(() => when.Text = "Updated " + Clock.Ago(updated));
            grid.Children.Add(when);
            if (data.Cost && data.Summary?.Today != null)
            {
                var basis = Text(data.Summary.Estimated ? "Est. API list prices" : "API list prices", 10.5, theme.TextTertiary);
                basis.ToolTip = CostNote;
                Grid.SetColumn(basis, 1);
                grid.Children.Add(basis);
            }
            return grid;
        }

        // ---------- provider sections ----------

        private sealed class SectionParts
        {
            public Reveal Reveal;
            public Provider Provider;
        }

        private bool Expandable(Provider p) =>
            p.Gpu != null || p.AccountMode != "" || CreditsRow(p) != null || p.Groups.Any(g => g.Rows.Count > 0) && p.Kind != "balance";

        private FrameworkElement Section(Provider p, FrameworkElement summary)
        {
            var open = selected == p.Id;
            var parts = new SectionParts { Provider = p };
            sections[p.Id] = parts;
            var hit = new Border
            {
                Child = summary,
                Padding = new Thickness(RowPad, 5, RowPad, 5),
                CornerRadius = new CornerRadius(5.5),
                Background = Brushes.Transparent,
            };
            if (Expandable(p))
            {
                AutomationName(hit, p.Name + (open ? ", details shown" : ", show details"));
                Hoverable(hit, () => Toggle(p.Id));
            }
            var stack = new StackPanel();
            stack.Children.Add(hit);
            parts.Reveal = new Reveal { Progress = open ? 1 : 0 };
            if (open)
            {
                parts.Reveal.Child = Expanded(p);
            }
            stack.Children.Add(parts.Reveal);
            return stack;
        }

        private double Shown(double pct) => Units == "left" ? 100 - pct : pct;

        private string Figure(Row row)
        {
            if (row.Amount != null && row.AmountTotal != null)
            {
                var amount = Units == "left" ? Math.Max(0, row.AmountTotal.Value - row.Amount.Value) : row.Amount.Value;
                return Format.Money(amount, compact: true);
            }
            return Math.Round(Shown(row.Pct ?? 0)).ToString(CultureInfo.InvariantCulture) + "%";
        }

        private const string TokenLabel = "Reset tokens";

        private static string ResetVerb(Row row) =>
            row.Label == TokenLabel ? "Next one expires" : row.Label == "API credits" ? "Renews" : "Resets";

        private static string TokenExpiries(Row row) => string.Join("\n",
            row.Tokens.Select(t => (t.Kind != "" ? t.Kind + ": " : "") + Clock.Full(t.Count == 1 ? "1 expires" : t.Count + " expire", t.Expires)));

        private static string ShortLabel(Row row)
        {
            if (row.Short != "") return row.Short;
            var text = row.Label.EndsWith(" limit") ? row.Label.Substring(0, row.Label.Length - " limit".Length) : row.Label;
            return text.EndsWith(" weekly") ? text.Substring(0, text.Length - " weekly".Length) + " wk" : text;
        }

        private static bool TokenUsable(Provider p) =>
            p.AllGroups.Concat(p.Groups).SelectMany(g => g.Rows).Any(r => r.Label == TokenLabel && r.Usable > 0);

        // ---------- an open section ----------

        private void Toggle(string id)
        {
            var closing = selected != "" && sections.TryGetValue(selected, out var old) ? old : null;
            selected = selected == id ? "" : id;
            if (closing != null)
            {
                Collapse(closing);
            }
            if (selected != "" && sections.TryGetValue(selected, out var next))
            {
                Expand(next);
            }
        }

        private void Expand(SectionParts parts)
        {
            var body = Expanded(parts.Provider);
            parts.Reveal.Child = body;
            if (!Motion)
            {
                parts.Reveal.Progress = 1;
                return;
            }
            busyUntil = DateTime.UtcNow.AddMilliseconds(300);
            body.Opacity = 0;
            body.BeginAnimation(UIElement.OpacityProperty, Anim(0, 1, 170, 70, Decelerate));
            parts.Reveal.BeginAnimation(Reveal.ProgressProperty, Anim(parts.Reveal.Progress, 1, 260, 0, Decelerate));
        }

        private void Collapse(SectionParts parts)
        {
            if (!Motion || parts.Reveal.Child == null)
            {
                parts.Reveal.BeginAnimation(Reveal.ProgressProperty, null);
                parts.Reveal.Progress = 0;
                parts.Reveal.Child = null;
                return;
            }
            busyUntil = DateTime.UtcNow.AddMilliseconds(260);
            var body = parts.Reveal.Child;
            body.BeginAnimation(UIElement.OpacityProperty, Anim(body.Opacity, 0, 110, 0, Standard));
            var shrink = Anim(parts.Reveal.Progress, 0, 210, 0, Standard);
            shrink.Completed += (s, e) =>
            {
                if (selected != parts.Provider.Id && parts.Reveal.Child == body)
                {
                    parts.Reveal.Child = null;
                }
            };
            parts.Reveal.BeginAnimation(Reveal.ProgressProperty, shrink);
        }

        private FrameworkElement Expanded(Provider p)
        {
            if (p.Gpu != null)
            {
                return GpuExpanded(p, p.Gpu);
            }
            var inner = new StackPanel { Background = Brushes.Transparent };
            if (p.AccountMode != "")
            {
                if (p.AccountMode == "spend")
                {
                    var billing = new Grid();
                    billing.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(KeyColumn) });
                    billing.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    foreach (var row in p.Groups.SelectMany(g => g.Rows)) Pair(billing, row.Label, Value(row.Value));
                    inner.Children.Add(billing);
                }
                var note = Text(p.AccountMode == "spend"
                    ? "Calendar-month spend in UTC. Reports can lag by 5 minutes or more and exclude Priority Tier."
                    : "Key connected. Add an admin key in Settings to read organization spending.", 11, theme.TextSecondary);
                note.TextWrapping = TextWrapping.Wrap;
                note.TextTrimming = TextTrimming.None;
                note.Margin = new Thickness(0, 4, 0, 5);
                inner.Children.Add(note);
                var creditNote = Text("Included Max and Team credits renew on your billing date. View their balance and expiry under Promotional credits in Console.", 11, theme.TextSecondary);
                creditNote.TextWrapping = TextWrapping.Wrap;
                creditNote.TextTrimming = TextTrimming.None;
                creditNote.Margin = new Thickness(0, 0, 0, 7);
                inner.Children.Add(creditNote);
                inner.Children.Add(Button("Open billing", "View prepaid credits in Claude Console", () => ActionClicked?.Invoke("anthropic-billing")));
                return WrapExpanded(inner);
            }
            var limitCount = p.Groups.SelectMany(g => g.Rows)
                .Count(r => r.Label != CreditsLabel && !(r.Label == TokenLabel && r.Count > 0));
            // Pools the closed card leaves out (Antigravity's Claude & GPT) are listed here.
            var hidden = p.AllGroups.Count > p.Groups.Count;
            var limits = hidden ? Limits(p, showGroups: true)
                : (IsMultiPool(p) || limitCount <= 1) && p.Glance != null ? null : Limits(p);
            if (limits != null)
            {
                inner.Children.Add(limits);
            }
            var tokens = p.AllGroups.Concat(p.Groups).SelectMany(g => g.Rows).FirstOrDefault(r => r.Label == TokenLabel && r.Count > 0);
            if (tokens != null)
            {
                inner.Children.Add(Tokens(p, tokens));
            }
            var credits = p.AllGroups.Concat(p.Groups).SelectMany(g => g.Rows).FirstOrDefault(r => r.Label == "API credits");
            if (credits != null || p.Note != "")
            {
                inner.Children.Add(Credits(p, credits));
            }
            var spend = data.Cost ? p.Spend : null;
            var charted = spend != null && spend.Hourly.Count > 1 && spend.Hourly.Any(v => v > 0);
            if (charted)
            {
                var top = new Grid { Margin = new Thickness(0, inner.Children.Count > 0 ? 10 : 2, 0, 4) };
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                top.Children.Add(Text("Last 24 hours at API prices", 11, theme.TextSecondary, FontWeights.SemiBold));
                var peak = Text("peak " + Format.Money(spend.Hourly.Max()) + "/h", 10.5, theme.TextTertiary, tabular: true);
                Grid.SetColumn(peak, 1);
                top.Children.Add(peak);
                inner.Children.Add(top);
                inner.Children.Add(new Border
                {
                    Child = new Activity(theme, spend.Hourly) { Height = 38 },
                    Padding = new Thickness(5, 4, 5, 2),
                    CornerRadius = new CornerRadius(4.5),
                    Background = theme.BayFill,
                    BorderBrush = theme.RecessRim,
                    BorderThickness = new Thickness(1),
                });
                var axis = new Grid { Margin = new Thickness(1, 2, 1, 6) };
                axis.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                axis.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                axis.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var start = Text("24 h ago", 10, theme.TextTertiary);
                var middle = Text("12 h", 10, theme.TextTertiary);
                middle.HorizontalAlignment = HorizontalAlignment.Center;
                var end = Text("now", 10, theme.TextTertiary);
                end.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(middle, 1);
                Grid.SetColumn(end, 2);
                axis.Children.Add(start);
                axis.Children.Add(middle);
                axis.Children.Add(end);
                inner.Children.Add(axis);
            }

            var sheet = new Grid { Margin = new Thickness(0, inner.Children.Count > 0 && !charted ? 8 : 0, 0, 0) };
            sheet.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(KeyColumn) });
            sheet.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (p.Plan != "")
            {
                Pair(sheet, "Plan", Value(p.Plan));
            }
            if (IsMultiPool(p))
            {
                foreach (var g in p.Groups)
                {
                    foreach (var r in g.Rows.Where(x => x.Rate != null && x.Rate >= 0.5))
                    {
                        Pair(sheet, g.Title + " " + LowerFirst(ShortLabel(r)),
                            Value(Math.Round(r.Rate.Value).ToString(CultureInfo.InvariantCulture) + "% / h lately"));
                    }
                }
            }
            else if (limitCount == 1 && p.Glance?.Row?.Rate != null && p.Glance.Row.Rate >= 0.5)
            {
                Pair(sheet, "Recent pace",
                    Value(Math.Round(p.Glance.Row.Rate.Value).ToString(CultureInfo.InvariantCulture) + "% / h lately"));
            }
            if (spend != null)
            {
                if (spend.CostPerHour != null && spend.CostPerHour > 0)
                {
                    var rate = Value(Format.Money(spend.CostPerHour.Value) + "/h");
                    if (spend.TokensPerMin != null)
                    {
                        rate.Inlines.Add(Run(" · " + Format.Tokens(spend.TokensPerMin.Value) + " tok/min", 11, theme.TextSecondary));
                    }
                    Pair(sheet, "Burn rate", rate);
                }
                else
                {
                    Pair(sheet, "Burn rate", Value("Idle", secondary: true));
                }
                if (spend.Window != null)
                {
                    var label = spend.WindowLabel != "" ? spend.WindowLabel + " window" : "This window";
                    Pair(sheet, label, Spent(spend.Window, cacheShare: false));
                }
                if (spend.Today != null) Pair(sheet, "Today", Spent(spend.Today, cacheShare: true));
                if (spend.Week != null) Pair(sheet, "7 days", Spent(spend.Week, cacheShare: false));
                if (spend.Month != null) Pair(sheet, "30 days", Spent(spend.Month, cacheShare: false));
                if (spend.Models.Count > 0)
                {
                    var models = Rich();
                    AddShares(models, spend.Models.Take(2), percent: true);
                    Pair(sheet, "Models, 7 d", models);
                }
                if (spend.Projects.Count > 0)
                {
                    var projects = Rich();
                    AddShares(projects, spend.Projects.Take(2), percent: false);
                    Pair(sheet, "Projects, 7 d", projects);
                }
            }
            if (sheet.Children.Count > 0)
            {
                inner.Children.Add(sheet);
            }
            if (spend != null && spend.Estimated)
            {
                var note = Text("Some models priced by their family's rate.", 10.5, theme.TextTertiary);
                note.Margin = new Thickness(0, 4, 0, 0);
                inner.Children.Add(note);
            }
            return WrapExpanded(inner);
        }

        private Border WrapExpanded(UIElement child) => new Border
        {
            Child = child,
            Margin = new Thickness(RowPad, 2, RowPad, 6),
            Padding = new Thickness(9, 7, 9, 8),
            CornerRadius = new CornerRadius(5.5),
            Background = theme.SubWellFill,
            BorderBrush = Brush(theme.Divider),
            BorderThickness = new Thickness(1),
        };

        private FrameworkElement Tokens(Provider p, Row row)
        {
            var block = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            var sheet = new Grid();
            sheet.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(KeyColumn) });
            sheet.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var count = Value(row.Count.ToString(CultureInfo.InvariantCulture) + " waiting");
            if (row.Usable > 0)
            {
                count.Inlines.Add(Run(" · " + (row.Usable >= row.Count ? "usable now" : row.Usable + " usable now"), 11, theme.Accent, FontWeights.Bold));
            }
            Pair(sheet, TokenLabel, count);
            foreach (var token in row.Tokens)
            {
                var expires = Value(Clock.When(token.Expires));
                var countdown = Run("", 11, theme.TextSecondary);
                expires.Inlines.Add(countdown);
                var at = token.Expires;
                var many = token.Count > 1 ? " · " + token.Count + " tokens" : "";
                tickers.Add(() => countdown.Text = " · in " + Clock.Left(at) + many);
                expires.ToolTip = (token.Kind != "" ? token.Kind + ". " : "")
                    + Clock.Full(token.Count == 1 ? "Expires" : token.Count + " expire", at) + ". Unused tokens are lost then.";
                Pair(sheet, token.Kind != "" ? token.Kind : "Expires", expires);
            }
            block.Children.Add(sheet);
            var note = Text("Redeem one in " + RedeemIn(p.Name) + "; Fleet only reads them.", 11, theme.TextSecondary);
            note.TextWrapping = TextWrapping.Wrap;
            note.TextTrimming = TextTrimming.None;
            note.Margin = new Thickness(0, 3, 0, 0);
            block.Children.Add(note);
            return block;
        }

        private const string OpenAiAdmin = "openai-admin";

        private FrameworkElement Credits(Provider p, Row credits)
        {
            var block = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            if (credits != null)
            {
                var sheet = new Grid();
                sheet.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(KeyColumn) });
                sheet.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Pair(sheet, "API credits", Value(credits.Value));
                if (credits.Amount != null && credits.AmountTotal != null)
                {
                    var used = Value(Format.Money(credits.Amount.Value) + " of " + Format.Money(credits.AmountTotal.Value));
                    if (credits.Since != null) used.Inlines.Add(Run(" since " + Clock.Date(credits.Since), 11, theme.TextSecondary));
                    Pair(sheet, "Used", used);
                    if (credits.Today != null)
                    {
                        var today = Value(Format.Money(credits.Today.Value));
                        today.ToolTip = "Today's bucket of OpenAI's cost report so far. Reports can lag behind requests.";
                        Pair(sheet, "Today (UTC)", today);
                    }
                }
                if (credits.ResetAt != null)
                {
                    var renews = Value(Clock.When(credits.ResetAt));
                    var countdown = Run("", 11, theme.TextSecondary);
                    renews.Inlines.Add(countdown);
                    var at = credits.ResetAt;
                    tickers.Add(() => countdown.Text = " · in " + Clock.Left(at));
                    renews.ToolTip = Clock.Full("Renews", at) + ". Unused credits don't roll over.";
                    Pair(sheet, "Renews", renews);
                }
                block.Children.Add(sheet);
            }
            if (p.Note != "")
            {
                var note = Text(p.Note, 11, theme.TextSecondary);
                note.TextWrapping = TextWrapping.Wrap;
                note.TextTrimming = TextTrimming.None;
                note.Margin = new Thickness(0, 4, 0, 7);
                block.Children.Add(note);
            }
            if (credits != null)
            {
                var buttons = new StackPanel { Orientation = Orientation.Horizontal };
                buttons.Children.Add(Button("Open billing", "See the API credit balance in OpenAI Platform billing",
                    () => ActionClicked?.Invoke("openai-billing")));
                if (!data.ApiAccounts.TryGetValue(OpenAiAdmin, out var source) || source == "")
                {
                    var add = Button("Add admin key", "Save an admin key for the linked OpenAI API organization", ShowSettings);
                    add.Margin = new Thickness(6, 0, 0, 0);
                    buttons.Children.Add(add);
                }
                block.Children.Add(buttons);
            }
            return block;
        }

        private static TextBlock Rich()
        {
            var block = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Top };
            Typography.SetNumeralAlignment(block, FontNumeralAlignment.Tabular);
            return block;
        }

        private TextBlock Value(string text, bool secondary = false)
        {
            var block = Rich();
            block.Inlines.Add(Run(text, 11, secondary ? theme.TextSecondary : theme.Text, secondary ? FontWeights.Normal : FontWeights.Bold));
            return block;
        }

        private TextBlock Spent(Totals t, bool cacheShare)
        {
            var block = Value(Format.Money(t.Cost));
            var detail = " · " + Format.Tokens(t.Tokens) + " tokens";
            var input = t.Input + t.CacheRead + t.CacheWrite;
            if (cacheShare && input > 0 && t.CacheRead > 0)
            {
                detail += " · " + Format.Percent(t.CacheRead / input) + " cache";
            }
            block.Inlines.Add(Run(detail, 11, theme.TextSecondary));
            return block;
        }

        private void AddShares(TextBlock block, IEnumerable<Share> shares, bool percent)
        {
            var first = true;
            foreach (var share in shares)
            {
                if (!first) block.Inlines.Add(Run(" · ", 11, theme.TextTertiary));
                block.Inlines.Add(Run(share.Name, 11, theme.Text));
                block.Inlines.Add(Run(" " + (percent ? Format.Percent(share.Part) : Format.Money(share.Cost, compact: true)), 11, theme.TextSecondary));
                first = false;
            }
        }

        private FrameworkElement Limits(Provider p, bool showGroups = false)
        {
            var groups = showGroups && p.AllGroups.Count > p.Groups.Count ? p.AllGroups : p.Groups;
            var rows = groups.SelectMany(g => g.Rows.Select(r => new { Group = g.Title, Row = r }))
                .Where(x => x.Row.Label != CreditsLabel && !(x.Row.Label == TokenLabel && x.Row.Count > 0))
                .ToList();
            if (rows.Count == 0)
            {
                return null;
            }
            var table = new Grid { Margin = new Thickness(0, 1, 0, 0) };
            foreach (var width in new[] { 78.0, 42, -1, 78 })
            {
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = width < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
            }
            var head = new[] { "Limit", Units == "left" ? "Left" : "Used", "Pace", "Resets" };
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var c = 0; c < head.Length; c++)
            {
                var cell = Text(head[c], 10.5, theme.TextTertiary, FontWeights.SemiBold);
                cell.Margin = new Thickness(c == 2 ? 8 : 0, 0, 0, 3);
                cell.HorizontalAlignment = c == 1 || c == 3 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                Grid.SetColumn(cell, c);
                table.Children.Add(cell);
            }
            string lastGroup = null;
            foreach (var item in rows)
            {
                if (showGroups && item.Group != "" && item.Group != lastGroup)
                {
                    var groupRow = table.RowDefinitions.Count;
                    table.RowDefinitions.Add(new RowDefinition { Height = new GridLength(19) });
                    var group = Text(item.Group, 11.5, theme.Text, FontWeights.Bold);
                    Grid.SetColumnSpan(group, 4);
                    Cell(table, groupRow, 0, group, HorizontalAlignment.Left);
                }
                lastGroup = item.Group;
                var row = item.Row;
                var r = table.RowDefinitions.Count;
                table.RowDefinitions.Add(new RowDefinition { Height = new GridLength(19) });
                var name = ShortLabel(row);
                var label = !showGroups && item.Group != "" ? item.Group + " " + LowerFirst(name) : name;
                label = label.Length > 0 ? char.ToUpperInvariant(label[0]) + label.Substring(1) : "Usage";
                var labelCell = Text(label, 11, theme.TextSecondary);
                labelCell.ToolTip = label;
                Cell(table, r, 0, labelCell, HorizontalAlignment.Left);
                if (row.Pct == null)
                {
                    var value = Text(row.Value, 11, theme.Text, FontWeights.Bold, tabular: true);
                    Grid.SetColumnSpan(value, 3);
                    Cell(table, r, 1, value, HorizontalAlignment.Right);
                    continue;
                }
                Cell(table, r, 1, Text(Math.Round(Shown(row.Pct.Value)).ToString(CultureInfo.InvariantCulture) + "%", 11, theme.Text, FontWeights.Bold, tabular: true), HorizontalAlignment.Right);
                var pace = Pace(row, out var tone);
                var paceCell = Text(pace, 11, tone);
                paceCell.Margin = new Thickness(8, 0, 0, 0);
                var rate = row.Rate != null && row.Rate >= 0.5 ? "Lately " + Math.Round(row.Rate.Value).ToString(CultureInfo.InvariantCulture) + "% an hour" : "";
                var paceTip = row.RunoutAt != null ? "At this pace it is used up " + Clock.Full("on", row.RunoutAt) + ", before it resets" : "";
                paceTip = string.Join(". ", new[] { paceTip, rate }.Where(t => t != ""));
                if (paceTip != "")
                {
                    paceCell.ToolTip = paceTip + ".";
                    ToolTipService.SetInitialShowDelay(paceCell, 400);
                }
                Cell(table, r, 2, paceCell, HorizontalAlignment.Left);
                var reset = Text("", 11, theme.TextSecondary, tabular: true);
                tickers.Add(() => reset.Text = row.ResetAt == null ? "" : Clock.Day(row.ResetAt));
                if (row.ResetAt != null)
                {
                    reset.ToolTip = Clock.Full(ResetVerb(row), row.ResetAt);
                    ToolTipService.SetInitialShowDelay(reset, 400);
                }
                Cell(table, r, 3, reset, HorizontalAlignment.Right);
            }
            return table;
        }

        private static string LowerFirst(string text) =>
            text.Length > 1 && char.IsUpper(text[1]) ? text : text.Length > 0 ? char.ToLowerInvariant(text[0]) + text.Substring(1) : text;

        private static void Cell(Grid table, int row, int column, FrameworkElement element, HorizontalAlignment align)
        {
            element.HorizontalAlignment = align;
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            table.Children.Add(element);
        }

        private string Pace(Row row, out Color tone)
        {
            tone = theme.TextSecondary;
            if (row.State == "full")
            {
                tone = theme.CriticalText;
                return "limit reached";
            }
            if (row.RunoutAt != null)
            {
                tone = theme.CautionText;
                return "out " + Clock.Day(row.RunoutAt);
            }
            if (row.Pct == 0)
            {
                return "unused";
            }
            if (row.Reserve == null)
            {
                return "—";
            }
            var reserve = row.Reserve.Value;
            if (reserve <= -0.5) return Math.Round(-reserve).ToString(CultureInfo.InvariantCulture) + "% ahead";
            if (reserve >= 0.5) return Math.Round(reserve).ToString(CultureInfo.InvariantCulture) + "% under";
            return "on pace";
        }

        private void Pair(Grid sheet, string key, TextBlock value)
        {
            var row = sheet.RowDefinitions.Count;
            sheet.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = Text(key, 11, theme.TextSecondary);
            label.VerticalAlignment = VerticalAlignment.Top;
            label.Margin = new Thickness(0, 2, 8, 2);
            Grid.SetRow(label, row);
            sheet.Children.Add(label);
            value.Margin = new Thickness(0, 2, 0, 2);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            sheet.Children.Add(value);
        }

        // ---------- logins that need a hand ----------

        private FrameworkElement InactiveRow(Inactive item)
        {
            var grid = new Grid { MinHeight = 28, Margin = new Thickness(0, 1, 0, 1) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Indent) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(InlayIcon(item.Icon, item.Mark, 14, item.Name, opacity: 0.65));

            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            text.Inlines.Add(Run(item.Name, 12, theme.TextSecondary, FontWeights.Bold));
            text.Inlines.Add(Run("  " + item.Label, 11, item.Action != "" ? theme.CautionText : theme.TextTertiary));
            text.ToolTip = item.Tooltip;
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            if (item.Action != "")
            {
                var button = Button(item.Action == "claude-sign-in" ? "Sign in" : item.Action == "api-settings" ? "Settings" : "Renew", item.Tooltip,
                    () => { if (item.Action == "api-settings") ShowSettings(); else ActionClicked?.Invoke(item.Action); }, compact: true);
                Grid.SetColumn(button, 2);
                grid.Children.Add(button);
            }
            return grid;
        }

        // ---------- settings ----------

        private UIElement SettingsPage()
        {
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 2) };

            var showBox = new StackPanel { Margin = new Thickness(4, 2, 4, 2) };
            showBox.Children.Add(SettingRow("Percentages", null, Segmented(new[] { ("used", "Used"), ("left", "Left") }, Units, value =>
            {
                units = value;
                SettingChanged?.Invoke("units", value);
                Rebuild();
            })));
            showBox.Children.Add(ListDivider());
            showBox.Children.Add(SwitchRow("Cost at API prices",
                "Claude Code and Codex token value from local logs.",
                data.Cost, on =>
                {
                    data.Cost = on;
                    SettingChanged?.Invoke("cost", on);
                    Rebuild();
                }));
            stack.Children.Add(BayCard("Show", null, showBox, "Display settings", "antigrav"));

            var claudeBox = new StackPanel { Margin = new Thickness(4, 2, 4, 3) };
            var apiNote = Text("Included Max and Team credits show in Console. An admin key reads organization spend.", 11, theme.TextSecondary);
            apiNote.TextWrapping = TextWrapping.Wrap;
            apiNote.TextTrimming = TextTrimming.None;
            apiNote.Margin = new Thickness(RowPad, 0, RowPad, 5);
            claudeBox.Children.Add(apiNote);
            claudeBox.Children.Add(ApiKeyRow("anthropic", "API key"));
            claudeBox.Children.Add(ApiKeyRow("anthropic-admin", "Admin key"));
            claudeBox.Children.Add(ApiKeyRow("anthropic-backup", "Backup API key"));
            claudeBox.Children.Add(ApiKeyRow("anthropic-backup-admin", "Backup admin key"));
            var billingLink = Button("Open billing", "View included credits and expiry in Console; no saved key required",
                () => ActionClicked?.Invoke("anthropic-billing"));
            billingLink.Margin = new Thickness(RowPad, 5, RowPad, 2);
            claudeBox.Children.Add(billingLink);
            if (apiFeedbackId != OpenAiAdmin) AddApiFeedback(claudeBox);
            stack.Children.Add(BayCard("Claude API", null, claudeBox, "Claude API settings", "claude"));

            var openAiBox = new StackPanel { Margin = new Thickness(4, 2, 4, 3) };
            var creditNote = Text("Pro includes monthly OpenAI API credits. An admin key for the linked API organization lets Fleet count what is left.", 11, theme.TextSecondary);
            creditNote.TextWrapping = TextWrapping.Wrap;
            creditNote.TextTrimming = TextTrimming.None;
            creditNote.Margin = new Thickness(RowPad, 0, RowPad, 5);
            openAiBox.Children.Add(creditNote);
            openAiBox.Children.Add(ApiKeyRow(OpenAiAdmin, "Admin key"));
            var openAiBilling = Button("Open billing", "View the API credit balance in OpenAI Platform billing; no saved key required",
                () => ActionClicked?.Invoke("openai-billing"));
            openAiBilling.Margin = new Thickness(RowPad, 5, RowPad, 2);
            openAiBox.Children.Add(openAiBilling);
            if (apiFeedbackId == OpenAiAdmin) AddApiFeedback(openAiBox);
            stack.Children.Add(BayCard("ChatGPT API credits", null, openAiBox, "ChatGPT API credit settings", "codex"));

            var trayBox = new StackPanel { Margin = new Thickness(4, 2, 4, 2) };
            var segTray = Segmented(new[]
            {
                ("bars", "Bars"), ("ring", "Ring"), ("number", "Number"),
                ("xo-meter", "LED"), ("xo-lcd", "LCD")
            }, data.TrayIcon, value =>
            {
                data.TrayIcon = value;
                SettingChanged?.Invoke("tray_icon", value);
                Rebuild();
            });
            segTray.Margin = new Thickness(RowPad, 2, RowPad, 4);
            trayBox.Children.Add(segTray);
            trayBox.Children.Add(ListDivider());
            trayBox.Children.Add(SwitchRow("Notify me",
                "At 80% and 95%, before run-out, and on reset.",
                data.Alerts, on =>
                {
                    data.Alerts = on;
                    SettingChanged?.Invoke("alerts", on);
                    Rebuild();
                }));
            stack.Children.Add(BayCard("Tray & alerts", null, trayBox, "Tray and alert settings", "lilac"));

            if (data.Known.Count > 0)
            {
                var provBox = new StackPanel { Margin = new Thickness(4, 2, 4, 2) };
                for (var i = 0; i < data.Known.Count; i++)
                {
                    if (i > 0) provBox.Children.Add(ListDivider());
                    var entry = data.Known[i];
                    provBox.Children.Add(SwitchRow(entry.Name, null, !entry.Hidden, on =>
                    {
                        entry.Hidden = !on;
                        SettingChanged?.Invoke("hidden", data.Known.Where(k => k.Hidden).Select(k => k.Id).ToArray());
                        Rebuild();
                    }));
                }
                stack.Children.Add(BayCard("Providers", null, provBox, "Provider visibility", "grok"));
            }

            var version = Text("Fleet " + typeof(PanelView).Assembly.GetName().Version.ToString(3), 10.5, theme.TextTertiary, tabular: true);
            version.Margin = new Thickness(2, 2, 2, 0);
            stack.Children.Add(version);
            return stack;
        }

        private void AddApiFeedback(StackPanel stack)
        {
            if (apiFeedback == "")
            {
                return;
            }
            var feedback = Text(apiFeedback, 11, theme.TextSecondary);
            feedback.TextWrapping = TextWrapping.Wrap;
            feedback.TextTrimming = TextTrimming.None;
            feedback.Margin = new Thickness(RowPad, 4, RowPad, 2);
            stack.Children.Add(feedback);
        }

        private UIElement ApiKeyRow(string id, string title)
        {
            data.ApiAccounts.TryGetValue(id, out var source);
            var enabled = !data.DisabledApiAccounts.Contains(id);
            var stack = new StackPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (source != "environment")
            {
                var connect = Button(source == "windows" ? "Change" : "Connect", "Save a key in Windows Credential Manager", () =>
                {
                    apiInput?.Clear();
                    apiEditing = apiEditing == id ? "" : id;
                    apiFeedback = "";
                    Rebuild();
                }, compact: true);
                connect.IsEnabled = enabled;
                connect.Opacity = enabled ? 1 : 0.45;
                actions.Children.Add(connect);
                if (source == "windows")
                {
                    var remove = Button("Remove", "Remove Fleet's saved key from Windows Credential Manager", () =>
                    {
                        var error = CredentialChanged?.Invoke(id, null) ?? "Key storage is unavailable.";
                        if (error == "") data.ApiAccounts[id] = "";
                        apiFeedback = error == "" ? "Saved key removed." : error;
                        apiFeedbackId = id;
                        apiEditing = "";
                        Rebuild();
                    }, compact: true);
                    remove.Margin = new Thickness(5, 0, 0, 0);
                    actions.Children.Add(remove);
                }
            }
            stack.Children.Add(SettingRow(title, !enabled ? "Disabled in providers.json" : source == "environment" ? "From environment · managed outside Fleet"
                : source == "windows" ? "Saved on this PC" : "No key saved", actions));
            if (apiEditing != id) return stack;
            var input = new PasswordBox
            {
                FontFamily = UiFont, FontSize = 13, MaxLength = 1024,
                Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(RowPad, 4, RowPad, 5),
                Foreground = Brush(theme.Text), Background = theme.SubWellFill,
                BorderBrush = Brush(theme.ControlStroke), BorderThickness = new Thickness(1),
                CaretBrush = Brush(theme.Text),
            };
            apiInput = input;
            input.Loaded += (s, e) => input.Focus();
            AutomationName(input, title + ", hidden key");
            stack.Children.Add(input);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(RowPad, 0, RowPad, 6) };
            Action save = () =>
            {
                string error;
                try { error = CredentialChanged?.Invoke(id, input.Password) ?? "Key storage is unavailable."; }
                finally { input.Clear(); }
                if (error == "")
                {
                    data.ApiAccounts[id] = "windows";
                    apiEditing = "";
                }
                apiFeedback = error == "" ? "Key saved. Checking connection…" : error;
                apiFeedbackId = id;
                Rebuild();
            };
            buttons.Children.Add(Button("Save key", "Save securely and refresh usage", save, compact: true));
            var cancel = Button("Cancel", "Discard this key", () => { input.Clear(); apiEditing = ""; Rebuild(); }, compact: true);
            cancel.Margin = new Thickness(5, 0, 0, 0);
            buttons.Children.Add(cancel);
            input.KeyDown += (s, e) => { if (e.Key == Key.Enter) { save(); e.Handled = true; } };
            stack.Children.Add(buttons);
            return stack;
        }

        private UIElement SettingRow(string title, string note, UIElement control)
        {
            var grid = new Grid { MinHeight = 32, Margin = new Thickness(RowPad, 1, RowPad, 1) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 10, 2) };
            text.Children.Add(Text(title, 12, theme.Text, FontWeights.SemiBold));
            if (note != null)
            {
                var hint = Text(note, 10.5, theme.TextSecondary);
                hint.TextWrapping = TextWrapping.Wrap;
                hint.TextTrimming = TextTrimming.None;
                hint.Margin = new Thickness(0, 1, 0, 0);
                text.Children.Add(hint);
            }
            grid.Children.Add(text);
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
            return grid;
        }

        private FrameworkElement Segmented((string Value, string Text)[] options, string current, Action<string> pick)
        {
            var track = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = theme.SubWellFill,
                BorderBrush = theme.RecessRim,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(2),
                MinWidth = 136,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var row = new UniformGrid { Rows = 1, Columns = options.Length };
            foreach (var option in options)
            {
                var on = option.Value == current;
                var label = Text(option.Text, 11.5, on ? theme.Text : theme.TextSecondary, on ? FontWeights.Bold : FontWeights.Normal);
                label.HorizontalAlignment = HorizontalAlignment.Center;

                var innerGrid = new Grid();
                if (on)
                {
                    innerGrid.Children.Add(new Border
                    {
                        CornerRadius = new CornerRadius(3.5),
                        BorderBrush = theme.RaisedRim,
                        BorderThickness = new Thickness(1),
                        IsHitTestVisible = false,
                    });
                }
                label.Margin = new Thickness(10, 3, 10, 4);
                innerGrid.Children.Add(label);

                var segment = new Border
                {
                    CornerRadius = new CornerRadius(4.5),
                    Background = on ? theme.MetalFace : Brushes.Transparent,
                    BorderBrush = on ? Brush(theme.HoverBorder) : Brushes.Transparent,
                    BorderThickness = new Thickness(on ? 1 : 0),
                    Child = innerGrid,
                    Cursor = on ? Cursors.Arrow : Cursors.Hand,
                };
                AutomationName(segment, option.Text);
                if (!on)
                {
                    var value = option.Value;
                    segment.MouseEnter += (s, e) => segment.Background = Brush(theme.Hover);
                    segment.MouseLeave += (s, e) => segment.Background = Brushes.Transparent;
                    OnClick(segment, () => pick(value));
                }
                row.Children.Add(segment);
            }
            track.Child = row;
            return track;
        }

        private UIElement SwitchRow(string title, string note, bool on, Action<bool> set)
        {
            var capInner = new Grid();
            capInner.Children.Add(new Border { CornerRadius = new CornerRadius(3), BorderBrush = theme.RaisedRim, BorderThickness = new Thickness(1) });
            capInner.Children.Add(new Border
            {
                Width = 2, Height = 8, CornerRadius = new CornerRadius(1),
                Background = Brush(on ? theme.Cyan : theme.StrongStroke),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
            var cap = new Border
            {
                Width = 17, Height = 14, CornerRadius = new CornerRadius(4),
                Background = theme.MetalFace,
                BorderBrush = Brush(on ? theme.HoverBorder : theme.ControlStrokeBottom),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = capInner,
            };
            var toggle = new Border
            {
                Width = 38, Height = 19, CornerRadius = new CornerRadius(5.5),
                Background = on ? theme.LcdGlass : theme.SubWellFill,
                BorderBrush = theme.RecessRim,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(2, 0, 2, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = cap,
            };
            var row = (Grid)SettingRow(title, note, toggle);
            row.Background = Brushes.Transparent;
            row.Cursor = Cursors.Hand;
            AutomationName(row, title + (on ? ", on" : ", off"));
            OnClick(row, () => set(!on));
            return row;
        }

        // ---------- Aetherware hardware building blocks ----------

        private Border LcdBadge(string text, string state = "calm", double minWidth = 42)
        {
            var crit = state == "full" || state == "high";
            var inner = new Grid();
            inner.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(3.5),
                Background = crit ? theme.LcdCritGlass : theme.LcdGlass,
            });
            var readout = new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = Brush(crit ? theme.LcdCritText : theme.LcdText),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, -1, 5, 0),
            };
            Typography.SetNumeralAlignment(readout, FontNumeralAlignment.Tabular);
            inner.Children.Add(readout);

            return new Border
            {
                Height = 19,
                MinWidth = minWidth,
                Padding = new Thickness(1),
                CornerRadius = new CornerRadius(4.5),
                Background = Brush(crit ? theme.Critical : theme.LcdWellEdge),
                BorderBrush = theme.RecessRim,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = inner,
            };
        }

        private Border CalmBadge(string text, double minWidth = 0)
        {
            var label = Text(text, 10.5, theme.Text, FontWeights.Bold, tabular: true);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.Margin = new Thickness(6, 0, 6, 0);
            return new Border
            {
                Height = 18,
                MinWidth = minWidth,
                CornerRadius = new CornerRadius(4.5),
                Background = theme.LcdCalmGlass,
                BorderBrush = theme.RecessRim,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = label,
            };
        }

        private static Image Sprite(string fileName, double size)
        {
            size = Math.Round(size);
            BitmapSource bmp;
            var key = fileName + "|" + size;
            lock (sprites)
            {
                if (!sprites.TryGetValue(key, out bmp))
                {
                    try
                    {
                        var decoded = new BitmapImage();
                        decoded.BeginInit();
                        decoded.UriSource = new Uri("pack://application:,,,/FleetPanel;component/Assets/" + fileName, UriKind.Absolute);
                        decoded.CacheOption = BitmapCacheOption.OnLoad;
                        decoded.EndInit();
                        var bgra = new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0);
                        var raw = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
                        bgra.CopyPixels(raw, bgra.PixelWidth * 4, 0);
                        bmp = Downsample(raw, bgra.PixelWidth, bgra.PixelHeight, (int)size);
                    }
                    catch (Exception)
                    {
                        bmp = null;
                    }
                    sprites[key] = bmp;
                }
            }
            if (bmp == null) return null;
            var img = new Image
            {
                Source = bmp,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                SnapsToDevicePixels = true,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            return img;
        }

        /// <summary>
        /// Area-average a straight-alpha BGRA picture down to px by px (aspect kept,
        /// centred), so a 64 px sprite or a 1024 px logo lands on whole screen pixels
        /// instead of being smoothed by the compositor at draw time.
        /// </summary>
        private static BitmapSource Downsample(byte[] src, int w, int h, int px)
        {
            px = Math.Max(1, px);
            var scale = Math.Max(w, h) / (double)px;
            var dw = Math.Max(1, (int)Math.Round(w / scale));
            var dh = Math.Max(1, (int)Math.Round(h / scale));
            var offX = (px - dw) / 2;
            var offY = (px - dh) / 2;
            var dst = new byte[px * px * 4];
            for (var dy = 0; dy < dh; dy++)
            {
                double y0 = dy * scale, y1 = Math.Min(h, (dy + 1) * scale);
                for (var dx = 0; dx < dw; dx++)
                {
                    double x0 = dx * scale, x1 = Math.Min(w, (dx + 1) * scale);
                    double a = 0, r = 0, g = 0, b = 0, area = 0;
                    for (var sy = (int)y0; sy < Math.Ceiling(y1); sy++)
                    {
                        var wy = Math.Min(sy + 1, y1) - Math.Max(sy, y0);
                        if (wy <= 0) continue;
                        for (var sx = (int)x0; sx < Math.Ceiling(x1); sx++)
                        {
                            var wx = Math.Min(sx + 1, x1) - Math.Max(sx, x0);
                            if (wx <= 0) continue;
                            var weight = wx * wy;
                            var i = (sy * w + sx) * 4;
                            var alpha = src[i + 3] / 255.0;
                            // Premultiplied, so transparent pixels do not darken the edges.
                            b += src[i] * alpha * weight;
                            g += src[i + 1] * alpha * weight;
                            r += src[i + 2] * alpha * weight;
                            a += alpha * weight;
                            area += weight;
                        }
                    }
                    var o = ((dy + offY) * px + dx + offX) * 4;
                    if (a > 0)
                    {
                        dst[o] = (byte)Math.Min(255, Math.Round(b / a));
                        dst[o + 1] = (byte)Math.Min(255, Math.Round(g / a));
                        dst[o + 2] = (byte)Math.Min(255, Math.Round(r / a));
                    }
                    dst[o + 3] = (byte)Math.Min(255, Math.Round(a / Math.Max(1e-9, area) * 255));
                }
            }
            var bitmap = BitmapSource.Create(px, px, 96, 96, PixelFormats.Bgra32, null, dst, px * 4);
            bitmap.Freeze();
            return bitmap;
        }

        /// <summary>Recessed Aetherware segmented LED bar with an optional pace marker.</summary>
        private sealed class Meter : FrameworkElement
        {
            private readonly Theme theme;
            private readonly double value;
            private readonly Color fill;
            private readonly double? pace;

            public Meter(Theme theme, double value, Color fill, double? pace)
            {
                this.theme = theme;
                this.value = Math.Max(0, Math.Min(100, value));
                this.fill = fill;
                this.pace = pace;
                Height = 11;
                SnapsToDevicePixels = true;
            }

            protected override void OnRender(DrawingContext dc)
            {
                var w = ActualWidth;
                if (w < 8) return;
                var h = 9.0;
                var y = Math.Round((ActualHeight - h) / 2);

                // Recessed meter well with top shadow and bottom highlight rim.
                dc.DrawRoundedRectangle(theme.MeterWell, new Pen(theme.RecessRim, 1), new Rect(0.5, y + 0.5, Math.Max(1, w - 1), h - 1), 3.5, 3.5);

                // Lay out the LEDs in physical pixels so their edges stay crisp at any DPI.
                var dpi = VisualTreeHelper.GetDpi(this);
                var sx = dpi.DpiScaleX;
                var sy = dpi.DpiScaleY;
                var left = (int)Math.Ceiling(2.5 * sx);
                var right = (int)Math.Floor((w - 2.5) * sx);
                var top = (int)Math.Ceiling((y + 2) * sy);
                var bottom = (int)Math.Floor((y + h - 2) * sy);
                var gap = Math.Max(1, (int)Math.Round(sx));
                var count = Math.Max(1, (right - left + gap) / Math.Max(1, (int)Math.Round(5 * sx)));
                var litCount = value <= 0 ? 0 : Math.Max(1, (int)Math.Round(count * value / 100.0));
                var available = right - left - gap * (count - 1);
                var unlitBrush = Brush(theme.LedOff);
                var litBrush = Brush(fill);

                for (var i = 0; i < count; i++)
                {
                    var start = left + i * gap + i * available / count;
                    var end = left + i * gap + (i + 1) * available / count;
                    dc.DrawRectangle(i < litCount ? litBrush : unlitBrush, null,
                        new Rect(start / sx, top / sy, (end - start) / sx, (bottom - top) / sy));
                }

                if (pace != null && pace > 0.02 && pace < 0.98)
                {
                    var marker = Math.Round(left + (right - left) * pace.Value);
                    dc.DrawRectangle(Brush(theme.PaceTick), null,
                        new Rect(marker / sx, top / sy, gap / sx, (bottom - top) / sy));
                }
            }
        }

        /// <summary>24-hour hourly bars inside a recessed studio chart well.</summary>
        private sealed class Activity : FrameworkElement
        {
            private readonly Theme theme;
            private readonly double[] values;

            public Activity(Theme theme, IList<double> values)
            {
                this.theme = theme;
                this.values = values.ToArray();
                SnapsToDevicePixels = true;
            }

            protected override void OnRender(DrawingContext dc)
            {
                var w = ActualWidth;
                var h = ActualHeight;
                var n = values.Length;
                dc.DrawRectangle(Brush(theme.Divider), null, new Rect(0, h - 1, w, 1));
                var max = values.Max();
                if (n == 0 || max <= 0)
                {
                    return;
                }
                const double gap = 2;
                var bar = (w - gap * (n - 1)) / n;
                var dim = Brush(Theme.WithAlpha(theme.Cyan, theme.Light ? 0.65 : 0.58));
                var full = Brush(theme.Cyan);
                for (var i = 0; i < n; i++)
                {
                    if (values[i] <= 0)
                    {
                        continue;
                    }
                    var height = Math.Max(2, Math.Round((h - 2) * values[i] / max));
                    var x = Math.Round(i * (bar + gap));
                    var right = Math.Round(i * (bar + gap) + bar);
                    var radius = Math.Min(1.5, (right - x) / 2);
                    dc.DrawRoundedRectangle(i == n - 1 ? full : dim, null, new Rect(x, h - 1 - height, Math.Max(1, right - x), height), radius, radius);
                }
            }
        }

        private sealed class Reveal : Decorator
        {
            public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
                "Progress", typeof(double), typeof(Reveal), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

            public Reveal() { ClipToBounds = true; }

            public double Progress
            {
                get => (double)GetValue(ProgressProperty);
                set => SetValue(ProgressProperty, value);
            }

            protected override Size MeasureOverride(Size constraint)
            {
                if (Child == null)
                {
                    return new Size(0, 0);
                }
                Child.Measure(new Size(constraint.Width, double.PositiveInfinity));
                return new Size(Child.DesiredSize.Width, Child.DesiredSize.Height * Math.Max(0, Math.Min(1, Progress)));
            }

            protected override Size ArrangeOverride(Size size)
            {
                Child?.Arrange(new Rect(0, 0, size.Width, Child.DesiredSize.Height));
                return size;
            }
        }

        private sealed class Pinned : Decorator
        {
            public Size Extent;

            protected override Size MeasureOverride(Size constraint)
            {
                Child?.Measure(Extent);
                return new Size(0, 0);
            }

            protected override Size ArrangeOverride(Size size)
            {
                Child?.Arrange(new Rect(Extent));
                return size;
            }
        }

        private sealed class Bezier : EasingFunctionBase
        {
            private readonly double x1, y1, x2, y2;

            public Bezier(double x1, double y1, double x2, double y2)
            {
                this.x1 = x1;
                this.y1 = y1;
                this.x2 = x2;
                this.y2 = y2;
                EasingMode = EasingMode.EaseIn;
            }

            private static double Curve(double s, double a, double b) =>
                3 * (1 - s) * (1 - s) * s * a + 3 * (1 - s) * s * s * b + s * s * s;

            protected override double EaseInCore(double t)
            {
                double lo = 0, hi = 1, s = t;
                for (var i = 0; i < 24; i++)
                {
                    s = (lo + hi) / 2;
                    if (Curve(s, x1, x2) < t) lo = s;
                    else hi = s;
                }
                return Curve(s, y1, y2);
            }

            protected override Freezable CreateInstanceCore() => new Bezier(x1, y1, x2, y2);
        }

        private Border BackButton(string name, Action click)
        {
            var path = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 5,0 L 0,4.5 L 5,9"),
                Stroke = Brush(theme.Text),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(-1, 0, 0, 0),
            };
            return RaisedKey(path, 24, 24, name, click);
        }

        private Border SpriteButton(string spriteFile, string fallbackGlyph, string name, Action click, Transform iconTransform = null)
        {
            FrameworkElement icon = Sprite(spriteFile, 14);
            if (icon == null)
            {
                icon = new TextBlock
                {
                    Text = fallbackGlyph, FontFamily = IconFont, FontSize = 13, Foreground = Brush(theme.Text),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
            }
            if (iconTransform != null)
            {
                icon.RenderTransformOrigin = new Point(0.5, 0.5);
                icon.RenderTransform = iconTransform;
            }
            return RaisedKey(icon, 24, 24, name, click);
        }

        private Border RaisedKey(UIElement contentChild, double width, double height, string name, Action click)
        {
            var rim = new Border
            {
                CornerRadius = new CornerRadius(4),
                BorderBrush = theme.RaisedRim,
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
            };
            var grid = new Grid();
            grid.Children.Add(rim);
            grid.Children.Add(contentChild);

            var button = new Border
            {
                Width = width, Height = height,
                CornerRadius = new CornerRadius(5),
                Background = theme.MetalFace,
                BorderBrush = Brush(theme.ControlStroke),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = grid,
                ToolTip = name,
                Focusable = true,
            };
            WireMetalInteractive(button, rim, click);
            ToolTipService.SetInitialShowDelay(button, 500);
            AutomationName(button, name);
            return button;
        }

        /// <summary>Curved Aetherware raised metallic button with top-lit rim and recessed press.</summary>
        private Border Button(string text, string tip, Action click, bool compact = false)
        {
            var label = Text(text, compact ? 11.5 : 12, theme.Text, FontWeights.Bold);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.Margin = compact ? new Thickness(9, 0, 9, 1) : new Thickness(12, 4, 12, 5);

            var rim = new Border
            {
                CornerRadius = new CornerRadius(4.5),
                BorderBrush = theme.RaisedRim,
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
            };
            var grid = new Grid();
            grid.Children.Add(rim);
            grid.Children.Add(label);

            var button = new Border
            {
                Child = grid,
                Height = compact ? 24 : double.NaN,
                MinWidth = compact ? 0 : 68,
                CornerRadius = new CornerRadius(5.5),
                Background = theme.MetalFace,
                BorderBrush = Brush(theme.ControlStroke),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = tip,
                Focusable = true,
            };
            WireMetalInteractive(button, rim, click);
            AutomationName(button, text);
            return button;
        }

        private void WireMetalInteractive(Border face, Border rim, Action click)
        {
            face.MouseEnter += (s, e) =>
            {
                face.Background = theme.MetalHover;
                face.BorderBrush = Brush(theme.HoverBorder);
            };
            face.MouseLeave += (s, e) =>
            {
                face.Background = theme.MetalFace;
                face.BorderBrush = Brush(face.IsKeyboardFocused ? theme.FocusBorder : theme.ControlStroke);
                rim.BorderBrush = theme.RaisedRim;
            };
            face.PreviewMouseLeftButtonDown += (s, e) =>
            {
                face.Background = theme.MetalPressed;
                rim.BorderBrush = theme.RecessRim;
            };
            face.PreviewMouseLeftButtonUp += (s, e) =>
            {
                face.Background = face.IsMouseOver ? theme.MetalHover : theme.MetalFace;
                rim.BorderBrush = theme.RaisedRim;
            };
            OnClick(face, click);
            face.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter || e.Key == Key.Space) { click(); e.Handled = true; }
            };
            face.GotKeyboardFocus += (s, e) => face.BorderBrush = Brush(theme.FocusBorder);
            face.LostKeyboardFocus += (s, e) => face.BorderBrush = Brush(face.IsMouseOver ? theme.HoverBorder : theme.ControlStroke);
        }

        private TextBlock Text(string text, double size, Color color, FontWeight? weight = null, bool tabular = false)
        {
            var block = new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = Px(size),
                FontWeight = weight ?? FontWeights.Normal,
                Foreground = Brush(color),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            if (tabular)
            {
                Typography.SetNumeralAlignment(block, FontNumeralAlignment.Tabular);
            }
            return block;
        }

        private static Run Run(string text, double size, Color color, FontWeight? weight = null) => new Run(text)
        {
            FontFamily = UiFont, FontSize = Px(size), Foreground = Brush(color), FontWeight = weight ?? FontWeights.Normal,
        };

        /// <summary>Text sizes land on whole pixels, where the font's hinting applies.</summary>
        internal static double Px(double size) => Math.Round(size, MidpointRounding.AwayFromZero);

        private FrameworkElement Icon(string path, string mark, double size)
        {
            size = Math.Round(size);
            var mask = LoadMask(path, (int)size);
            if (mask != null)
            {
                var brush = new ImageBrush(mask) { Stretch = Stretch.Fill };
                brush.Freeze();
                var glyph = new Rectangle { Width = size, Height = size, Fill = Brush(theme.Text), OpacityMask = brush, VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = true };
                RenderOptions.SetBitmapScalingMode(glyph, BitmapScalingMode.NearestNeighbor);
                return glyph;
            }
            var tile = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            tile.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1.1),
                BorderBrush = Brush(Theme.WithAlpha(theme.Text, 0.72)),
                Background = theme.SubWellFill,
            });
            tile.Children.Add(new TextBlock
            {
                Text = mark, FontFamily = UiFont, FontSize = Px(Math.Max(7, size * 0.43)), FontWeight = FontWeights.Bold,
                Foreground = Brush(theme.Text), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
            return tile;
        }

        private ImageSource LoadMask(string path, int px)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return null;
            }
            if (masks.TryGetValue(path + "|" + px, out var cached))
            {
                return cached;
            }
            ImageSource result = null;
            try
            {
                var decoded = new BitmapImage();
                decoded.BeginInit();
                decoded.CacheOption = BitmapCacheOption.OnLoad;
                decoded.UriSource = new Uri(path);
                decoded.DecodePixelWidth = 96;
                decoded.EndInit();
                var source = new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0);
                int w = source.PixelWidth, h = source.PixelHeight;
                var pixels = new byte[w * h * 4];
                source.CopyPixels(pixels, w * 4, 0);
                int opaque = 0;
                double light = 0;
                for (var i = 0; i < w * h; i++)
                {
                    if (pixels[i * 4 + 3] > 200)
                    {
                        opaque++;
                        light += 0.114 * pixels[i * 4] + 0.587 * pixels[i * 4 + 1] + 0.299 * pixels[i * 4 + 2];
                    }
                }
                var ink = opaque > w * h * 0.7 && light / Math.Max(1, opaque) > 150;
                var alpha = new byte[w * h];
                int minX = w, minY = h, maxX = -1, maxY = -1;
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        var i = y * w + x;
                        double a = pixels[i * 4 + 3];
                        if (ink)
                        {
                            var lum = 0.114 * pixels[i * 4] + 0.587 * pixels[i * 4 + 1] + 0.299 * pixels[i * 4 + 2];
                            a = a / 255.0 * Math.Max(0, Math.Min(255, (235 - lum) * 255 / 190));
                        }
                        alpha[i] = (byte)a;
                        if (a > 40)
                        {
                            minX = Math.Min(minX, x);
                            maxX = Math.Max(maxX, x);
                            minY = Math.Min(minY, y);
                            maxY = Math.Max(maxY, y);
                        }
                    }
                }
                if (maxX >= minX && maxY >= minY)
                {
                    var side = Math.Max(maxX - minX + 1, maxY - minY + 1);
                    var square = side + 2;
                    var output = new byte[square * square * 4];
                    var ox = (square - (maxX - minX + 1)) / 2;
                    var oy = (square - (maxY - minY + 1)) / 2;
                    for (var y = minY; y <= maxY; y++)
                    {
                        for (var x = minX; x <= maxX; x++)
                        {
                            var o = ((y - minY + oy) * square + (x - minX + ox)) * 4;
                            output[o] = output[o + 1] = output[o + 2] = 255;
                            output[o + 3] = alpha[y * w + x];
                        }
                    }
                    result = Downsample(output, square, square, px);
                }
            }
            catch (Exception)
            {
                result = null;
            }
            masks[path + "|" + px] = result;
            return result;
        }

        private static void OnClick(UIElement element, Action action)
        {
            var pressed = false;
            element.MouseLeftButtonDown += (s, e) =>
            {
                pressed = true;
                element.CaptureMouse();
                e.Handled = true;
            };
            element.LostMouseCapture += (s, e) => pressed = false;
            element.MouseLeftButtonUp += (s, e) =>
            {
                var inside = element.IsMouseOver || element.InputHitTest(e.GetPosition(element)) != null;
                var was = pressed;
                pressed = false;
                element.ReleaseMouseCapture();
                e.Handled = true;
                if (was && inside)
                {
                    action();
                }
            };
        }

        private static void AutomationName(DependencyObject element, string name) =>
            System.Windows.Automation.AutomationProperties.SetName(element, name);

        private static SolidColorBrush Brush(Color color)
        {
            lock (brushes)
            {
                if (brushes.TryGetValue(color, out var existing)) return existing;
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                if (brushes.Count < 160) brushes[color] = brush;
                return brush;
            }
        }
    }
}
