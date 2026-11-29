using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace FleetPanel
{
    /// <summary>
    /// Aetherware Studio tokens for the two OS themes: Air (pale cool brushed metal,
    /// recessed bays and cyan pixel LCDs) and Dusk (cool gunmetal slate with luminous
    /// cyan LCDs). All composite brushes are frozen once per theme.
    /// </summary>
    internal sealed class Theme
    {
        public bool Light;
        // Text hierarchy (WCAG-checked on faceplate and recessed bays).
        public Color Text, TextSecondary, TextTertiary;
        // Structural lines and subtle pointer washes.
        public Color Edge, Divider, Hover, Pressed;
        public Color TitleSeam, TitleHighlight, HoverBorder, FocusBorder;
        // Control faces and strokes.
        public Color ControlFill, ControlHover, ControlPressed, ControlStroke, ControlStrokeBottom, StrongStroke, StrongFill, OnAccent;
        // Telemetry meters and LCD readouts.
        public Color Track, Cyan, Accent, Caution, Critical, CautionText, CriticalText;
        public Color LcdText, LcdCritText, LcdWellEdge, LedOff, PaceTick;
        public Color Shadow;
        public double ShadowOpacity;
        // Live backdrop acrylic parameters (GlassEffect).
        public Color Fallback, Luminosity, Tint;
        public double LuminosityOpacity, TintOpacity, Grain;

        // Frozen hardware surface brushes.
        public Brush Faceplate, TitleBar, RaisedRim, RecessRim, BayFill, SubWellFill;
        public Brush MetalFace, MetalHover, MetalPressed;
        public Brush LcdGlass, LcdCritGlass, LcdCalmGlass, LcdScan, MeterWell;

        public static bool SystemIsLight()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    return Convert.ToInt32(key?.GetValue("AppsUseLightTheme") ?? 1) != 0;
                }
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>Windows' "Transparency effects" switch; off means an opaque surface.</summary>
        public static bool TransparencyEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    return Convert.ToInt32(key?.GetValue("EnableTransparency") ?? 1) != 0;
                }
            }
            catch (Exception)
            {
                return true;
            }
        }

        public static Theme Create(bool light)
        {
            if (light)
            {
                // Aetherware Studio · Air
                return new Theme
                {
                    Light = true,
                    Text = C(0xFF36414B),
                    TextSecondary = C(0xFF5A6875),
                    TextTertiary = C(0xFF768593),
                    Edge = C(0xFF98ACB9),
                    Divider = C(0xFFCFD9E1),
                    Hover = C(0x1FD6F5FA),
                    Pressed = C(0x38B9E6F0),
                    TitleSeam = C(0xFFAAB8C4),
                    TitleHighlight = C(0xE0FFFFFF),
                    HoverBorder = C(0xFF4CA2B4),
                    FocusBorder = C(0xFF1692A8),
                    ControlFill = C(0xFFEFF4F8),
                    ControlHover = C(0xFFE3F3F8),
                    ControlPressed = C(0xFFC5E7EF),
                    ControlStroke = C(0xFF9BAEBB),
                    ControlStrokeBottom = C(0xFF8397A6),
                    StrongStroke = C(0xFF7D8F9E),
                    StrongFill = C(0xFF6E808F),
                    OnAccent = C(0xFFFFFFFF),
                    Track = C(0xFFCBD8E2),
                    Cyan = C(0xFF38C4D8),
                    // Deep cyan (#0E7C90) for interactive small text on pale metal (4.8:1).
                    Accent = C(0xFF0E7C90),
                    Caution = C(0xFFDC8E12),
                    Critical = C(0xFFDC3858),
                    CautionText = C(0xFF965800),
                    CriticalText = C(0xFFB52240),
                    LcdText = C(0xFF0D6B7C),
                    LcdCritText = C(0xFFA31F3C),
                    LcdWellEdge = C(0xFFA7C1CE),
                    LedOff = C(0xFFB9CAD6),
                    PaceTick = C(0xFF3F4B56),
                    Shadow = C(0xFF1A2836),
                    ShadowOpacity = 0.18,
                    Fallback = C(0xFFECF2F7),
                    Luminosity = C(0xFFEEF4F8),
                    Tint = C(0xFFF3F8FB),
                    LuminosityOpacity = 0.91,
                    TintOpacity = 0.34,
                    Grain = 0.008,

                    Faceplate = Grad(
                        (C(0xEEFAFDFE), 0.0),
                        (C(0xEAEEF4F9), 0.38),
                        (C(0xEEDFE8EF), 1.0)),
                    TitleBar = Grad(
                        (C(0xFFFBFDFF), 0.0),
                        (C(0xFFEDF4F9), 0.38),
                        (C(0xFFD9E5EF), 0.70),
                        (C(0xFFCDDBE7), 1.0)),
                    RaisedRim = Grad(
                        (C(0xFFFFFFFF), 0.0),
                        (C(0xB4FFFFFF), 0.35),
                        (C(0x367F94A4), 1.0)),
                    RecessRim = Grad(
                        (C(0xFF8BA1B1), 0.0),
                        (C(0xFFB7C9D5), 0.48),
                        (C(0xFFF9FCFE), 1.0)),
                    BayFill = Grad(
                        (C(0xFFE2EBF2), 0.0),
                        (C(0xFFF6FAFD), 0.14),
                        (C(0xFFECF2F7), 1.0)),
                    SubWellFill = Grad(
                        (C(0xFFDCE6EE), 0.0),
                        (C(0xFFEDF3F8), 0.22),
                        (C(0xFFE6EEF4), 1.0)),
                    MetalFace = Grad(
                        (C(0xFFFDFEFF), 0.0),
                        (C(0xFFEEF4F9), 0.38),
                        (C(0xFFD6E2EB), 0.74),
                        (C(0xFFE9F0F5), 1.0)),
                    MetalHover = Grad(
                        (C(0xFFFFFFFF), 0.0),
                        (C(0xFFE6F6FA), 0.42),
                        (C(0xFFCDE8F0), 0.76),
                        (C(0xFFE0F3F8), 1.0)),
                    MetalPressed = Grad(
                        (C(0xFFBBDCE5), 0.0),
                        (C(0xFFCCEAF2), 0.35),
                        (C(0xFFDDF3F8), 1.0)),
                    LcdGlass = Grad(
                        (C(0xFFB0DCE7), 0.0),
                        (C(0xFFD9F6FA), 0.20),
                        (C(0xFFC3EAF1), 0.72),
                        (C(0xFFE1F8FA), 1.0)),
                    LcdCritGlass = Grad(
                        (C(0xFFF2C6D2), 0.0),
                        (C(0xFFFCE6EC), 0.22),
                        (C(0xFFF7D7E0), 0.74),
                        (C(0xFFFDEFF3), 1.0)),
                    LcdCalmGlass = Grad(
                        (C(0xFFD6E2EA), 0.0),
                        (C(0xFFEEF4F8), 0.25),
                        (C(0xFFE3ECF2), 1.0)),
                    LcdScan = ScanBrush(C(0x428DC6D2)),
                    MeterWell = Grad(
                        (C(0xFFC6D6E1), 0.0),
                        (C(0xFFD5E3EC), 0.35),
                        (C(0xFFDEEAF1), 1.0)),
                };
            }

            // Aetherware Studio · Dusk
            return new Theme
            {
                Light = false,
                Text = C(0xFFE2EAF0),
                TextSecondary = C(0xFFB0BCC7),
                TextTertiary = C(0xFF8392A0),
                Edge = C(0xFF52616E),
                Divider = C(0xFF33404B),
                Hover = C(0x2238C4D8),
                Pressed = C(0x3638C4D8),
                TitleSeam = C(0xFF1B2229),
                TitleHighlight = C(0x22FFFFFF),
                HoverBorder = C(0xFF4CC7DA),
                FocusBorder = C(0xFF6FD6E6),
                ControlFill = C(0xFF333E49),
                ControlHover = C(0xFF3B4956),
                ControlPressed = C(0xFF233740),
                ControlStroke = C(0xFF596876),
                ControlStrokeBottom = C(0xFF43505C),
                StrongStroke = C(0xFF7F8E9C),
                StrongFill = C(0xFF93A2B0),
                OnAccent = C(0xFF0E181E),
                Track = C(0xFF1D262E),
                Cyan = C(0xFF40E8F6),
                Accent = C(0xFF5AD4E6),
                Caution = C(0xFFF4BC38),
                Critical = C(0xFFFF6B86),
                CautionText = C(0xFFF7CE5B),
                CriticalText = C(0xFFFF8DA1),
                LcdText = C(0xFF82EAFA),
                LcdCritText = C(0xFFFF9EB0),
                LcdWellEdge = C(0xFF163840),
                LedOff = C(0xFF21353C),
                PaceTick = C(0xFFDDE7EF),
                Shadow = C(0xFF000000),
                ShadowOpacity = 0.36,
                Fallback = C(0xFF232B33),
                Luminosity = C(0xFF263039),
                Tint = C(0xFF29343E),
                LuminosityOpacity = 0.92,
                TintOpacity = 0.38,
                Grain = 0.009,

                Faceplate = Grad(
                    (C(0xEC313C47), 0.0),
                    (C(0xEA28323B), 0.42),
                    (C(0xEE212931), 1.0)),
                TitleBar = Grad(
                    (C(0xFF3D4956), 0.0),
                    (C(0xFF343F4A), 0.45),
                    (C(0xFF2B353E), 1.0)),
                RaisedRim = Grad(
                    (C(0x36FFFFFF), 0.0),
                    (C(0x12FFFFFF), 0.38),
                    (C(0x42000000), 1.0)),
                RecessRim = Grad(
                    (C(0xFF12181E), 0.0),
                    (C(0xFF2A3540), 0.50),
                    (C(0xFF435260), 1.0)),
                BayFill = Grad(
                    (C(0xFF1D242B), 0.0),
                    (C(0xFF232C35), 0.16),
                    (C(0xFF202830), 1.0)),
                SubWellFill = Grad(
                    (C(0xFF192026), 0.0),
                    (C(0xFF1E262E), 0.25),
                    (C(0xFF1B232A), 1.0)),
                MetalFace = Grad(
                    (C(0xFF3F4C58), 0.0),
                    (C(0xFF36414C), 0.42),
                    (C(0xFF2C3640), 0.76),
                    (C(0xFF323D47), 1.0)),
                MetalHover = Grad(
                    (C(0xFF465764), 0.0),
                    (C(0xFF384B57), 0.45),
                    (C(0xFF2E3F4A), 1.0)),
                MetalPressed = Grad(
                    (C(0xFF1D3139), 0.0),
                    (C(0xFF233B44), 0.45),
                    (C(0xFF29434D), 1.0)),
                LcdGlass = Grad(
                    (C(0xFF122C32), 0.0),
                    (C(0xFF183A41), 0.22),
                    (C(0xFF112C31), 0.74),
                    (C(0xFF15363C), 1.0)),
                LcdCritGlass = Grad(
                    (C(0xFF3B1A24), 0.0),
                    (C(0xFF47202C), 0.24),
                    (C(0xFF361822), 1.0)),
                LcdCalmGlass = Grad(
                    (C(0xFF222B33), 0.0),
                    (C(0xFF27323B), 0.30),
                    (C(0xFF212A32), 1.0)),
                LcdScan = ScanBrush(C(0x3608161A)),
                MeterWell = Grad(
                    (C(0xFF141B21), 0.0),
                    (C(0xFF182128), 0.45),
                    (C(0xFF1B252D), 1.0)),
            };
        }

        /// <summary>A meter's fill: Aetherware cyan while calm, studio amber or signal rose when not.</summary>
        public Color ForState(string state)
        {
            if (state == "full" || state == "high") return Critical;
            if (state == "ahead") return Caution;
            return Cyan;
        }

        /// <summary>Restrained Aetherware pastel inlay per provider or model pool.</summary>
        public Color Inlay(string key)
        {
            var k = (key ?? "").ToLowerInvariant();
            if (k.Contains("claude & gpt") || k.Contains("lilac")) return Light ? C(0xFFA295DC) : C(0xFFB0A4E8);
            if (k.Contains("antigrav") || k.Contains("gemini")) return Cyan;
            if (k.Contains("claude") || k.Contains("anthropic")) return Light ? C(0xFFDD9076) : C(0xFFE79E86);
            if (k.Contains("codex") || k.Contains("openai")) return Light ? C(0xFF73BC97) : C(0xFF82CCA6);
            if (k.Contains("grok")) return Light ? C(0xFF6CB3D6) : C(0xFF7BC0E3);
            if (k.Contains("openrouter")) return Light ? C(0xFFCCB048) : C(0xFFD9BE59);
            return Cyan;
        }

        public static Color WithAlpha(Color color, double alpha) =>
            Color.FromArgb((byte)Math.Round(Math.Max(0, Math.Min(1, alpha)) * 255), color.R, color.G, color.B);

        private static Color C(uint argb) =>
            Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

        private static LinearGradientBrush Grad(params (Color Color, double Offset)[] stops)
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            foreach (var stop in stops)
            {
                brush.GradientStops.Add(new GradientStop(stop.Color, stop.Offset));
            }
            brush.Freeze();
            return brush;
        }

        private static DrawingBrush ScanBrush(Color line)
        {
            var fill = new SolidColorBrush(line);
            fill.Freeze();
            var rect = new RectangleGeometry(new Rect(0, 0, 1, 1));
            rect.Freeze();
            var drawing = new GeometryDrawing(fill, null, rect);
            drawing.Freeze();
            var brush = new DrawingBrush(drawing)
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 1, 3),
                Stretch = Stretch.None,
            };
            brush.Freeze();
            return brush;
        }
    }
}
