use crate::{
    abi::{Item, Snapshot, CHECKABLE, SELECTOR_ENABLED},
    presenter::{px, Placement},
};

const STRIP_WIDTH: i32 = 72;
pub const BANK_TOP: i32 = 77;
pub const BANK_BOTTOM: i32 = 300;
pub const FADER_TOP: i32 = 151;
pub const FADER_BOTTOM: i32 = 239;
pub const ROW_HEIGHT: i32 = 34;
const MENU_ROW: i32 = 23;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Bounds {
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
}

impl Bounds {
    pub const fn new(left: i32, top: i32, right: i32, bottom: i32) -> Self {
        Self {
            left,
            top,
            right,
            bottom,
        }
    }
    pub fn width(self) -> i32 {
        self.right - self.left
    }
    pub fn height(self) -> i32 {
        self.bottom - self.top
    }
    pub fn contains(self, x: i32, y: i32) -> bool {
        (self.left..self.right).contains(&x) && (self.top..self.bottom).contains(&y)
    }
    pub fn inset(self, amount: i32) -> Self {
        Self::new(
            self.left + amount,
            self.top + amount,
            self.right - amount,
            self.bottom - amount,
        )
    }
    pub fn intersect(self, other: Self) -> Option<Self> {
        let bounds = Self::new(
            self.left.max(other.left),
            self.top.max(other.top),
            self.right.min(other.right),
            self.bottom.min(other.bottom),
        );
        (bounds.width() > 0 && bounds.height() > 0).then_some(bounds)
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum Control {
    Options,
    Output,
    Fader(u32),
    Mute(u32),
    Row(u32),
    Header(u32),
    Choice(u32),
    MenuItem(u32),
    Scroll,
}

impl Control {
    pub fn identity(self) -> (i32, u32) {
        match self {
            Self::Options => (1, 0),
            Self::Output => (2, 0),
            Self::Fader(id) => (3, id),
            Self::Mute(id) => (4, id),
            Self::Row(id) => (5, id),
            Self::Choice(id) => (6, id),
            Self::MenuItem(id) => (7, id),
            Self::Scroll => (8, 0),
            Self::Header(id) => (9, id),
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Menu {
    Output,
    Options,
}

#[derive(Clone)]
pub struct Node {
    pub control: Control,
    pub bounds: Bounds,
    pub label: String,
    pub help: String,
    pub enabled: bool,
    pub value: i32,
    pub checked: bool,
    pub checkable: bool,
}

pub struct Layout {
    pub placement: Placement,
    pub card: Bounds,
    pub bank: Bounds,
    pub viewport: Bounds,
    pub thumb: Option<Bounds>,
    pub rail: Option<Bounds>,
    pub scroll: i32,
    pub max_scroll: i32,
    pub selector: Bounds,
    pub gear: Bounds,
    pub menu: Option<Bounds>,
    pub strips: Vec<(usize, Bounds)>,
    pub rows: bool,
    pub nodes: Vec<Node>,
}

impl Layout {
    pub fn new(
        place: Placement,
        model: &Snapshot,
        rows: bool,
        scroll: i32,
        menu: Option<Menu>,
        menu_scroll: usize,
    ) -> Self {
        let p = |v| px(v, place.dpi);
        let card = Bounds::new(0, 0, place.width, place.height);
        let selector = Bounds::new(
            card.left + p(38),
            card.top + p(40),
            card.right - p(12),
            card.top + p(65),
        );
        let gear = Bounds::new(
            card.right - p(32),
            card.top + p(5),
            card.right - p(10),
            card.top + p(25),
        );
        let bank = Bounds::new(
            card.left + p(7),
            p(if rows { 44 } else { BANK_TOP }),
            card.right - p(7),
            if rows {
                card.bottom - p(26)
            } else {
                (card.bottom - p(8)).min(p(BANK_BOTTOM))
            },
        );
        let master = !rows && model.entries.first().is_some_and(Item::master);
        let viewport = Bounds::new(
            bank.left + p(2) + if master { p(STRIP_WIDTH) } else { 0 },
            bank.top + p(2),
            bank.right - p(2),
            bank.bottom - p(4),
        );
        let count = model.entries.len() - usize::from(master);
        let length = if rows {
            p(count as i32 * ROW_HEIGHT)
        } else {
            p(count as i32 * STRIP_WIDTH)
        };
        let size = if rows {
            viewport.height()
        } else {
            viewport.width()
        };
        let max_scroll = (length - size).max(0);
        let scroll = scroll.clamp(0, max_scroll);
        let rail = (!rows && max_scroll > 0).then(|| {
            Bounds::new(
                viewport.left + p(3),
                card.bottom - p(22),
                viewport.right - p(3),
                card.bottom - p(15),
            )
        });
        let thumb = rail.map(|rail| {
            let width = (rail.width() * size / length).max(p(20)).min(rail.width());
            let left = rail.left + (rail.width() - width) * scroll / max_scroll;
            Bounds::new(left, rail.top, left + width, rail.bottom)
        });
        let mut layout = Self {
            placement: place,
            card,
            bank,
            viewport,
            thumb,
            rail,
            scroll,
            max_scroll,
            selector,
            gear,
            menu: None,
            strips: Vec::new(),
            rows,
            nodes: Vec::new(),
        };
        if rows {
            let mut right = card.right - p(12);
            for item in model.options.iter().rev() {
                let width = p((item.label.chars().count() as i32 * 7 + 16).clamp(54, 106));
                let hit = Bounds::new(right - width, p(7), right, p(30));
                layout.add(
                    Control::Header(item.id),
                    hit,
                    item.label.clone(),
                    item.enabled(),
                    Some(item),
                );
                right = hit.left - p(5);
            }
            layout.nodes.reverse();
        } else if !model.options.is_empty() {
            layout.add(Control::Options, gear, "options".into(), true, None);
        }
        if !model.choices.is_empty() {
            layout.add(
                Control::Output,
                selector,
                "output device".into(),
                model.flags & SELECTOR_ENABLED != 0,
                model.choices.iter().find(|i| i.id == model.selected),
            );
        }
        for (index, item) in model.entries.iter().enumerate() {
            if rows {
                let top = viewport.top + p(index as i32 * ROW_HEIGHT) - scroll;
                let bounds = Bounds::new(viewport.left, top, viewport.right, top + p(33));
                if let Some(hit) = bounds.intersect(viewport) {
                    layout.strips.push((index, bounds));
                    layout.add(
                        Control::Row(item.id),
                        hit,
                        item.label.clone(),
                        item.enabled(),
                        Some(item),
                    );
                }
                continue;
            }
            let left = if master && index == 0 {
                bank.left + p(2)
            } else {
                viewport.left + p((index - usize::from(master)) as i32 * STRIP_WIDTH) - scroll
            };
            let bounds = Bounds::new(left, bank.top + p(2), left + p(STRIP_WIDTH), p(284));
            let clip = layout.strip_clip(index, model);
            if bounds.intersect(clip).is_none() {
                continue;
            }
            layout.strips.push((index, bounds));
            let fader = Bounds::new(left + p(22), p(143), left + p(50), p(245));
            let mute = Bounds::new(left + p(21), p(259), left + p(51), p(279));
            if let Some(hit) = fader.intersect(clip) {
                layout.add(
                    Control::Fader(item.id),
                    hit,
                    format!("{} volume", item.label),
                    item.enabled(),
                    Some(item),
                );
            }
            if let Some(hit) = mute.intersect(clip) {
                layout.add(
                    Control::Mute(item.id),
                    hit,
                    format!("mute {}", item.label),
                    item.enabled(),
                    Some(item),
                );
            }
        }
        if let Some(rail) = rail {
            layout.add(Control::Scroll, rail, "channel scroll".into(), true, None);
            layout.nodes.last_mut().unwrap().value = scroll * 100 / max_scroll;
        }
        if let Some(menu) = menu {
            let menu_bounds = if menu == Menu::Output { selector } else { gear };
            let entries = if menu == Menu::Output {
                &model.choices
            } else {
                &model.options
            };
            let left = if menu == Menu::Output {
                menu_bounds.left
            } else {
                menu_bounds.right - p(167)
            };
            let top = menu_bounds.bottom;
            let visible = ((card.bottom - top - p(6)) / p(MENU_ROW)).max(0) as usize;
            let right = menu_bounds.right;
            let bottom = top + p(MENU_ROW) * visible.min(entries.len()) as i32 + p(4);
            if visible > 0 && !entries.is_empty() {
                layout.menu = Some(Bounds::new(left, top, right, bottom));
                for (index, item) in entries.iter().skip(menu_scroll).take(visible).enumerate() {
                    let y = top + p(2) + index as i32 * p(MENU_ROW);
                    let bounds = Bounds::new(left + p(2), y, right - p(2), y + p(MENU_ROW));
                    let control = if menu == Menu::Output {
                        Control::Choice(item.id)
                    } else {
                        Control::MenuItem(item.id)
                    };
                    let mut data = item.clone();
                    if menu == Menu::Output && item.id == model.selected {
                        data.flags |= crate::abi::CHECKED;
                    }
                    layout.add(
                        control,
                        bounds,
                        item.label.clone(),
                        item.enabled(),
                        Some(&data),
                    );
                }
            }
        }
        layout
    }

    fn add(
        &mut self,
        control: Control,
        bounds: Bounds,
        label: String,
        enabled: bool,
        item: Option<&Item>,
    ) {
        let help = item
            .filter(|item| !item.detail.is_empty())
            .map_or_else(|| label.clone(), |item| item.detail.clone());
        self.nodes.push(Node {
            control,
            bounds,
            label,
            help,
            enabled,
            value: item.map_or(0, |item| item.value),
            checked: item.is_some_and(Item::checked),
            checkable: item.is_some_and(|item| item.flags & CHECKABLE != 0),
        });
    }

    pub fn strip_clip(&self, index: usize, model: &Snapshot) -> Bounds {
        if !self.rows && index == 0 && model.entries[0].master() {
            Bounds::new(
                self.bank.left,
                self.viewport.top,
                self.viewport.left,
                self.viewport.bottom,
            )
        } else {
            self.viewport
        }
    }

    pub fn hit(&self, x: i32, y: i32) -> Option<&Node> {
        self.nodes.iter().rev().find(|node| {
            (self.menu.is_none()
                || matches!(
                    node.control,
                    Control::Choice(_) | Control::MenuItem(_) | Control::Options | Control::Output
                ))
                && node.bounds.contains(x, y)
        })
    }

    pub fn value_at(&self, y: i32) -> i32 {
        let top = px(FADER_TOP, self.placement.dpi);
        let bottom = px(FADER_BOTTOM, self.placement.dpi);
        ((100 * (bottom - y) + (bottom - top) / 2) / (bottom - top)).clamp(0, 100)
    }

    pub fn visible_range(&self, model: &Snapshot) -> (i32, i32) {
        let mut visible = self
            .strips
            .iter()
            .map(|(index, _)| *index)
            .filter(|index| !model.entries[*index].master());
        let Some(first) = visible.next() else {
            return (0, 0);
        };
        let last = visible.next_back().unwrap_or(first);
        (first as i32, (last + 1) as i32)
    }
}
