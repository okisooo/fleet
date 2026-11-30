use crate::{
    abi::{self, Action, ActionCallback, Anchor, Icon, Level, Options, Snapshot},
    accessibility::{self, Access, Request},
    layout::{Control, Layout, Menu},
    presenter::{px, Placement, Presenter, MOTION_MS},
    render::Render,
};
use std::{
    cell::RefCell,
    collections::VecDeque,
    sync::{mpsc, Arc, Mutex},
    thread::{self, JoinHandle},
};
use windows::{
    core::{Result, BOOL},
    Win32::{
        Foundation::*,
        System::Com::*,
        UI::{
            Accessibility::{HCF_HIGHCONTRASTON, HIGHCONTRASTW},
            Controls::WM_MOUSELEAVE,
            HiDpi::*,
            Input::KeyboardAndMouse::*,
            WindowsAndMessaging::*,
        },
    },
};

pub const COMMAND: u32 = WM_APP + 1;
const LAND_TIMER: usize = 1;
const TIP_TIMER: usize = 2;

pub enum Command {
    Anchor(Anchor),
    Height(u32),
    Model(Snapshot),
    Levels(Vec<Level>),
    Icon(usize, Option<Icon>),
    Show,
    Hide,
    Release,
}

type Queue = Arc<Mutex<VecDeque<Command>>>;

pub struct Host {
    hwnd: usize,
    queue: Queue,
    thread: Option<JoinHandle<()>>,
}

#[derive(Clone, Copy)]
struct Config {
    width: u32,
    height: u32,
    rows: bool,
    flags: u32,
    context: usize,
    callback: Option<ActionCallback>,
}

impl Config {
    fn emit(self, kind: u32, id: u32, value: i32, extra: i32) {
        if let Some(callback) = self.callback {
            unsafe {
                callback(
                    self.context,
                    Action {
                        kind,
                        id,
                        value,
                        extra,
                    },
                );
            }
        }
    }
}

impl Host {
    pub fn new(options: &Options) -> std::result::Result<Self, ()> {
        let cfg = Config {
            width: options.width,
            height: options.height,
            rows: options.layout == 1,
            flags: options.flags,
            context: options.context,
            callback: options.action,
        };
        let (ready, initialized) = mpsc::sync_channel(1);
        let queue = Queue::default();
        let owned_queue = Arc::clone(&queue);
        let thread = thread::Builder::new()
            .name("Aether Popup".into())
            .spawn(move || unsafe {
                let old_dpi =
                    SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
                let com = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
                if com.is_ok() {
                    if let Ok(ui) = Ui::new(cfg, owned_queue) {
                        let hwnd = ui.presenter.hwnd().0 as usize;
                        UI.with(|slot| *slot.borrow_mut() = Some(ui));
                        if ready.send(hwnd).is_ok() {
                            let mut msg = MSG::default();
                            while GetMessageW(&mut msg, None, 0, 0).0 > 0 {
                                let _ = TranslateMessage(&msg);
                                DispatchMessageW(&msg);
                            }
                        }
                        UI.with(|slot| {
                            slot.take();
                        });
                    }
                    CoUninitialize();
                }
                if !old_dpi.0.is_null() {
                    SetThreadDpiAwarenessContext(old_dpi);
                }
            })
            .map_err(|_| ())?;
        match initialized.recv() {
            Ok(hwnd) => Ok(Self {
                hwnd,
                queue,
                thread: Some(thread),
            }),
            Err(_) => {
                let _ = thread.join();
                Err(())
            }
        }
    }

    pub fn send(&self, command: Command) -> bool {
        let mut queue = self.queue.lock().unwrap();
        if matches!(
            (&command, queue.back()),
            (Command::Model(_), Some(Command::Model(_)))
                | (Command::Levels(_), Some(Command::Levels(_)))
        ) {
            queue.pop_back();
        }
        if matches!(command, Command::Release) {
            queue.clear();
        }
        queue.push_back(command);
        let hwnd = HWND(self.hwnd as _);
        if unsafe { PostMessageW(Some(hwnd), COMMAND, WPARAM(0), LPARAM(0)) }.is_err() {
            queue.pop_back();
            return false;
        }
        true
    }
}

impl Drop for Host {
    fn drop(&mut self) {
        self.send(Command::Release);
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}

#[derive(Clone, Copy)]
enum Drag {
    Fader(u32),
    Scroll(i32),
}

enum Dismiss {
    Host,
    FocusLoss,
    TrayPress,
    Escape,
}

struct Ui {
    cfg: Config,
    queue: Queue,
    presenter: Presenter,
    paint: Render,
    model: Snapshot,
    icons: [Option<Icon>; 3],
    anchor: Option<Anchor>,
    visible: bool,
    landed: bool,
    scroll: i32,
    visible_range: (i32, i32),
    focus: Option<Control>,
    drag: Option<Drag>,
    menu: Option<Menu>,
    menu_scroll: usize,
    hover: Option<(String, i32, i32)>,
    tip: bool,
    high_contrast: bool,
    access: Arc<Access>,
}

impl Ui {
    unsafe fn new(cfg: Config, queue: Queue) -> Result<Self> {
        let placement = Placement::for_anchor(None, cfg.width, cfg.height)?;
        let presenter = Presenter::new(placement, Some(window_proc))?;
        let access = Arc::new(Access::new(presenter.hwnd()));
        let mut ui = Self {
            cfg,
            queue,
            presenter,
            paint: Render::new()?,
            model: Snapshot::default(),
            icons: Default::default(),
            anchor: None,
            visible: false,
            landed: false,
            scroll: 0,
            visible_range: (-1, -1),
            focus: None,
            drag: None,
            menu: None,
            menu_scroll: 0,
            hover: None,
            tip: false,
            high_contrast: high_contrast(),
            access,
        };
        ui.redraw(true, true)?;
        ui.presenter.prewarm()?;
        Ok(ui)
    }

    fn layout(&self) -> Layout {
        Layout::new(
            self.presenter.placement,
            &self.model,
            self.cfg.rows,
            self.scroll,
            self.menu,
            self.menu_scroll,
        )
    }

    unsafe fn redraw(&mut self, face: bool, overlay: bool) -> Result<()> {
        let layout = self.layout();
        self.scroll = layout.scroll;
        let range = layout.visible_range(&self.model);
        if self.visible && range != self.visible_range {
            self.visible_range = range;
            self.cfg.emit(abi::VIEWPORT, 0, range.0, range.1);
        }
        if face {
            self.paint.face(
                &self.presenter,
                &layout,
                &self.model,
                &self.icons,
                self.focus,
                self.high_contrast,
            )?;
        }
        if overlay {
            let tip = self
                .hover
                .as_ref()
                .filter(|_| self.tip)
                .map(|(name, x, y)| (name.as_str(), *x, *y));
            self.paint.overlay(
                &self.presenter,
                &layout,
                &self.model,
                self.focus,
                tip,
                self.high_contrast,
            )?;
        }
        if face {
            self.access.update(
                &layout,
                &self.model,
                self.focus,
                self.menu,
                self.visible && self.landed,
            );
        }
        if face || overlay {
            self.presenter.commit()?;
        }
        Ok(())
    }

    unsafe fn relocate(&mut self) -> Result<()> {
        let next = Placement::for_anchor(self.anchor, self.cfg.width, self.cfg.height)?;
        if self.presenter.relocate(next)? {
            self.redraw(true, true)?;
            self.presenter.prewarm()?;
            if self.visible {
                self.presenter.show(false, false)?;
            }
        }
        Ok(())
    }

    unsafe fn show(&mut self) -> Result<()> {
        if self.visible {
            let _ = SetForegroundWindow(self.presenter.hwnd());
            return Ok(());
        }
        self.relocate()?;
        let mut animate = BOOL(0);
        let _ = SystemParametersInfoW(
            SPI_GETCLIENTAREAANIMATION,
            0,
            Some((&mut animate as *mut BOOL).cast()),
            SYSTEM_PARAMETERS_INFO_UPDATE_FLAGS(0),
        );
        let motion = animate.as_bool() && self.cfg.flags & abi::REDUCED_MOTION == 0;
        self.visible = true;
        self.landed = !motion;
        self.presenter
            .show(motion, self.cfg.flags & abi::NO_ACTIVATE == 0)?;
        self.visible_range = (-1, -1);
        let layout = self.layout();
        self.access
            .update(&layout, &self.model, self.focus, self.menu, self.landed);
        self.cfg.emit(abi::OPENED, 0, i32::from(motion), 0);
        let range = layout.visible_range(&self.model);
        self.visible_range = range;
        self.cfg.emit(abi::VIEWPORT, 0, range.0, range.1);
        if motion {
            SetTimer(Some(self.presenter.hwnd()), LAND_TIMER, MOTION_MS + 5, None);
        } else {
            self.cfg.emit(abi::LANDED, 0, 0, 0);
        }
        Ok(())
    }

    unsafe fn hide(&mut self, cause: Dismiss) -> Result<()> {
        if !self.visible {
            return Ok(());
        }
        self.visible = false;
        self.landed = false;
        let hwnd = self.presenter.hwnd();
        let _ = KillTimer(Some(hwnd), LAND_TIMER);
        self.clear_tip();
        self.stop_drag();
        self.set_menu(None);
        self.focus = None;
        self.presenter.hide()?;
        self.cfg.emit(
            abi::CLOSED,
            0,
            i32::from(matches!(cause, Dismiss::TrayPress)),
            i32::from(matches!(cause, Dismiss::Escape)),
        );
        self.redraw(true, true)
    }

    fn stop_drag(&mut self) {
        if let Some(drag) = self.drag.take() {
            if let Drag::Fader(id) = drag {
                self.cfg.emit(abi::DRAG, id, 0, 0);
            }
            unsafe {
                let _ = ReleaseCapture();
            }
        }
    }

    fn set_menu(&mut self, menu: Option<Menu>) {
        if self.menu != menu {
            self.menu = menu;
            self.menu_scroll = 0;
            self.cfg.emit(abi::MENU, 0, i32::from(menu.is_some()), 0);
        }
    }

    fn item(&mut self, id: u32) -> Option<&mut abi::Item> {
        self.model
            .entries
            .iter_mut()
            .find(|entry| entry.id == id && entry.enabled())
    }

    fn volume(&mut self, id: u32, value: i32) {
        if let Some(item) = self.item(id) {
            let value = value.clamp(0, 100);
            if item.value != value {
                item.value = value;
                self.cfg.emit(abi::VOLUME, id, value, 0);
            }
        }
    }

    fn invoke(&mut self, control: Control) {
        match control {
            Control::Options => {
                self.set_menu((self.menu != Some(Menu::Options)).then_some(Menu::Options))
            }
            Control::Output => {
                self.set_menu((self.menu != Some(Menu::Output)).then_some(Menu::Output))
            }
            Control::Choice(id) => {
                self.model.selected = id;
                self.set_menu(None);
                self.focus = Some(Control::Output);
                self.cfg.emit(abi::SELECT, id, 0, 0);
            }
            Control::MenuItem(id) => {
                self.set_menu(None);
                self.focus = Some(Control::Options);
                self.cfg.emit(abi::INVOKE, id, 0, 0);
            }
            Control::Row(id) | Control::Header(id) => self.cfg.emit(abi::INVOKE, id, 0, 0),
            Control::Mute(id) => {
                if let Some(item) = self.item(id) {
                    item.flags ^= abi::CHECKED;
                    let checked = item.checked();
                    self.cfg.emit(abi::MUTE, id, i32::from(checked), 0);
                }
            }
            _ => {}
        }
    }

    fn drag_to(&mut self, x: i32, y: i32) {
        let layout = self.layout();
        match self.drag {
            Some(Drag::Fader(id)) => self.volume(id, layout.value_at(y)),
            Some(Drag::Scroll(offset)) => {
                if let (Some(rail), Some(thumb)) = (layout.rail, layout.thumb) {
                    self.scroll = (x - offset - rail.left) * layout.max_scroll
                        / (rail.width() - thumb.width()).max(1);
                }
            }
            None => {}
        }
    }

    fn clear_tip(&mut self) {
        self.hover = None;
        self.tip = false;
        unsafe {
            let _ = KillTimer(Some(self.presenter.hwnd()), TIP_TIMER);
        }
    }

    fn hover(&mut self, x: i32, y: i32) -> bool {
        let layout = self.layout();
        let p = |value| px(value, layout.placement.dpi);
        let name = layout.hit(x, y).map(|node| node.help.clone()).or_else(|| {
            if !self.cfg.rows && (p(96)..p(115)).contains(&y) {
                return layout
                    .strips
                    .iter()
                    .find(|(i, bounds)| {
                        bounds.contains(x, y) && layout.strip_clip(*i, &self.model).contains(x, y)
                    })
                    .map(|(i, _)| self.model.entries[*i].label.clone());
            }
            None
        });
        if self.hover.as_ref().map(|v| &v.0) == name.as_ref() {
            return false;
        }
        let clear = self.tip;
        self.clear_tip();
        if let Some(name) = name {
            self.hover = Some((name, x, y));
            unsafe {
                let hwnd = self.presenter.hwnd();
                SetTimer(Some(hwnd), TIP_TIMER, 650, None);
                let mut track = TRACKMOUSEEVENT {
                    cbSize: size_of::<TRACKMOUSEEVENT>() as u32,
                    dwFlags: TME_LEAVE,
                    hwndTrack: hwnd,
                    dwHoverTime: 0,
                };
                let _ = TrackMouseEvent(&mut track);
            }
        }
        clear
    }

    fn traversal(&self) -> Vec<Control> {
        let layout = self.layout();
        if self.menu.is_some() {
            return layout
                .nodes
                .into_iter()
                .filter(|n| {
                    n.enabled && matches!(n.control, Control::Choice(_) | Control::MenuItem(_))
                })
                .map(|n| n.control)
                .collect();
        }
        let mut controls: Vec<_> = layout
            .nodes
            .iter()
            .filter(|n| {
                n.enabled
                    && matches!(
                        n.control,
                        Control::Options | Control::Output | Control::Header(_)
                    )
            })
            .map(|n| n.control)
            .collect();
        for entry in self.model.entries.iter().filter(|entry| entry.enabled()) {
            if self.cfg.rows {
                controls.push(Control::Row(entry.id));
            } else {
                controls.extend([Control::Fader(entry.id), Control::Mute(entry.id)]);
            }
        }
        controls
    }

    fn ensure_focus_visible(&mut self) {
        let Some(Control::Fader(id) | Control::Mute(id) | Control::Row(id)) = self.focus else {
            return;
        };
        let Some(index) = self
            .model
            .entries
            .iter()
            .position(|entry| entry.id == id && !entry.master())
        else {
            return;
        };
        let layout = self.layout();
        let first = usize::from(
            !self.cfg.rows && self.model.entries.first().is_some_and(abi::Item::master),
        );
        let size = if self.cfg.rows {
            crate::layout::ROW_HEIGHT
        } else {
            72
        };
        let start = px((index - first) as i32 * size, self.presenter.placement.dpi);
        let end = start + px(size, self.presenter.placement.dpi);
        let area = if self.cfg.rows {
            layout.viewport.height()
        } else {
            layout.viewport.width()
        };
        self.scroll = self
            .scroll
            .clamp((end - area).max(0).min(start), start)
            .min(layout.max_scroll);
    }

    fn advance_focus(&mut self, direction: i32) {
        // Menu focus spans the full choice list, adjusting its start as needed.
        if let Some(menu) = self.menu {
            let entries = if menu == Menu::Output {
                &self.model.choices
            } else {
                &self.model.options
            };
            let enabled: Vec<_> = entries
                .iter()
                .enumerate()
                .filter(|(_, item)| item.enabled())
                .collect();
            if enabled.is_empty() {
                return;
            }
            let control = |id| {
                if menu == Menu::Output {
                    Control::Choice(id)
                } else {
                    Control::MenuItem(id)
                }
            };
            let current = enabled
                .iter()
                .position(|(_, item)| Some(control(item.id)) == self.focus)
                .map_or(if direction > 0 { -1 } else { 0 }, |index| index as i32);
            let (index, item) =
                enabled[(current + direction).rem_euclid(enabled.len() as i32) as usize];
            let visible = self.traversal().len().max(1);
            self.menu_scroll = self
                .menu_scroll
                .clamp((index + 1).saturating_sub(visible), index);
            self.focus = Some(control(item.id));
            return;
        }
        let items = self.traversal();
        if items.is_empty() {
            return;
        }
        let current = items
            .iter()
            .position(|control| Some(*control) == self.focus)
            .map_or(if direction > 0 { -1 } else { 0 }, |index| index as i32);
        self.focus = Some(items[(current + direction).rem_euclid(items.len() as i32) as usize]);
        self.ensure_focus_visible();
    }

    unsafe fn key(&mut self, key: VIRTUAL_KEY) -> Result<()> {
        match key {
            VK_ESCAPE if self.menu.is_some() => {
                self.focus = Some(if self.menu == Some(Menu::Output) {
                    Control::Output
                } else {
                    Control::Options
                });
                self.set_menu(None);
            }
            VK_ESCAPE => {
                self.hide(Dismiss::Escape)?;
                return Ok(());
            }
            VK_TAB => {
                let shift = GetKeyState(VK_SHIFT.0.into()) < 0;
                self.set_menu(None);
                self.advance_focus(if shift { -1 } else { 1 });
            }
            VK_SPACE | VK_RETURN => {
                if let Some(focus) = self.focus {
                    let old = self.menu;
                    self.invoke(focus);
                    if self.menu.is_some() && old != self.menu {
                        self.advance_focus(1);
                    }
                }
            }
            VK_UP | VK_DOWN | VK_LEFT | VK_RIGHT | VK_HOME | VK_END | VK_PRIOR | VK_NEXT => {
                let delta = if matches!(key, VK_UP | VK_RIGHT | VK_PRIOR) {
                    1
                } else {
                    -1
                };
                if self.menu.is_some() {
                    self.advance_focus(-delta);
                } else if let Some(Control::Fader(id)) = self.focus {
                    if let Some(item) = self.item(id) {
                        let next = match key {
                            VK_HOME => 0,
                            VK_END => 100,
                            VK_PRIOR | VK_NEXT => item.value + delta * 10,
                            _ => item.value + delta,
                        };
                        self.volume(id, next);
                    }
                } else if self.focus == Some(Control::Output) {
                    self.set_menu(Some(Menu::Output));
                    self.advance_focus(-delta);
                } else {
                    self.advance_focus(-delta);
                }
            }
            _ => return Ok(()),
        }
        self.clear_tip();
        self.redraw(true, true)
    }

    fn tray_press(&self) -> bool {
        let Some(anchor) = self.anchor else {
            return false;
        };
        let mut point = POINT::default();
        (unsafe { GetAsyncKeyState(1) < 0 && GetCursorPos(&mut point).is_ok() })
            && (anchor.left..anchor.right).contains(&point.x)
            && (anchor.top..anchor.bottom).contains(&point.y)
    }

    unsafe fn commands(&mut self) -> Result<()> {
        let commands = std::mem::take(&mut *self.queue.lock().unwrap());
        for item in commands {
            match item {
                Command::Show => self.show()?,
                Command::Hide => self.hide(Dismiss::Host)?,
                Command::Release => {
                    PostQuitMessage(0);
                    break;
                }
                Command::Height(height) => {
                    if self.cfg.height != height {
                        self.cfg.height = height;
                        if !self.visible {
                            self.relocate()?;
                        }
                    }
                }
                Command::Anchor(anchor) => {
                    self.anchor = Some(anchor);
                    self.relocate()?;
                }
                Command::Model(mut model) => {
                    if let Some(Drag::Fader(id)) = self.drag {
                        let old = self.model.entries.iter().find(|item| item.id == id);
                        if let Some(new) = model
                            .entries
                            .iter_mut()
                            .find(|item| item.id == id && item.enabled())
                        {
                            if let Some(old) = old {
                                new.value = old.value;
                            }
                        } else {
                            self.stop_drag();
                        }
                    }
                    let face = !self.model.same_face(&model);
                    let overlay = self.model.entries != model.entries || face;
                    self.model = model;
                    if face && self.menu.is_some() && self.layout().menu.is_none() {
                        self.set_menu(None);
                    }
                    if face || (self.visible && overlay) {
                        self.redraw(face, overlay)?;
                    }
                }
                Command::Levels(levels) if self.visible => {
                    let mut changed = false;
                    for level in levels {
                        if let Some(item) = self
                            .model
                            .entries
                            .iter_mut()
                            .find(|item| item.id == level.id)
                        {
                            let level = level.level.clamp(0, 30);
                            changed |= level != item.level;
                            item.level = level;
                        }
                    }
                    if changed {
                        self.redraw(false, true)?;
                    }
                }
                Command::Levels(_) => {}
                Command::Icon(slot, icon) => {
                    self.icons[slot] = icon;
                    self.redraw(true, false)?;
                }
            }
        }
        Ok(())
    }

    unsafe fn access_requests(&mut self) -> Result<()> {
        for request in self.access.take_requests() {
            if !self.visible || !self.landed {
                continue;
            }
            let control = request.control();
            let lay = self.layout();
            let enabled = lay.nodes.iter().any(|n| n.control == control && n.enabled)
                || matches!(control, Control::Choice(id) if self.model.choices.iter().any(|n| n.id == id && n.enabled()));
            if !enabled {
                continue;
            }
            match request {
                Request::Focus(_) => {
                    self.focus = Some(control);
                    let _ = SetFocus(Some(self.presenter.hwnd()));
                }
                Request::Invoke(_) => self.invoke(control),
                Request::Value(_, value) => match control {
                    Control::Fader(id) => self.volume(id, value),
                    Control::Scroll => self.scroll = lay.max_scroll * value / 100,
                    _ => {}
                },
                Request::Expand(_, expand) => {
                    let menu = if control == Control::Output {
                        Menu::Output
                    } else {
                        Menu::Options
                    };
                    self.set_menu(expand.then_some(menu));
                }
            }
            self.redraw(true, true)?;
        }
        Ok(())
    }

    unsafe fn message(
        &mut self,
        hwnd: HWND,
        msg: u32,
        wp: WPARAM,
        lp: LPARAM,
    ) -> Result<Option<LRESULT>> {
        let (x, y) = (lp.0 as i16 as i32, (lp.0 >> 16) as i16 as i32);
        match msg {
            COMMAND => self.commands()?,
            accessibility::REQUEST => self.access_requests()?,
            WM_ERASEBKGND => return Ok(Some(LRESULT(1))),
            WM_PAINT => {
                let _ = windows::Win32::Graphics::Gdi::ValidateRect(Some(hwnd), None);
            }
            WM_GETOBJECT => return Ok(accessibility::get_object(&self.access, hwnd, wp, lp)),
            WM_CLOSE => self.hide(Dismiss::Host)?,
            WM_ACTIVATE
                if wp.0 as u16 == WA_INACTIVE as u16 && self.cfg.flags & abi::KEEP_OPEN == 0 =>
            {
                // Defer until the activation exchange has completed.
                let _ = PostMessageW(
                    Some(hwnd),
                    WM_APP + 3,
                    WPARAM(usize::from(self.tray_press())),
                    LPARAM(0),
                );
            }
            n if n == WM_APP + 3 => {
                if GetForegroundWindow() != hwnd {
                    self.hide(if wp.0 != 0 {
                        Dismiss::TrayPress
                    } else {
                        Dismiss::FocusLoss
                    })?;
                }
            }
            WM_DISPLAYCHANGE | WM_DPICHANGED | WM_SETTINGCHANGE => {
                self.high_contrast = high_contrast();
                if self.visible {
                    self.relocate()?;
                    self.redraw(true, true)?;
                }
            }
            WM_CAPTURECHANGED | WM_CANCELMODE => self.stop_drag(),
            WM_TIMER if wp.0 == LAND_TIMER => {
                let _ = KillTimer(Some(hwnd), LAND_TIMER);
                self.landed = self.visible;
                self.access.update(
                    &self.layout(),
                    &self.model,
                    self.focus,
                    self.menu,
                    self.landed,
                );
                self.cfg.emit(abi::LANDED, 0, 0, 0);
            }
            WM_TIMER if wp.0 == TIP_TIMER => {
                let _ = KillTimer(Some(hwnd), TIP_TIMER);
                if self.hover.is_some() {
                    self.tip = true;
                    self.redraw(false, true)?;
                }
            }
            WM_MOUSEMOVE if self.landed => {
                if self.drag.is_some() {
                    self.drag_to(x, y);
                    self.redraw(true, true)?;
                } else if self.hover(x, y) {
                    self.redraw(false, true)?;
                }
            }
            WM_MOUSELEAVE => {
                let tip = self.tip;
                self.clear_tip();
                if tip {
                    self.redraw(false, true)?;
                }
            }
            WM_LBUTTONDOWN if self.landed => {
                self.clear_tip();
                let lay = self.layout();
                if let Some(n) = lay.hit(x, y).filter(|node| node.enabled) {
                    self.focus = Some(n.control);
                    match n.control {
                        Control::Fader(id) => {
                            self.drag = Some(Drag::Fader(id));
                            self.cfg.emit(abi::DRAG, id, 1, 0);
                            SetCapture(hwnd);
                            self.drag_to(x, y);
                        }
                        Control::Scroll => {
                            if let Some(thumb) = lay.thumb {
                                let offset = if thumb.contains(x, y) {
                                    x - thumb.left
                                } else {
                                    thumb.width() / 2
                                };
                                self.drag = Some(Drag::Scroll(offset));
                                SetCapture(hwnd);
                                self.drag_to(x, y);
                            }
                        }
                        _ => self.invoke(n.control),
                    }
                } else {
                    self.set_menu(None);
                }
                self.redraw(true, true)?;
            }
            WM_LBUTTONUP => self.stop_drag(),
            WM_MOUSEWHEEL | WM_MOUSEHWHEEL if self.landed => {
                let direction = (wp.0 as u32 >> 16) as i16 as i32;
                let layout = self.layout();
                let place = self.presenter.placement;
                if self.menu.is_some() {
                    self.advance_focus(-direction.signum());
                } else if let Some(Control::Fader(id)) =
                    layout.hit(x - place.x, y - place.y).map(|n| n.control)
                {
                    if let Some(item) = self.item(id) {
                        let value = item.value + direction.signum() * 2;
                        self.volume(id, value);
                    }
                } else {
                    let step = if self.cfg.rows {
                        crate::layout::ROW_HEIGHT
                    } else {
                        72
                    };
                    let sign = if msg == WM_MOUSEHWHEEL { 1 } else { -1 };
                    self.scroll += px(step, place.dpi) * direction.signum() * sign;
                }
                self.redraw(true, true)?;
            }
            WM_KEYDOWN if self.landed => self.key(VIRTUAL_KEY(wp.0 as u16))?,
            _ => return Ok(None),
        }
        Ok(Some(LRESULT(0)))
    }
}

unsafe fn high_contrast() -> bool {
    let mut high = HIGHCONTRASTW {
        cbSize: size_of::<HIGHCONTRASTW>() as u32,
        ..Default::default()
    };
    SystemParametersInfoW(
        SPI_GETHIGHCONTRAST,
        high.cbSize,
        Some((&mut high as *mut HIGHCONTRASTW).cast()),
        SYSTEM_PARAMETERS_INFO_UPDATE_FLAGS(0),
    )
    .is_ok()
        && (high.dwFlags & HCF_HIGHCONTRASTON).0 != 0
}

impl Drop for Ui {
    fn drop(&mut self) {
        self.access.invalidate();
    }
}

thread_local! { static UI: RefCell<Option<Ui>> = const { RefCell::new(None) }; }

unsafe extern "system" fn window_proc(hwnd: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    let result = UI.with(|slot| {
        let Ok(mut slot) = slot.try_borrow_mut() else {
            return None;
        };
        let ui = slot.as_mut()?;
        match ui.message(hwnd, msg, wp, lp) {
            Ok(result) => result,
            Err(error) => {
                let _ = ui.hide(Dismiss::Host);
                ui.cfg.emit(abi::FAILED, 0, error.code().0, 0);
                // A failed graphics device is retired by the host before falling back.
                None
            }
        }
    });
    result.unwrap_or_else(|| DefWindowProcW(hwnd, msg, wp, lp))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::abi::{ENABLED, MASTER};

    #[test]
    fn rerasterizes_the_viewport_at_simulated_monitor_dpi() {
        unsafe {
            let ctx = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            let base = Placement::for_anchor(None, 392, 307).unwrap();
            let mut presenter = Presenter::new(base, Some(window_proc)).unwrap();
            let mut renderer = Render::new().unwrap();
            let snapshot = Snapshot {
                title: "Tahoma DPI Test".into(),
                entries: vec![abi::Item {
                    id: 1,
                    flags: ENABLED | MASTER,
                    color: 0x38c4d8,
                    value: 84,
                    level: 22,
                    label: "Master".into(),
                    detail: String::new(),
                    value_text: String::new(),
                    right_detail: String::new(),
                }],
                ..Default::default()
            };
            for dpi in [96, 120, 144, 96] {
                let mut place = base;
                let seam = base.y + base.height;
                place.dpi = dpi;
                place.width = px(392, dpi);
                place.height = px(307, dpi);
                place.y = seam - place.height;
                presenter.relocate(place).unwrap();
                let layout = Layout::new(place, &snapshot, false, 0, None, 0);
                assert_eq!(layout.nodes[0].bounds.top, px(143, dpi));
                assert_eq!(presenter.placement.y + presenter.placement.height, seam);
                renderer
                    .face(
                        &presenter,
                        &layout,
                        &snapshot,
                        &Default::default(),
                        None,
                        false,
                    )
                    .unwrap();
                renderer
                    .overlay(&presenter, &layout, &snapshot, None, None, false)
                    .unwrap();
                presenter.prewarm().unwrap();
            }
            drop(presenter);
            SetThreadDpiAwarenessContext(ctx);
        }
    }
}
