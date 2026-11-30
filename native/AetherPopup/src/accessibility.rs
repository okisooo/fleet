#![allow(non_snake_case, non_upper_case_globals)]

use crate::{
    abi::Snapshot,
    layout::{Bounds, Control, Layout, Menu, Node},
};
use std::{
    ffi::c_void,
    ptr::null_mut,
    sync::{Arc, Mutex},
};
use windows::{
    core::{
        implement, interface, Error, IUnknown, IUnknown_Vtbl, Interface, Result, BOOL, HRESULT,
    },
    Win32::{
        Foundation::*,
        System::{
            Com::SAFEARRAY,
            Ole::{SafeArrayCreateVector, SafeArrayDestroy, SafeArrayPutElement},
            Variant::{VARIANT, VT_I4, VT_UNKNOWN},
        },
        UI::{Accessibility::*, WindowsAndMessaging::PostMessageW},
    },
};

pub const REQUEST: u32 = 0x8002;

pub enum Request {
    Focus(Control),
    Invoke(Control),
    Value(Control, i32),
    Expand(Control, bool),
}

impl Request {
    pub fn control(&self) -> Control {
        match *self {
            Self::Focus(c) | Self::Invoke(c) | Self::Value(c, _) | Self::Expand(c, _) => c,
        }
    }
}

#[derive(Default)]
struct Tree {
    title: String,
    nodes: Vec<Node>,
    selected: Option<Node>,
    focus: Option<Control>,
    menu: Option<Menu>,
    bounds: Bounds,
    visible: bool,
}

impl Tree {
    fn node(&self, control: Control) -> Result<&Node> {
        self.nodes
            .iter()
            .find(|node| node.control == control)
            .or_else(|| {
                self.selected
                    .as_ref()
                    .filter(|node| node.control == control)
            })
            .ok_or_else(unavailable)
    }

    fn children(&self, control: Option<Control>) -> impl DoubleEndedIterator<Item = Control> + '_ {
        self.nodes
            .iter()
            .map(|node| node.control)
            .filter(move |node| parent(*node) == control)
    }
}

fn parent(control: Control) -> Option<Control> {
    match control {
        Control::Choice(_) => Some(Control::Output),
        Control::MenuItem(_) => Some(Control::Options),
        _ => None,
    }
}

pub struct Access {
    hwnd: usize,
    tree: Mutex<Tree>,
    requests: Mutex<Vec<Request>>,
}

impl Access {
    pub fn new(hwnd: HWND) -> Self {
        Self {
            hwnd: hwnd.0 as usize,
            tree: Mutex::new(Tree::default()),
            requests: Mutex::new(Vec::new()),
        }
    }

    pub fn invalidate(&self) {
        *self.tree.lock().unwrap() = Tree::default();
    }

    pub fn update(
        self: &Arc<Self>,
        layout: &Layout,
        model: &Snapshot,
        focus: Option<Control>,
        menu: Option<Menu>,
        visible: bool,
    ) {
        let place = layout.placement;
        let selected = model
            .choices
            .iter()
            .find(|item| item.id == model.selected)
            .map(|item| Node {
                control: Control::Choice(item.id),
                label: item.label.clone(),
                help: item.detail.clone(),
                bounds: Bounds::default(),
                checked: true,
                checkable: false,
                enabled: item.enabled(),
                value: 0,
            });
        let mut tree = self.tree.lock().unwrap();
        let focus_changed = visible && focus != tree.focus;
        *tree = Tree {
            title: model.title.clone(),
            nodes: if visible {
                layout.nodes.clone()
            } else {
                Vec::new()
            },
            selected,
            focus,
            menu,
            visible,
            bounds: Bounds::new(
                place.x,
                place.y,
                place.x + place.width,
                place.y + place.height,
            ),
        };
        drop(tree);
        if focus_changed && unsafe { UiaClientsAreListening().as_bool() } {
            if let Ok(provider) = provider(self, focus).cast::<IRawElementProviderSimple>() {
                let _ = unsafe {
                    UiaRaiseAutomationEvent(&provider, UIA_AutomationFocusChangedEventId)
                };
            }
        }
    }

    pub fn take_requests(&self) -> Vec<Request> {
        std::mem::take(&mut *self.requests.lock().unwrap())
    }

    fn request(&self, request: Request) -> Result<()> {
        let tree = self.tree.lock().unwrap();
        if !tree.visible {
            return Err(unavailable());
        }
        if !tree.node(request.control())?.enabled {
            return Err(Error::from_hresult(HRESULT(UIA_E_ELEMENTNOTENABLED as i32)));
        }
        drop(tree);
        let mut requests = self.requests.lock().unwrap();
        requests.push(request);
        let hwnd = HWND(self.hwnd as _);
        if let Err(error) = unsafe { PostMessageW(Some(hwnd), REQUEST, WPARAM(0), LPARAM(0)) } {
            requests.pop();
            return Err(error);
        }
        Ok(())
    }
}

fn unavailable() -> Error {
    Error::from_hresult(HRESULT(UIA_E_ELEMENTNOTAVAILABLE as i32))
}

// Use raw out parameters for the interfaces whose results can legitimately be null.
#[interface("d6dd68d1-86fd-4332-8666-9abedea2d24c")]
unsafe trait Simple: IUnknown {
    fn Options(&self, value: *mut ProviderOptions) -> HRESULT;
    fn Pattern(&self, id: UIA_PATTERN_ID, value: *mut *mut c_void) -> HRESULT;
    fn Property(&self, id: UIA_PROPERTY_ID, value: *mut VARIANT) -> HRESULT;
    fn Host(&self, value: *mut *mut c_void) -> HRESULT;
}

#[interface("f7063da8-8359-439c-9297-bbc5299a7d87")]
unsafe trait Fragment: IUnknown {
    fn Navigate(&self, direction: NavigateDirection, value: *mut *mut c_void) -> HRESULT;
    fn RuntimeId(&self, value: *mut *mut SAFEARRAY) -> HRESULT;
    fn Bounds(&self, value: *mut UiaRect) -> HRESULT;
    fn Embedded(&self, value: *mut *mut SAFEARRAY) -> HRESULT;
    fn Focus(&self) -> HRESULT;
    fn Root(&self, value: *mut *mut c_void) -> HRESULT;
}

#[interface("620ce2a5-ab8f-40a9-86cb-de3c75599b58")]
unsafe trait FragmentRoot: IUnknown {
    fn FromPoint(&self, x: f64, y: f64, value: *mut *mut c_void) -> HRESULT;
    fn Focused(&self, value: *mut *mut c_void) -> HRESULT;
}

#[implement(
    Simple,
    Fragment,
    FragmentRoot,
    IInvokeProvider,
    IRangeValueProvider,
    IToggleProvider,
    IExpandCollapseProvider,
    ISelectionProvider,
    ISelectionItemProvider
)]
struct Provider {
    access: Arc<Access>,
    control: Option<Control>,
}

fn provider(access: &Arc<Access>, control: Option<Control>) -> Simple {
    Provider {
        access: Arc::clone(access),
        control,
    }
    .into()
}

pub fn get_object(access: &Arc<Access>, hwnd: HWND, wp: WPARAM, lp: LPARAM) -> Option<LRESULT> {
    if lp.0 as i32 != UiaRootObjectId {
        return None;
    }
    let provider = provider(access, None)
        .cast::<IRawElementProviderSimple>()
        .ok()?;
    Some(unsafe { UiaReturnRawElementProvider(hwnd, wp, lp, &provider) })
}

unsafe fn output<T>(target: *mut T, value: Result<T>) -> HRESULT {
    if target.is_null() {
        return E_POINTER;
    }
    match value {
        Ok(value) => {
            target.write(value);
            S_OK
        }
        Err(error) => error.code(),
    }
}

unsafe fn out_interface<T: Interface>(
    target: *mut *mut c_void,
    value: Result<Option<T>>,
) -> HRESULT {
    output(
        target,
        value.map(|value| value.map_or(null_mut(), Interface::into_raw)),
    )
}

impl Provider {
    fn node(&self) -> Result<Node> {
        let control = self.control.ok_or_else(unavailable)?;
        let tree = self.access.tree.lock().unwrap();
        if !tree.visible {
            return Err(unavailable());
        }
        tree.node(control).cloned()
    }

    fn request(&self, make: impl FnOnce(Control) -> Request) -> Result<()> {
        self.access
            .request(make(self.control.ok_or_else(unavailable)?))
    }

    fn fragment(&self, ctrl: Option<Control>) -> Result<Fragment> {
        provider(&self.access, ctrl).cast()
    }

    fn kind(&self, checkable: bool) -> UIA_CONTROLTYPE_ID {
        match self.control {
            None => UIA_WindowControlTypeId,
            Some(Control::Output) => UIA_ComboBoxControlTypeId,
            Some(Control::Fader(_)) => UIA_SliderControlTypeId,
            Some(Control::Mute(_)) => UIA_CheckBoxControlTypeId,
            Some(Control::Choice(_)) => UIA_ListItemControlTypeId,
            Some(Control::MenuItem(_)) if !checkable => UIA_MenuItemControlTypeId,
            Some(Control::MenuItem(_)) => UIA_CheckBoxControlTypeId,
            Some(Control::Scroll) => UIA_ScrollBarControlTypeId,
            _ => UIA_ButtonControlTypeId,
        }
    }

    fn property(&self, id: UIA_PROPERTY_ID) -> Result<VARIANT> {
        let tree = self.access.tree.lock().unwrap();
        let node = self.control.map(|control| tree.node(control)).transpose()?;
        let checkable = node.is_some_and(|node| node.checkable);
        let control = self.control;
        Ok(match id {
            UIA_NamePropertyId => {
                VARIANT::from(node.map_or(tree.title.as_str(), |node| node.label.as_str()))
            }
            UIA_HelpTextPropertyId => VARIANT::from(node.map_or("", |node| node.help.as_str())),
            UIA_AutomationIdPropertyId => {
                let id = control.map_or_else(
                    || "AetherPopup".into(),
                    |control| {
                        let (kind, id) = control.identity();
                        format!("{kind}:{id}")
                    },
                );
                VARIANT::from(id.as_str())
            }
            UIA_ControlTypePropertyId => VARIANT::from(self.kind(checkable).0),
            UIA_HasKeyboardFocusPropertyId => VARIANT::from(tree.visible && control == tree.focus),
            UIA_IsKeyboardFocusablePropertyId => VARIANT::from(
                node.is_some_and(|node| node.enabled) && control != Some(Control::Scroll),
            ),
            UIA_IsEnabledPropertyId => VARIANT::from(node.is_none_or(|node| node.enabled)),
            UIA_IsOffscreenPropertyId => {
                VARIANT::from(!tree.visible || node.is_some_and(|node| node.bounds.width() == 0))
            }
            UIA_IsControlElementPropertyId | UIA_IsContentElementPropertyId => VARIANT::from(true),
            UIA_IsInvokePatternAvailablePropertyId => VARIANT::from(matches!(control,
                Some(Control::Options | Control::Row(_) | Control::Header(_)) | Some(Control::MenuItem(_)) if !checkable)),
            UIA_IsRangeValuePatternAvailablePropertyId => {
                VARIANT::from(matches!(control, Some(Control::Fader(_) | Control::Scroll)))
            }
            UIA_IsTogglePatternAvailablePropertyId => {
                VARIANT::from(matches!(control, Some(Control::Mute(_))) || checkable)
            }
            UIA_IsExpandCollapsePatternAvailablePropertyId => {
                VARIANT::from(matches!(control, Some(Control::Output | Control::Options)))
            }
            UIA_IsSelectionPatternAvailablePropertyId => {
                VARIANT::from(control == Some(Control::Output))
            }
            UIA_IsSelectionItemPatternAvailablePropertyId => {
                VARIANT::from(matches!(control, Some(Control::Choice(_))))
            }
            _ => VARIANT::default(),
        })
    }
}

impl Simple_Impl for Provider_Impl {
    unsafe fn Options(&self, value: *mut ProviderOptions) -> HRESULT {
        output(
            value,
            Ok(ProviderOptions_ServerSideProvider | ProviderOptions_ProviderOwnsSetFocus),
        )
    }

    unsafe fn Pattern(&self, id: UIA_PATTERN_ID, value: *mut *mut c_void) -> HRESULT {
        let node = self.node().ok();
        let checkable = node.as_ref().is_some_and(|node| node.checkable);
        let this = provider(&self.access, self.control);
        let pattern: Result<Option<IUnknown>> = match (self.control, id) {
            (Some(Control::Fader(_) | Control::Scroll), UIA_RangeValuePatternId) => {
                this.cast::<IRangeValueProvider>().map(|p| Some(p.into()))
            }
            (Some(Control::Output | Control::Options), UIA_ExpandCollapsePatternId) => this
                .cast::<IExpandCollapseProvider>()
                .map(|p| Some(p.into())),
            (Some(Control::Output), UIA_SelectionPatternId) => {
                this.cast::<ISelectionProvider>().map(|p| Some(p.into()))
            }
            (Some(Control::Choice(_)), UIA_SelectionItemPatternId) => this
                .cast::<ISelectionItemProvider>()
                .map(|p| Some(p.into())),
            (Some(Control::Mute(_)), UIA_TogglePatternId) => {
                this.cast::<IToggleProvider>().map(|p| Some(p.into()))
            }
            (Some(Control::MenuItem(_)), UIA_TogglePatternId) if checkable => {
                this.cast::<IToggleProvider>().map(|p| Some(p.into()))
            }
            (
                Some(
                    Control::Options | Control::Row(_) | Control::Header(_) | Control::MenuItem(_),
                ),
                UIA_InvokePatternId,
            ) if !checkable => this.cast::<IInvokeProvider>().map(|p| Some(p.into())),
            _ => Ok(None),
        };
        out_interface(value, pattern)
    }

    unsafe fn Property(&self, id: UIA_PROPERTY_ID, value: *mut VARIANT) -> HRESULT {
        output(value, self.property(id))
    }

    unsafe fn Host(&self, value: *mut *mut c_void) -> HRESULT {
        let provider = if self.control.is_none() {
            UiaHostProviderFromHwnd(HWND(self.access.hwnd as _)).map(Some)
        } else {
            Ok(None)
        };
        out_interface(value, provider)
    }
}

impl Fragment_Impl for Provider_Impl {
    unsafe fn Navigate(&self, direction: NavigateDirection, value: *mut *mut c_void) -> HRESULT {
        let control = self.control;
        let tree = self.access.tree.lock().unwrap();
        let relative = match direction {
            NavigateDirection_Parent => control.map(parent),
            NavigateDirection_FirstChild => tree.children(control).next().map(Some),
            NavigateDirection_LastChild => tree.children(control).next_back().map(Some),
            NavigateDirection_NextSibling | NavigateDirection_PreviousSibling => control
                .and_then(|control| {
                    let group: Vec<_> = tree.children(parent(control)).collect();
                    let position = group.iter().position(|v| *v == control)?;
                    if direction == NavigateDirection_NextSibling {
                        group.get(position + 1).copied()
                    } else {
                        position.checked_sub(1).and_then(|i| group.get(i).copied())
                    }
                })
                .map(Some),
            _ => None,
        };
        drop(tree);
        out_interface(
            value,
            relative.map(|relative| self.fragment(relative)).transpose(),
        )
    }

    unsafe fn RuntimeId(&self, value: *mut *mut SAFEARRAY) -> HRESULT {
        let ids = self.control.map(|control| {
            let (kind, id) = control.identity();
            [UiaAppendRuntimeId as i32, kind, id as i32]
        });
        output(
            value,
            ids.map_or(Ok(null_mut()), |ids| {
                array(VT_I4, &ids, |id| (id as *const i32).cast())
            }),
        )
    }

    unsafe fn Bounds(&self, value: *mut UiaRect) -> HRESULT {
        let tree = self.access.tree.lock().unwrap();
        let bounds = if !tree.visible {
            Ok(Bounds::default())
        } else if let Some(control) = self.control {
            tree.node(control).map(|node| node.bounds)
        } else {
            Ok(tree.bounds)
        };
        output(
            value,
            bounds.map(|b| {
                let (x, y) = if self.control.is_some() && b.width() > 0 {
                    (tree.bounds.left, tree.bounds.top)
                } else {
                    (0, 0)
                };
                UiaRect {
                    left: (b.left + x) as f64,
                    top: (b.top + y) as f64,
                    width: b.width() as f64,
                    height: b.height() as f64,
                }
            }),
        )
    }

    unsafe fn Embedded(&self, value: *mut *mut SAFEARRAY) -> HRESULT {
        output(value, Ok(null_mut()))
    }

    unsafe fn Focus(&self) -> HRESULT {
        if self.control.is_none() {
            return S_OK;
        }
        self.request(Request::Focus).into()
    }

    unsafe fn Root(&self, value: *mut *mut c_void) -> HRESULT {
        out_interface(
            value,
            provider(&self.access, None)
                .cast::<FragmentRoot>()
                .map(Some),
        )
    }
}

impl FragmentRoot_Impl for Provider_Impl {
    unsafe fn FromPoint(&self, x: f64, y: f64, value: *mut *mut c_void) -> HRESULT {
        let tree = self.access.tree.lock().unwrap();
        let target = if tree.visible && tree.bounds.contains(x as i32, y as i32) {
            let px = x as i32 - tree.bounds.left;
            let py = y as i32 - tree.bounds.top;
            let control = tree
                .nodes
                .iter()
                .rev()
                .find(|node| node.bounds.contains(px, py))
                .map(|node| node.control);
            self.fragment(control).map(Some)
        } else {
            Ok(None)
        };
        out_interface(value, target)
    }

    unsafe fn Focused(&self, value: *mut *mut c_void) -> HRESULT {
        let tree = self.access.tree.lock().unwrap();
        let focused = if tree.visible {
            tree.focus
                .map(|control| self.fragment(Some(control)))
                .transpose()
        } else {
            Ok(None)
        };
        out_interface(value, focused)
    }
}

impl IInvokeProvider_Impl for Provider_Impl {
    fn Invoke(&self) -> Result<()> {
        self.request(Request::Invoke)
    }
}

impl IRangeValueProvider_Impl for Provider_Impl {
    fn SetValue(&self, val: f64) -> Result<()> {
        if !val.is_finite() || !(0.0..=100.0).contains(&val) {
            return Err(Error::from_hresult(E_INVALIDARG));
        }
        self.request(|control| Request::Value(control, val.round() as i32))
    }
    fn Value(&self) -> Result<f64> {
        Ok(f64::from(self.node()?.value))
    }
    fn IsReadOnly(&self) -> Result<BOOL> {
        Ok(BOOL::from(!self.node()?.enabled))
    }
    fn Maximum(&self) -> Result<f64> {
        Ok(100.0)
    }
    fn Minimum(&self) -> Result<f64> {
        Ok(0.0)
    }
    fn LargeChange(&self) -> Result<f64> {
        Ok(10.0)
    }
    fn SmallChange(&self) -> Result<f64> {
        Ok(1.0)
    }
}

impl IToggleProvider_Impl for Provider_Impl {
    fn Toggle(&self) -> Result<()> {
        self.request(Request::Invoke)
    }
    fn ToggleState(&self) -> Result<ToggleState> {
        Ok(if self.node()?.checked {
            ToggleState_On
        } else {
            ToggleState_Off
        })
    }
}

impl IExpandCollapseProvider_Impl for Provider_Impl {
    fn Expand(&self) -> Result<()> {
        self.request(|control| Request::Expand(control, true))
    }
    fn Collapse(&self) -> Result<()> {
        self.request(|control| Request::Expand(control, false))
    }
    fn ExpandCollapseState(&self) -> Result<ExpandCollapseState> {
        let menu = self.access.tree.lock().unwrap().menu;
        let expanded = matches!(
            (self.control, menu),
            (Some(Control::Output), Some(Menu::Output))
                | (Some(Control::Options), Some(Menu::Options))
        );
        Ok(if expanded {
            ExpandCollapseState_Expanded
        } else {
            ExpandCollapseState_Collapsed
        })
    }
}

unsafe fn array<T>(
    kind: windows::Win32::System::Variant::VARENUM,
    values: &[T],
    ptr: impl Fn(&T) -> *const c_void,
) -> Result<*mut SAFEARRAY> {
    let array = SafeArrayCreateVector(kind, 0, values.len() as u32);
    if array.is_null() {
        return Err(Error::from_hresult(E_OUTOFMEMORY));
    }
    for (i, value) in values.iter().enumerate() {
        if let Err(error) = SafeArrayPutElement(array, &(i as i32), ptr(value)) {
            let _ = SafeArrayDestroy(array);
            return Err(error);
        }
    }
    Ok(array)
}

impl ISelectionProvider_Impl for Provider_Impl {
    fn GetSelection(&self) -> Result<*mut SAFEARRAY> {
        let tree = self.access.tree.lock().unwrap();
        let selected = tree
            .selected
            .as_ref()
            .map(|node| provider(&self.access, Some(node.control)));
        unsafe {
            array(VT_UNKNOWN, selected.as_slice(), |provider| {
                provider.as_raw()
            })
        }
    }
    fn CanSelectMultiple(&self) -> Result<BOOL> {
        Ok(BOOL(0))
    }
    fn IsSelectionRequired(&self) -> Result<BOOL> {
        Ok(BOOL(1))
    }
}

impl ISelectionItemProvider_Impl for Provider_Impl {
    fn Select(&self) -> Result<()> {
        self.request(Request::Invoke)
    }
    fn AddToSelection(&self) -> Result<()> {
        self.Select()
    }
    fn RemoveFromSelection(&self) -> Result<()> {
        Err(Error::from_hresult(HRESULT(UIA_E_INVALIDOPERATION as i32)))
    }
    fn IsSelected(&self) -> Result<BOOL> {
        Ok(BOOL::from(self.node()?.checked))
    }
    fn SelectionContainer(&self) -> Result<IRawElementProviderSimple> {
        provider(&self.access, Some(Control::Output)).cast()
    }
}
