use crate::{
    abi::{Icon, Snapshot},
    layout::{Bounds, Control, Layout, FADER_BOTTOM, FADER_TOP},
    presenter::{px, rect, surface_draw, Presenter},
};
use std::collections::HashMap;
use windows::{
    core::{w, Interface, Result},
    Win32::{
        Foundation::POINT,
        Graphics::{
            Direct2D::{Common::*, *},
            DirectWrite::*,
            Dxgi::Common::*,
        },
    },
};

const INK: u32 = 0xff48525c;
const MUTED_INK: u32 = 0xff84919c;
const LCD_INK: u32 = 0xff107688;
const EDGE: u32 = 0xff9eb0be;
const DIVIDER: u32 = 0xffcad6df;
const CYAN: u32 = 0xff38c4d8;
const DARK_LED: u32 = 0xff173740;

fn color(bits: u32) -> D2D1_COLOR_F {
    let component = |shift| ((bits >> shift) & 255u32) as f32 / 255.0;
    D2D1_COLOR_F {
        a: component(24),
        r: component(16),
        g: component(8),
        b: component(0),
    }
}

#[derive(Clone, Copy, Hash, PartialEq, Eq)]
enum Align {
    Left,
    Center,
    Right,
}

pub struct Render {
    factory: ID2D1Factory,
    write: IDWriteFactory,
    params: IDWriteRenderingParams2,
    formats: HashMap<(i32, bool, Align), IDWriteTextFormat>,
}

impl Render {
    pub unsafe fn new() -> Result<Self> {
        let factory = D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, None)?;
        let write: IDWriteFactory = DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED)?;
        let extended: IDWriteFactory2 = write.cast()?;
        let params = extended.CreateCustomRenderingParams(
            1.0,
            0.0,
            0.0,
            0.0,
            DWRITE_PIXEL_GEOMETRY_FLAT,
            DWRITE_RENDERING_MODE_ALIASED,
            DWRITE_GRID_FIT_MODE_ENABLED,
        )?;
        Ok(Self {
            factory,
            write,
            params,
            formats: HashMap::new(),
        })
    }

    pub unsafe fn face(
        &mut self,
        presenter: &Presenter,
        layout: &Layout,
        model: &Snapshot,
        icons: &[Option<Icon>; 3],
        focus: Option<Control>,
        high_contrast: bool,
    ) -> Result<()> {
        let factory = self.factory.clone();
        let params = self.params.clone();
        surface_draw(&presenter.face, &factory, |target, origin| {
            target.SetAntialiasMode(D2D1_ANTIALIAS_MODE_ALIASED);
            target.SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_ALIASED);
            target.SetTextRenderingParams(&params);
            let mut canvas = Canvas::new(target, origin, layout.placement.dpi, self, high_contrast);
            canvas.face(layout, model, icons, focus)
        })
    }

    pub unsafe fn overlay(
        &mut self,
        presenter: &Presenter,
        layout: &Layout,
        model: &Snapshot,
        focus: Option<Control>,
        tip: Option<(&str, i32, i32)>,
        high_contrast: bool,
    ) -> Result<()> {
        let factory = self.factory.clone();
        let params = self.params.clone();
        surface_draw(&presenter.meters, &factory, |target, origin| {
            target.SetAntialiasMode(D2D1_ANTIALIAS_MODE_ALIASED);
            target.SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_ALIASED);
            target.SetTextRenderingParams(&params);
            let mut canvas = Canvas::new(target, origin, layout.placement.dpi, self, high_contrast);
            canvas.overlay(layout, model, focus, tip)
        })
    }

    unsafe fn format(&mut self, size: i32, bold: bool, align: Align) -> Result<&IDWriteTextFormat> {
        use std::collections::hash_map::Entry;
        Ok(match self.formats.entry((size, bold, align)) {
            Entry::Occupied(entry) => entry.into_mut(),
            Entry::Vacant(entry) => {
                let weight = if bold {
                    DWRITE_FONT_WEIGHT_BOLD
                } else {
                    DWRITE_FONT_WEIGHT_NORMAL
                };
                let format = self.write.CreateTextFormat(
                    w!("Tahoma"),
                    None,
                    weight,
                    DWRITE_FONT_STYLE_NORMAL,
                    DWRITE_FONT_STRETCH_NORMAL,
                    size as f32,
                    w!("en-US"),
                )?;
                format.SetTextAlignment(match align {
                    Align::Left => DWRITE_TEXT_ALIGNMENT_LEADING,
                    Align::Center => DWRITE_TEXT_ALIGNMENT_CENTER,
                    Align::Right => DWRITE_TEXT_ALIGNMENT_TRAILING,
                })?;
                format.SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP)?;
                let ellipsis = self.write.CreateEllipsisTrimmingSign(&format)?;
                format.SetTrimming(
                    &DWRITE_TRIMMING {
                        granularity: DWRITE_TRIMMING_GRANULARITY_CHARACTER,
                        delimiter: 0,
                        delimiterCount: 0,
                    },
                    &ellipsis,
                )?;
                entry.insert(format)
            }
        })
    }
}

struct Canvas<'a> {
    target: &'a ID2D1RenderTarget,
    origin: POINT,
    dpi: u32,
    renderer: &'a mut Render,
    brushes: HashMap<u32, ID2D1SolidColorBrush>,
    high_contrast: bool,
}

impl<'a> Canvas<'a> {
    fn new(
        target: &'a ID2D1RenderTarget,
        origin: POINT,
        dpi: u32,
        renderer: &'a mut Render,
        high_contrast: bool,
    ) -> Self {
        Self {
            target,
            origin,
            dpi,
            renderer,
            brushes: HashMap::new(),
            high_contrast,
        }
    }
    fn p(&self, value: i32) -> i32 {
        px(value, self.dpi)
    }
    fn bounds(&self, bounds: Bounds) -> D2D_RECT_F {
        rect(
            bounds.left + self.origin.x,
            bounds.top + self.origin.y,
            bounds.right + self.origin.x,
            bounds.bottom + self.origin.y,
        )
    }

    fn palette(&self, value: u32) -> u32 {
        if !self.high_contrast {
            return value;
        }
        match value {
            INK | MUTED_INK | LCD_INK | EDGE | CYAN | 0xff34434e | 0xff576a78 | 0xffe9f3fa
            | 0xffa6bccb => 0xffffffff,
            _ => 0xff000000,
        }
    }

    unsafe fn brush(&mut self, value: u32) -> Result<ID2D1SolidColorBrush> {
        let value = self.palette(value);
        if let Some(brush) = self.brushes.get(&value) {
            return Ok(brush.clone());
        }
        let brush = self.target.CreateSolidColorBrush(&color(value), None)?;
        self.brushes.insert(value, brush.clone());
        Ok(brush)
    }

    unsafe fn fill(&mut self, bounds: Bounds, radius: i32, start: u32, end: u32) -> Result<()> {
        self.gradient(bounds, radius, &[(0.0, start), (1.0, end)])
    }

    unsafe fn gradient(
        &mut self,
        bounds: Bounds,
        radius: i32,
        values: &[(f32, u32)],
    ) -> Result<()> {
        if bounds.width() <= 0 || bounds.height() <= 0 {
            return Ok(());
        }
        let area = self.bounds(bounds);
        let solid;
        let gradient;
        let brush: &ID2D1Brush = if values[0].1 == values[values.len() - 1].1 && values.len() == 2
            || self.high_contrast
        {
            solid = self.brush(values[0].1)?;
            &solid
        } else {
            let stops: Vec<_> = values
                .iter()
                .map(|&(position, value)| D2D1_GRADIENT_STOP {
                    position,
                    color: color(value),
                })
                .collect();
            let stops = self.target.CreateGradientStopCollection(
                &stops,
                D2D1_GAMMA_2_2,
                D2D1_EXTEND_MODE_CLAMP,
            )?;
            let mut line = D2D1_LINEAR_GRADIENT_BRUSH_PROPERTIES::default();
            line.startPoint.Y = area.top;
            line.endPoint.Y = area.bottom;
            gradient = self.target.CreateLinearGradientBrush(&line, None, &stops)?;
            &gradient
        };
        if radius == 0 {
            self.target.FillRectangle(&area, brush);
        } else {
            let radius = self.p(radius) as f32;
            self.target.FillRoundedRectangle(
                &D2D1_ROUNDED_RECT {
                    rect: area,
                    radiusX: radius,
                    radiusY: radius,
                },
                brush,
            );
        }
        Ok(())
    }

    unsafe fn solid(&mut self, bounds: Bounds, radius: i32, color: u32) -> Result<()> {
        self.fill(bounds, radius, color, color)
    }

    unsafe fn bevel(
        &mut self,
        bounds: Bounds,
        radius: i32,
        raised: bool,
        top: u32,
        bottom: u32,
    ) -> Result<()> {
        self.solid(bounds, radius, EDGE)?;
        let inside = bounds.inset(self.p(1));
        let (light, shade) = if raised {
            (0xfffcfeff, 0xffc6d5df)
        } else {
            (0xffadc1cf, 0xfff5f9fb)
        };
        self.fill(inside, (radius - 1).max(0), light, shade)?;
        self.fill(inside.inset(self.p(1)), (radius - 2).max(0), top, bottom)
    }

    unsafe fn text(
        &mut self,
        bounds: Bounds,
        label: &str,
        size: i32,
        bold: bool,
        align: Align,
        color: u32,
    ) -> Result<()> {
        if label.is_empty() || bounds.width() <= 0 {
            return Ok(());
        }
        let brush = self.brush(color)?;
        let area = self.bounds(bounds);
        let size = self.p(size);
        let format = self.renderer.format(size, bold, align)?;
        let content: Vec<u16> = label.encode_utf16().collect();
        self.target.DrawText(
            &content,
            format,
            &area,
            &brush,
            D2D1_DRAW_TEXT_OPTIONS_CLIP,
            DWRITE_MEASURING_MODE_GDI_CLASSIC,
        );
        Ok(())
    }

    unsafe fn icon(&mut self, icon: Option<&Icon>, area: Bounds) -> Result<()> {
        let Some(icon) = icon else {
            return Ok(());
        };
        let properties = D2D1_BITMAP_PROPERTIES {
            pixelFormat: D2D1_PIXEL_FORMAT {
                format: DXGI_FORMAT_B8G8R8A8_UNORM,
                alphaMode: D2D1_ALPHA_MODE_PREMULTIPLIED,
            },
            dpiX: 96.0,
            dpiY: 96.0,
        };
        let bitmap = self.target.CreateBitmap(
            D2D_SIZE_U {
                width: icon.width,
                height: icon.height,
            },
            Some(icon.pixels.as_ptr().cast()),
            icon.width * 4,
            &properties,
        )?;
        self.target.DrawBitmap(
            &bitmap,
            Some(&self.bounds(area)),
            1.0,
            D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR,
            None,
        );
        Ok(())
    }

    unsafe fn face(
        &mut self,
        layout: &Layout,
        model: &Snapshot,
        icons: &[Option<Icon>; 3],
        focus: Option<Control>,
    ) -> Result<()> {
        let dpi = self.dpi;
        let p = |value| px(value, dpi);
        let card = layout.card;
        if layout.rows {
            self.usage(layout, model)?;
            return self.focus(layout, focus);
        }
        self.solid(card, 8, EDGE)?;
        let rim = card.inset(p(1));
        self.fill(rim, 7, 0xffffffff, 0xffc5d3de)?;
        self.gradient(
            card.inset(p(2)),
            6,
            &[(0.0, 0xfff8fcff), (0.35, 0xffedf3f8), (1.0, 0xffdfe8ef)],
        )?;
        let title = Bounds::new(
            card.left + p(2),
            card.top + p(2),
            card.right - p(2),
            card.top + p(31),
        );
        let title_stops = [
            (0.0, 0xfffbfdff),
            (0.38, 0xffedf4f9),
            (0.68, 0xffd9e5ef),
            (1.0, 0xffcbdbe7),
        ];
        self.gradient(title, 6, &title_stops)?;
        let lower_title = Bounds::new(title.left, title.top + p(6), title.right, title.bottom);
        self.target
            .PushAxisAlignedClip(&self.bounds(lower_title), D2D1_ANTIALIAS_MODE_ALIASED);
        let fill = self.gradient(title, 0, &title_stops);
        self.target.PopAxisAlignedClip();
        fill?;
        self.solid(
            Bounds::new(title.left, title.bottom, title.right, title.bottom + p(1)),
            0,
            DIVIDER,
        )?;
        self.icon(
            icons[0].as_ref(),
            Bounds::new(
                card.left + p(10),
                card.top + p(5),
                card.left + p(30),
                card.top + p(25),
            ),
        )?;
        self.text(
            Bounds::new(
                card.left + p(37),
                card.top + p(8),
                layout.gear.left - p(4),
                title.bottom,
            ),
            &model.title,
            12,
            true,
            Align::Left,
            INK,
        )?;
        if !model.options.is_empty() {
            let gear = layout.gear;
            self.bevel(gear, 5, true, 0xfff9fcfd, 0xffdbe5ec)?;
            self.icon(
                icons[1].as_ref(),
                Bounds::new(
                    gear.left + p(4),
                    gear.top + p(3),
                    gear.left + p(18),
                    gear.top + p(17),
                ),
            )?;
            if icons[1].is_none() {
                self.text(gear, "⚙", 14, false, Align::Center, INK)?;
            }
        }
        let select = layout.selector;
        if !model.choices.is_empty() {
            self.icon(
                icons[2].as_ref(),
                Bounds::new(
                    card.left + p(12),
                    select.top + p(3),
                    card.left + p(30),
                    select.top + p(21),
                ),
            )?;
            self.bevel(select, 6, true, 0xfff7fbfd, 0xffd5e2ea)?;
            let selected = model
                .choices
                .iter()
                .find(|entry| entry.id == model.selected);
            if let Some(selected) = selected {
                self.text(
                    Bounds::new(
                        select.left + p(7),
                        select.top + p(4),
                        select.right - p(22),
                        select.bottom,
                    ),
                    &selected.label,
                    11,
                    false,
                    Align::Left,
                    INK,
                )?;
            }
            let arrow = select.right - p(22);
            self.solid(
                Bounds::new(
                    arrow,
                    select.top + p(2),
                    select.right - p(2),
                    select.bottom - p(2),
                ),
                3,
                0x0f3b647b,
            )?;
            self.solid(
                Bounds::new(arrow, select.top + p(2), arrow + p(1), select.bottom - p(2)),
                0,
                0x2793a7b7,
            )?;
            let x = select.right - p(14);
            let y = select.top + p(11);
            for (dx, dy) in [(0, 0), (1, 1), (2, 2), (3, 3), (4, 2), (5, 1), (6, 0)] {
                self.solid(
                    Bounds::new(x + p(dx), y + p(dy), x + p(dx + 1), y + p(dy + 1)),
                    0,
                    0xff5b6772,
                )?;
            }
        }
        self.fill(layout.bank, 8, 0xff8ba1b1, 0xfff8fcfe)?;
        self.gradient(
            layout.bank.inset(p(1)),
            7,
            &[(0.0, 0xffe3ebf2), (0.18, 0xfff6f9fc), (1.0, 0xffeaf0f5)],
        )?;
        for &(index, bounds) in &layout.strips {
            let item = &model.entries[index];
            let clip = layout.strip_clip(index, model);
            self.target
                .PushAxisAlignedClip(&self.bounds(clip), D2D1_ANTIALIAS_MODE_ALIASED);
            let painted = self.strip(bounds, item);
            self.target.PopAxisAlignedClip();
            painted?;
        }
        if let (Some(rail), Some(thumb)) = (layout.rail, layout.thumb) {
            self.fill(
                Bounds::new(rail.left, rail.top + p(1), rail.right, rail.bottom - p(1)),
                3,
                0xffb3c4d0,
                0xffecf2f6,
            )?;
            self.bevel(thumb, 3, true, 0xfff5f9fb, 0xffdce7ed)?;
        }
        if !model.status.is_empty() {
            let top = if model.entries.len() <= 1 {
                layout.bank.top + p(76)
            } else {
                card.bottom - p(17)
            };
            let left = if model.entries.len() <= 1 {
                layout.viewport.left + p(18)
            } else {
                card.left + p(12)
            };
            self.text(
                Bounds::new(left, top, card.right - p(10), card.bottom),
                &model.status,
                11,
                false,
                Align::Left,
                MUTED_INK,
            )?;
        }
        self.focus(layout, focus)
    }

    unsafe fn focus(&mut self, layout: &Layout, focus: Option<Control>) -> Result<()> {
        let p = |value| px(value, layout.placement.dpi);
        if let Some(node) = layout.nodes.iter().find(|node| Some(node.control) == focus) {
            if !matches!(node.control, Control::Choice(_) | Control::MenuItem(_)) {
                let b = node.bounds;
                let line = p(1);
                self.solid(
                    Bounds::new(b.left, b.top, b.right, b.top + line),
                    0,
                    LCD_INK,
                )?;
                self.solid(
                    Bounds::new(b.left, b.bottom - line, b.right, b.bottom),
                    0,
                    LCD_INK,
                )?;
                self.solid(
                    Bounds::new(b.left, b.top, b.left + line, b.bottom),
                    0,
                    LCD_INK,
                )?;
                self.solid(
                    Bounds::new(b.right - line, b.top, b.right, b.bottom),
                    0,
                    LCD_INK,
                )?;
            }
        }
        Ok(())
    }

    unsafe fn strip(&mut self, bounds: Bounds, item: &crate::abi::Item) -> Result<()> {
        let dpi = self.dpi;
        let p = |value| px(value, dpi);
        let x = bounds.left;
        let b = |l, t, r, b| Bounds::new(x + p(l), p(t), x + p(r), p(b));
        if item.master() {
            self.gradient(
                bounds,
                6,
                &[(0.0, 0xffcaedf4), (0.22, 0xffe7f6f9), (1.0, 0xffd9e8ef)],
            )?;
        }
        self.solid(b(71, 102, 72, 275), 0, DIVIDER)?;
        self.solid(
            if item.master() {
                b(22, 84, 50, 87)
            } else {
                b(26, 84, 46, 87)
            },
            2,
            item.color | 0xff000000,
        )?;
        self.text(b(3, 90, 69, 109), &item.label, 11, true, Align::Center, INK)?;
        let lcd = b(10, 109, 62, 134);
        self.fill(lcd, 6, 0xff8ba1b1, 0xfff8fcfe)?;
        self.solid(lcd.inset(p(1)), 5, 0xffaec7d3)?;
        self.gradient(
            lcd.inset(p(2)),
            4,
            &[
                (0.0, 0xffaddae5),
                (0.19, 0xffd9f6fa),
                (0.72, 0xffc3eaf1),
                (1.0, 0xffe1f8fa),
            ],
        )?;
        for y in (112..131).step_by(3) {
            self.solid(b(13, y, 59, y + 1), 0, 0x9ec4ecf2)?;
        }
        self.text(
            b(11, 111, 61, 133),
            &item.value.to_string(),
            16,
            false,
            Align::Center,
            LCD_INK,
        )?;
        for i in 0..5 {
            let y = 143 + 23 * i;
            self.text(
                b(5, y, 21, y + 12),
                &(100 - 25 * i).to_string(),
                8,
                false,
                Align::Right,
                MUTED_INK,
            )?;
        }
        self.bevel(b(33, 149, 39, 239), 3, false, 0xffa9becd, 0xffafc6d2)?;
        let top = FADER_TOP + (FADER_BOTTOM - FADER_TOP) * (100 - item.value) / 100;
        self.bevel(b(23, top - 7, 49, top + 7), 5, true, 0xfff7fafc, 0xffc8d8e1)?;
        self.solid(b(29, top, 43, top + 1), 0, 0xff7892a5)?;
        self.bevel(b(54, 145, 66, 243), 4, false, 0xffcddde7, 0xffd4e1e8)?;
        for i in 0..30 {
            let y = p(241) - ((i + 1) * p(94) / 30);
            self.solid(Bounds::new(x + p(56), y, x + p(64), y + p(2)), 0, DARK_LED)?;
        }
        let muted = item.checked();
        let (top, bottom) = if muted {
            (0xffd8f6fb, 0xffb0dfe9)
        } else {
            (0xfff8fbfd, 0xffd9e5ec)
        };
        self.bevel(b(21, 259, 51, 279), 5, true, top, bottom)?;
        self.text(
            b(21, 261, 51, 279),
            if muted { "×" } else { "m" },
            11,
            false,
            Align::Center,
            INK,
        )
    }

    unsafe fn usage(&mut self, layout: &Layout, model: &Snapshot) -> Result<()> {
        let p = |value| px(value, layout.placement.dpi);
        let dark = model.flags & crate::abi::DARK != 0;
        let (ink, muted, rule, top, bottom, bay) = if dark {
            (
                0xffe9f3fa, 0xffa6bccb, 0xff50616d, 0xff364957, 0xff24343f, 0xff243440,
            )
        } else {
            (
                0xff34434e, 0xff576a78, 0xffcad6df, 0xfff8fcff, 0xffdfe8ef, 0xffeef4f8,
            )
        };
        let card = layout.card;
        self.solid(card, 8, EDGE)?;
        self.fill(card.inset(p(1)), 7, top, bottom)?;
        let title = Bounds::new(p(2), p(2), card.right - p(2), p(37));
        self.fill(title, 6, top, bottom)?;
        self.solid(Bounds::new(p(3), p(36), card.right - p(3), p(37)), 0, rule)?;
        self.solid(Bounds::new(p(11), p(11), p(15), p(26)), 2, CYAN)?;
        self.text(
            Bounds::new(p(22), p(10), p(112), p(29)),
            &model.title,
            14,
            true,
            Align::Left,
            ink,
        )?;
        for node in layout
            .nodes
            .iter()
            .filter(|node| matches!(node.control, Control::Header(_)))
        {
            self.solid(node.bounds, 5, EDGE)?;
            self.fill(node.bounds.inset(p(1)), 4, top, bottom)?;
            self.text(
                Bounds::new(
                    node.bounds.left,
                    node.bounds.top + p(4),
                    node.bounds.right,
                    node.bounds.bottom,
                ),
                &node.label,
                11,
                true,
                Align::Center,
                ink,
            )?;
        }
        self.solid(layout.bank, 7, rule)?;
        self.solid(layout.bank.inset(p(1)), 6, bay)?;
        self.target
            .PushAxisAlignedClip(&self.bounds(layout.viewport), D2D1_ANTIALIAS_MODE_ALIASED);
        let rows: Result<()> = (|| {
            for &(index, bounds) in &layout.strips {
                let row = &model.entries[index];
                self.usage_row(bounds, row, ink, muted, rule)?;
            }
            Ok(())
        })();
        self.target.PopAxisAlignedClip();
        rows?;
        self.text(
            Bounds::new(
                p(12),
                card.bottom - p(20),
                card.right - p(12),
                card.bottom - p(4),
            ),
            &model.status,
            10,
            false,
            Align::Left,
            muted,
        )?;
        if layout.max_scroll > 0 {
            let track = layout.viewport.height();
            let height = (track * track / (track + layout.max_scroll)).max(p(16));
            let y = layout.viewport.top + (track - height) * layout.scroll / layout.max_scroll;
            self.solid(
                Bounds::new(card.right - p(8), y, card.right - p(5), y + height),
                2,
                rule,
            )?;
        }
        Ok(())
    }

    unsafe fn usage_row(
        &mut self,
        bounds: Bounds,
        item: &crate::abi::Item,
        ink: u32,
        muted: u32,
        rule: u32,
    ) -> Result<()> {
        let dpi = self.dpi;
        let p = |value| px(value, dpi);
        let b = |l, t, r, b| Bounds::new(l, bounds.top + p(t), r, bounds.top + p(b));
        let left = bounds.left;
        let right = bounds.right - p(7);
        let section = item.flags & crate::abi::SECTION != 0;
        let secondary = item.flags & crate::abi::SECONDARY != 0;
        let meter = item.flags & crate::abi::METER != 0;
        let label_x = left + p(if secondary { 24 } else { 13 });
        let label_right = if item.value_text.is_empty() {
            right
        } else {
            right - p(106)
        };
        let detail_right = if item.right_detail.is_empty() {
            right
        } else {
            right - p(85)
        };
        if item.color != 0 {
            let accent = if section {
                b(left + p(4), 14, left + p(11), 17)
            } else {
                b(label_x - p(8), 7, label_x - p(5), 24)
            };
            self.solid(accent, 2, item.color | 0xff000000)?;
        }
        let single = section || (item.detail.is_empty() && item.right_detail.is_empty() && !meter);
        let top = if single { 9 } else { 2 };
        self.text(
            b(label_x, top, label_right, top + 17),
            &item.label,
            if secondary { 11 } else { 12 },
            !secondary,
            Align::Left,
            ink,
        )?;
        self.text(
            b(label_right, top, right, top + 17),
            &item.value_text,
            11,
            false,
            Align::Right,
            ink,
        )?;
        self.text(
            b(
                if meter { label_x + p(110) } else { label_x },
                17,
                detail_right,
                33,
            ),
            &item.detail,
            10,
            false,
            Align::Left,
            muted,
        )?;
        self.text(
            b(detail_right, 17, right, 33),
            &item.right_detail,
            10,
            true,
            Align::Right,
            muted,
        )?;
        self.solid(b(left + p(4), 33, right, 34), 0, rule)
    }

    unsafe fn overlay(
        &mut self,
        layout: &Layout,
        model: &Snapshot,
        focus: Option<Control>,
        tip: Option<(&str, i32, i32)>,
    ) -> Result<()> {
        let dpi = self.dpi;
        let p = |value| px(value, dpi);
        for &(index, bounds) in &layout.strips {
            let item = &model.entries[index];
            let clip = layout.strip_clip(index, model);
            self.target
                .PushAxisAlignedClip(&self.bounds(clip), D2D1_ANTIALIAS_MODE_ALIASED);
            let drawn: Result<()> = (|| {
                if layout.rows {
                    if item.flags & crate::abi::METER != 0 {
                        let indent = if item.flags & crate::abi::SECONDARY != 0 {
                            24
                        } else {
                            13
                        };
                        let x = bounds.left + p(indent);
                        let active = item.color | 0xff000000;
                        let inactive = if model.flags & crate::abi::DARK != 0 {
                            0xff526471
                        } else {
                            0xffc4d4de
                        };
                        for i in 0..30 {
                            self.solid(
                                Bounds::new(
                                    x + p(i * 3),
                                    bounds.top + p(20),
                                    x + p(i * 3 + 2),
                                    bounds.top + p(28),
                                ),
                                0,
                                if i < item.level { active } else { inactive },
                            )?;
                        }
                    }
                } else if !item.checked() {
                    for i in 0..item.level {
                        let y = p(241) - ((i + 1) * p(94) / 30);
                        self.solid(
                            Bounds::new(bounds.left + p(56), y, bounds.left + p(64), y + p(2)),
                            0,
                            CYAN,
                        )?;
                    }
                }
                Ok(())
            })();
            self.target.PopAxisAlignedClip();
            drawn?;
        }
        if let Some(menu) = layout.menu {
            self.bevel(menu, 5, true, 0xfffafcfe, 0xffe7eef4)?;
            for node in &layout.nodes {
                if !matches!(node.control, Control::Choice(_) | Control::MenuItem(_)) {
                    continue;
                }
                let b = node.bounds;
                if Some(node.control) == focus || node.checked {
                    self.solid(b, 3, 0xffc6e8f1)?;
                }
                if node.checked {
                    self.text(
                        Bounds::new(b.left + p(4), b.top + p(3), b.left + p(20), b.bottom),
                        "✓",
                        11,
                        false,
                        Align::Left,
                        INK,
                    )?;
                }
                self.text(
                    Bounds::new(b.left + p(23), b.top + p(3), b.right - p(4), b.bottom),
                    &node.label,
                    11,
                    false,
                    Align::Left,
                    if node.enabled { INK } else { MUTED_INK },
                )?;
            }
        }
        if let Some((label, x, y)) = tip {
            let width = (label.encode_utf16().count() as i32 * p(6) + p(13))
                .min(layout.card.width() - p(8));
            let left = x.clamp(layout.card.left + p(4), layout.card.right - width - p(4));
            let top = (y - p(25)).clamp(layout.card.top + p(3), layout.card.bottom - p(22));
            let area = Bounds::new(left, top, left + width, top + p(20));
            self.bevel(area, 3, true, 0xfffefff5, 0xfff1f0da)?;
            self.text(
                Bounds::new(left + p(5), top + p(2), area.right - p(4), area.bottom),
                label,
                10,
                false,
                Align::Left,
                INK,
            )?;
        }
        Ok(())
    }
}
