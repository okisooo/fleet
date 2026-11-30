use crate::runtime::{Command, Host};
use std::{
    ffi::c_void,
    slice,
    sync::atomic::{AtomicBool, Ordering},
};

const ABI_VERSION: u32 = 2;
const INVALID: i32 = -1;
const UNAVAILABLE: i32 = -2;
static ACTIVE: AtomicBool = AtomicBool::new(false);

pub(crate) const VOLUME: u32 = 1;
pub(crate) const MUTE: u32 = 2;
pub(crate) const SELECT: u32 = 3;
pub(crate) const INVOKE: u32 = 4;
pub(crate) const OPENED: u32 = 5;
pub(crate) const CLOSED: u32 = 6;
pub(crate) const VIEWPORT: u32 = 7;
pub(crate) const FAILED: u32 = 8;
pub(crate) const DRAG: u32 = 9;
pub(crate) const MENU: u32 = 10;
pub(crate) const LANDED: u32 = 11;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Action {
    pub kind: u32,
    pub id: u32,
    pub value: i32,
    pub extra: i32,
}

pub type ActionCallback = unsafe extern "C" fn(usize, Action);

#[repr(C)]
pub struct Options {
    pub size: u32,
    pub version: u32,
    pub width: u32,
    pub height: u32,
    pub layout: u32,
    pub flags: u32,
    pub context: usize,
    pub action: Option<ActionCallback>,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Anchor {
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Text {
    pub data: *const u16,
    pub length: u32,
}

#[repr(C)]
pub struct Entry {
    pub id: u32,
    pub flags: u32,
    pub color: u32,
    pub value: i32,
    pub level: i32,
    pub label: Text,
    pub detail: Text,
    pub value_text: Text,
    pub right_detail: Text,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Level {
    pub id: u32,
    pub level: i32,
}

#[repr(C)]
pub struct Image {
    pub data: *const u8,
    pub width: u32,
    pub height: u32,
}

#[repr(C)]
pub struct Model {
    pub size: u32,
    pub flags: u32,
    pub selected: u32,
    pub reserved: u32,
    pub title: Text,
    pub status: Text,
    pub entries: *const Entry,
    pub choices: *const Entry,
    pub options: *const Entry,
    pub entry_count: u32,
    pub choice_count: u32,
    pub option_count: u32,
}

pub(crate) const ENABLED: u32 = 1;
pub(crate) const CHECKED: u32 = 2;
pub(crate) const MASTER: u32 = 4;
pub(crate) const CHECKABLE: u32 = 8;
pub(crate) const SECTION: u32 = 16;
pub(crate) const METER: u32 = 32;
pub(crate) const SECONDARY: u32 = 64;
pub(crate) const KEEP_OPEN: u32 = 1;
pub(crate) const REDUCED_MOTION: u32 = 2;
pub(crate) const NO_ACTIVATE: u32 = 4;
pub(crate) const SELECTOR_ENABLED: u32 = 1;
pub(crate) const DARK: u32 = 2;

#[derive(Clone, PartialEq, Eq)]
pub(crate) struct Item {
    pub id: u32,
    pub flags: u32,
    pub color: u32,
    pub value: i32,
    pub level: i32,
    pub label: String,
    pub detail: String,
    pub value_text: String,
    pub right_detail: String,
}

impl Item {
    pub fn enabled(&self) -> bool {
        self.flags & ENABLED != 0
    }
    pub fn checked(&self) -> bool {
        self.flags & CHECKED != 0
    }
    pub fn master(&self) -> bool {
        self.flags & MASTER != 0
    }
}

#[derive(Clone, Default)]
pub(crate) struct Snapshot {
    pub flags: u32,
    pub title: String,
    pub status: String,
    pub selected: u32,
    pub entries: Vec<Item>,
    pub choices: Vec<Item>,
    pub options: Vec<Item>,
}

#[derive(Clone)]
pub(crate) struct Icon {
    pub width: u32,
    pub height: u32,
    pub pixels: Vec<u8>,
}

unsafe fn input<'a, T>(ptr: *const T, len: u32, max: u32) -> Option<&'a [T]> {
    if len == 0 {
        return Some(&[]);
    }
    if ptr.is_null() || !ptr.is_aligned() || len > max {
        return None;
    }
    Some(slice::from_raw_parts(ptr, len as usize))
}

unsafe fn copy_text(value: Text) -> Option<String> {
    Some(String::from_utf16_lossy(input(
        value.data,
        value.length,
        8192,
    )?))
}

unsafe fn copy_entries(ptr: *const Entry, len: u32) -> Option<Vec<Item>> {
    let mut ids = std::collections::HashSet::new();
    input(ptr, len, 2048)?
        .iter()
        .map(|item| {
            if item.id == 0 || !ids.insert(item.id) {
                return None;
            }
            Some(Item {
                id: item.id,
                flags: item.flags,
                color: item.color,
                value: item.value.clamp(0, 100),
                level: item.level.clamp(0, 30),
                label: copy_text(item.label)?,
                detail: copy_text(item.detail)?,
                value_text: copy_text(item.value_text)?,
                right_detail: copy_text(item.right_detail)?,
            })
        })
        .collect()
}

impl Snapshot {
    unsafe fn copy_from(model: &Model) -> Option<Self> {
        if model.size as usize != size_of::<Model>() || model.reserved != 0 {
            return None;
        }
        let entries = copy_entries(model.entries, model.entry_count)?;
        if entries.iter().skip(1).any(Item::master) {
            return None;
        }
        Some(Self {
            flags: model.flags,
            selected: model.selected,
            title: copy_text(model.title)?,
            status: copy_text(model.status)?,
            entries,
            choices: copy_entries(model.choices, model.choice_count)?,
            options: copy_entries(model.options, model.option_count)?,
        })
    }

    pub fn same_face(&self, other: &Self) -> bool {
        self.flags == other.flags
            && self.title == other.title
            && self.status == other.status
            && self.selected == other.selected
            && self.options == other.options
            && self.choices == other.choices
            && self.entries.len() == other.entries.len()
            && self.entries.iter().zip(&other.entries).all(|(a, b)| {
                a.id == b.id
                    && a.flags == b.flags
                    && a.color == b.color
                    && a.value == b.value
                    && a.label == b.label
                    && a.detail == b.detail
                    && a.value_text == b.value_text
                    && a.right_detail == b.right_detail
            })
    }
}

#[no_mangle]
pub extern "C" fn aether_popup_abi_version() -> u32 {
    ABI_VERSION
}

#[no_mangle]
pub unsafe extern "C" fn aether_popup_create(options: *const Options) -> *mut c_void {
    let Some(options) = options.as_ref() else {
        return std::ptr::null_mut();
    };
    if options.size as usize != size_of::<Options>()
        || options.version != ABI_VERSION
        || !(240..=1000).contains(&options.width)
        || !(180..=1000).contains(&options.height)
        || options.layout > 1
        || ACTIVE.swap(true, Ordering::AcqRel)
    {
        return std::ptr::null_mut();
    }
    match Host::new(options) {
        Ok(host) => Box::into_raw(Box::new(host)).cast(),
        Err(_) => {
            ACTIVE.store(false, Ordering::Release);
            std::ptr::null_mut()
        }
    }
}

unsafe fn send(handle: *mut c_void, command: Command) -> i32 {
    match handle.cast::<Host>().as_ref() {
        Some(host) if host.send(command) => 0,
        _ => UNAVAILABLE,
    }
}

#[no_mangle]
pub unsafe extern "C" fn aether_popup_height(handle: *mut c_void, height: u32) -> i32 {
    if !(180..=1000).contains(&height) {
        return INVALID;
    }
    send(handle, Command::Height(height))
}

#[no_mangle]
pub unsafe extern "C" fn aether_popup_anchor(handle: *mut c_void, anchor: Anchor) -> i32 {
    if anchor.left > anchor.right || anchor.top > anchor.bottom {
        return INVALID;
    }
    send(handle, Command::Anchor(anchor))
}

#[no_mangle]
pub unsafe extern "C" fn aether_popup_submit(handle: *mut c_void, model: *const Model) -> i32 {
    let Some(snapshot) = model.as_ref().and_then(|value| Snapshot::copy_from(value)) else {
        return INVALID;
    };
    send(handle, Command::Model(snapshot))
}

#[no_mangle]
pub unsafe extern "C" fn aether_popup_levels(
    handle: *mut c_void,
    values: *const Level,
    count: u32,
) -> i32 {
    let Some(values) = input(values, count, 2048) else {
        return INVALID;
    };
    send(handle, Command::Levels(values.to_vec()))
}

#[no_mangle]
pub unsafe extern "C" fn aether_popup_set_icon(
    handle: *mut c_void,
    slot: u32,
    image: *const Image,
) -> i32 {
    if slot > 2 {
        return INVALID;
    }
    let icon = if let Some(image) = image.as_ref() {
        if !(1..=128).contains(&image.width) || !(1..=128).contains(&image.height) {
            return INVALID;
        }
        let Some(pixels) = input(image.data, image.width * image.height * 4, 128 * 128 * 4) else {
            return INVALID;
        };
        Some(Icon {
            width: image.width,
            height: image.height,
            pixels: pixels.to_vec(),
        })
    } else {
        None
    };
    send(handle, Command::Icon(slot as usize, icon))
}

#[no_mangle]
pub unsafe extern "C" fn aether_popup_show(handle: *mut c_void) -> i32 {
    send(handle, Command::Show)
}

#[no_mangle]
pub unsafe extern "C" fn aether_popup_hide(handle: *mut c_void) -> i32 {
    send(handle, Command::Hide)
}

#[no_mangle]
pub unsafe extern "C" fn aether_popup_release(handle: *mut c_void) {
    if !handle.is_null() {
        drop(Box::from_raw(handle.cast::<Host>()));
        ACTIVE.store(false, Ordering::Release);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn changing_a_row_readout_invalidates_the_face() {
        let snapshot = Snapshot {
            entries: vec![Item {
                id: 1,
                flags: METER,
                color: 0,
                value: 65,
                level: 20,
                label: "Weekly".into(),
                detail: "65% left".into(),
                value_text: "8:30 AM".into(),
                right_detail: "20m 02s".into(),
            }],
            ..Default::default()
        };
        let mut updated = snapshot.clone();
        updated.entries[0].right_detail = "20m 01s".into();
        assert!(!snapshot.same_face(&updated));
        updated = snapshot.clone();
        updated.entries[0].value_text = "8:31 AM".into();
        assert!(!snapshot.same_face(&updated));
    }

    #[test]
    fn text_has_explicit_length_and_is_copied() {
        let mut buf = [65, 0, 0xD83D, 0xDE00, 90];
        let text = Text {
            data: buf.as_ptr(),
            length: 4,
        };
        let copy = unsafe { copy_text(text) }.unwrap();
        buf[0] = 66;
        let text = Text {
            data: buf.as_ptr(),
            length: 4,
        };
        assert_eq!(copy, "A\0😀");
        assert_eq!(unsafe { copy_text(text) }.unwrap(), "B\0😀");
        assert!(unsafe {
            copy_text(Text {
                data: std::ptr::null(),
                length: 1,
            })
        }
        .is_none());
    }
}
