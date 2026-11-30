use crate::abi::Anchor;
use windows::{
    core::{w, Interface, Result},
    Win32::{
        Foundation::*,
        Graphics::{
            Direct2D::{Common::*, *},
            Direct3D::*,
            Direct3D11::*,
            DirectComposition::*,
            Dwm::*,
            Dxgi::{Common::*, *},
            Gdi::*,
        },
        System::LibraryLoader::GetModuleHandleW,
        UI::{HiDpi::*, WindowsAndMessaging::*},
    },
};

pub const MOTION_MS: u32 = 180;
pub const EDGE_MARGIN: i32 = 8;

pub fn rect(left: i32, top: i32, right: i32, bottom: i32) -> D2D_RECT_F {
    D2D_RECT_F {
        left: left as f32,
        top: top as f32,
        right: right as f32,
        bottom: bottom as f32,
    }
}

pub fn px(dip: i32, dpi: u32) -> i32 {
    (dip * dpi as i32 + 48) / 96
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Edge {
    Bottom,
    Top,
    Left,
    Right,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Placement {
    pub x: i32,
    pub y: i32,
    pub width: i32,
    pub height: i32,
    pub dpi: u32,
    edge: Edge,
}

impl Placement {
    pub unsafe fn for_anchor(anchor: Option<Anchor>, width: u32, height: u32) -> Result<Self> {
        let mut pointer = POINT::default();
        GetCursorPos(&mut pointer)?;
        let anchor = anchor.unwrap_or(Anchor {
            left: pointer.x,
            top: pointer.y,
            right: pointer.x,
            bottom: pointer.y,
        });
        let bounds = RECT {
            left: anchor.left,
            top: anchor.top,
            right: anchor.right,
            bottom: anchor.bottom,
        };
        let monitor = MonitorFromRect(&bounds, MONITOR_DEFAULTTONEAREST);
        let mut info = MONITORINFO {
            cbSize: size_of::<MONITORINFO>() as u32,
            ..Default::default()
        };
        GetMonitorInfoW(monitor, &mut info).ok()?;
        let mut dpi = 96;
        let mut y_dpi = 96;
        GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, &mut dpi, &mut y_dpi)?;
        Ok(Self::in_area(
            info.rcMonitor,
            info.rcWork,
            bounds,
            width,
            height,
            dpi,
        ))
    }

    fn in_area(monitor: RECT, work: RECT, icon: RECT, width: u32, height: u32, dpi: u32) -> Self {
        // If multiple work-area edges are reserved, the edge nearest the icon wins.
        let x = icon.left + (icon.right - icon.left) / 2;
        let y = icon.top + (icon.bottom - icon.top) / 2;
        let strips = [
            (
                work.bottom < monitor.bottom,
                (monitor.bottom - y).abs(),
                Edge::Bottom,
            ),
            (work.top > monitor.top, (y - monitor.top).abs(), Edge::Top),
            (
                work.left > monitor.left,
                (x - monitor.left).abs(),
                Edge::Left,
            ),
            (
                work.right < monitor.right,
                (monitor.right - x).abs(),
                Edge::Right,
            ),
        ];
        let edge = strips
            .iter()
            .filter(|entry| entry.0)
            .min_by_key(|entry| entry.1)
            .map_or(Edge::Bottom, |entry| entry.2);
        let width = px(width as i32, dpi).min(work.right - work.left).max(1);
        let height = px(height as i32, dpi).min(work.bottom - work.top).max(1);
        let right = (icon.right + px(EDGE_MARGIN, dpi)).clamp(work.left + width, work.right);
        let bottom = (icon.bottom + px(EDGE_MARGIN, dpi)).clamp(work.top + height, work.bottom);
        let (x, y) = match edge {
            Edge::Bottom => (right - width, work.bottom - height),
            Edge::Top => (right - width, work.top),
            Edge::Left => (work.left, bottom - height),
            Edge::Right => (work.right - width, bottom - height),
        };
        Self {
            x,
            y,
            width,
            height,
            dpi,
            edge,
        }
    }

    fn offset(self) -> i32 {
        match self.edge {
            Edge::Bottom => self.height,
            Edge::Top => -self.height,
            Edge::Left => -self.width,
            Edge::Right => self.width,
        }
    }

    fn vertical(self) -> bool {
        matches!(self.edge, Edge::Bottom | Edge::Top)
    }
}

struct Window(HWND);
impl Drop for Window {
    fn drop(&mut self) {
        unsafe {
            let _ = DestroyWindow(self.0);
        }
    }
}

pub struct Presenter {
    window: Window,
    composition: IDCompositionDevice,
    _target: IDCompositionTarget,
    clip: IDCompositionVisual,
    drawing: IDCompositionVisual,
    base: IDCompositionVisual,
    live: IDCompositionVisual,
    pub face: IDCompositionSurface,
    pub meters: IDCompositionSurface,
    animation: IDCompositionAnimation,
    pub placement: Placement,
}

impl Presenter {
    pub unsafe fn new(placement: Placement, proc: WNDPROC) -> Result<Self> {
        let name = w!("AetherPopupV1");
        let instance = HINSTANCE(GetModuleHandleW(None)?.0);
        if RegisterClassW(&WNDCLASSW {
            hInstance: instance,
            lpszClassName: name,
            lpfnWndProc: proc,
            hCursor: LoadCursorW(None, IDC_ARROW)?,
            ..Default::default()
        }) == 0
        {
            let error = windows::core::Error::from_thread();
            if error.code() != windows::core::HRESULT::from_win32(ERROR_CLASS_ALREADY_EXISTS.0) {
                return Err(error);
            }
        }
        let window = Window(CreateWindowExW(
            WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOOLWINDOW | WS_EX_TOPMOST,
            name,
            w!("Aether Popup"),
            WS_POPUP,
            placement.x,
            placement.y,
            placement.width,
            placement.height,
            None,
            None,
            Some(instance),
            None,
        )?);
        let corner = DWMWCP_DONOTROUND;
        let border = DWMWA_COLOR_NONE;
        let nc = DWMNCRP_DISABLED;
        DwmSetWindowAttribute(
            window.0,
            DWMWA_WINDOW_CORNER_PREFERENCE,
            (&corner as *const DWM_WINDOW_CORNER_PREFERENCE).cast(),
            4,
        )?;
        DwmSetWindowAttribute(
            window.0,
            DWMWA_BORDER_COLOR,
            (&border as *const u32).cast(),
            4,
        )?;
        DwmSetWindowAttribute(
            window.0,
            DWMWA_NCRENDERING_POLICY,
            (&nc as *const DWMNCRENDERINGPOLICY).cast(),
            4,
        )?;
        let mut d3d = None;
        D3D11CreateDevice(
            None::<&IDXGIAdapter>,
            D3D_DRIVER_TYPE_HARDWARE,
            HMODULE::default(),
            D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            None,
            D3D11_SDK_VERSION,
            Some(&mut d3d),
            None,
            None,
        )?;
        let dxgi: IDXGIDevice = d3d.expect("successful D3D device creation").cast()?;
        let composition: IDCompositionDevice = DCompositionCreateDevice(&dxgi)?;
        let target = composition.CreateTargetForHwnd(window.0, true)?;
        let clip = composition.CreateVisual()?;
        clip.SetBorderMode(DCOMPOSITION_BORDER_MODE_HARD)?;
        let drawing = composition.CreateVisual()?;
        drawing
            .SetBitmapInterpolationMode(DCOMPOSITION_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR)?;
        let base = composition.CreateVisual()?;
        let live = composition.CreateVisual()?;
        drawing.AddVisual(&base, false, None::<&IDCompositionVisual>)?;
        drawing.AddVisual(&live, true, Some(&base))?;
        clip.AddVisual(&drawing, false, None::<&IDCompositionVisual>)?;
        target.SetRoot(&clip)?;
        let (face, meters) = Self::surfaces(&composition, placement)?;
        let animation = Self::animation(&composition, placement)?;
        let mut presenter = Self {
            window,
            composition,
            _target: target,
            clip,
            drawing,
            base,
            live,
            face,
            meters,
            animation,
            placement,
        };
        presenter.bind()?;
        Ok(presenter)
    }

    unsafe fn surfaces(
        device: &IDCompositionDevice,
        place: Placement,
    ) -> Result<(IDCompositionSurface, IDCompositionSurface)> {
        let create = || {
            device.CreateSurface(
                place.width as u32,
                place.height as u32,
                DXGI_FORMAT_B8G8R8A8_UNORM,
                DXGI_ALPHA_MODE_PREMULTIPLIED,
            )
        };
        Ok((create()?, create()?))
    }

    unsafe fn animation(
        device: &IDCompositionDevice,
        place: Placement,
    ) -> Result<IDCompositionAnimation> {
        let animation = device.CreateAnimation()?;
        let offset = place.offset();
        let height = offset.abs();
        let duration = MOTION_MS as f64 / 1000.0;
        animation.AddCubic(0.0, offset as f32, 0.0, 0.0, 0.0)?;
        for step in 1..=height {
            let time = (step as f64 - 0.5) * duration / height as f64;
            let position = ((height - step) * offset.signum()) as f32;
            animation.AddCubic(time, position, 0.0, 0.0, 0.0)?;
        }
        animation.End(duration, 0.0)?;
        Ok(animation)
    }

    unsafe fn bind(&mut self) -> Result<()> {
        self.base.SetContent(&self.face)?;
        self.live.SetContent(&self.meters)?;
        self.clip
            .SetClip2(&rect(0, 0, self.placement.width, self.placement.height))?;
        self.reset_offset(self.placement.offset())
    }

    unsafe fn reset_offset(&self, offset: i32) -> Result<()> {
        let (x, y) = if self.placement.vertical() {
            (0, offset)
        } else {
            (offset, 0)
        };
        self.drawing.SetOffsetX2(x as f32)?;
        self.drawing.SetOffsetY2(y as f32)
    }

    pub fn hwnd(&self) -> HWND {
        self.window.0
    }

    pub unsafe fn relocate(&mut self, next: Placement) -> Result<bool> {
        let old = self.placement;
        if old == next {
            return Ok(false);
        }
        let redraw = (old.width, old.height, old.dpi, old.edge)
            != (next.width, next.height, next.dpi, next.edge);
        if redraw {
            (self.face, self.meters) = Self::surfaces(&self.composition, next)?;
            self.animation = Self::animation(&self.composition, next)?;
        }
        self.placement = next;
        if redraw {
            self.bind()?;
        }
        SetWindowPos(
            self.hwnd(),
            None,
            next.x,
            next.y,
            next.width,
            next.height,
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER,
        )?;
        Ok(redraw)
    }

    pub unsafe fn commit(&self) -> Result<()> {
        self.composition.Commit()
    }

    pub unsafe fn prewarm(&self) -> Result<()> {
        self.commit()?;
        self.composition.WaitForCommitCompletion()
    }

    pub unsafe fn show(&self, motion: bool, activate: bool) -> Result<()> {
        if !motion {
            self.reset_offset(0)?;
            self.commit()?;
        }
        SetWindowPos(
            self.hwnd(),
            Some(HWND_TOPMOST),
            0,
            0,
            0,
            0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW,
        )?;
        if motion {
            if self.placement.vertical() {
                self.drawing.SetOffsetY(&self.animation)?;
            } else {
                self.drawing.SetOffsetX(&self.animation)?;
            }
            self.commit()?;
        }
        if activate {
            let _ = SetForegroundWindow(self.hwnd());
        }
        Ok(())
    }

    pub unsafe fn hide(&self) -> Result<()> {
        SetWindowPos(
            self.hwnd(),
            None,
            0,
            0,
            0,
            0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER | SWP_HIDEWINDOW,
        )?;
        self.reset_offset(self.placement.offset())?;
        self.commit()
    }
}

pub unsafe fn surface_draw(
    surface: &IDCompositionSurface,
    factory: &ID2D1Factory,
    draw: impl FnOnce(&ID2D1RenderTarget, POINT) -> Result<()>,
) -> Result<()> {
    let mut origin = POINT::default();
    let dxgi: IDXGISurface = surface.BeginDraw(None, &mut origin)?;
    let result = (|| {
        // The layout and font sizes are already rounded to physical pixels.
        let target = factory.CreateDxgiSurfaceRenderTarget(
            &dxgi,
            &D2D1_RENDER_TARGET_PROPERTIES {
                pixelFormat: D2D1_PIXEL_FORMAT {
                    format: DXGI_FORMAT_B8G8R8A8_UNORM,
                    alphaMode: D2D1_ALPHA_MODE_PREMULTIPLIED,
                },
                dpiX: 96.0,
                dpiY: 96.0,
                ..Default::default()
            },
        )?;
        target.BeginDraw();
        target.Clear(None);
        let drawn = draw(&target, origin);
        let ended = target.EndDraw(None, None);
        drawn.and(ended)
    })();
    drop(dxgi);
    result.and(surface.EndDraw())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn secondary_monitor_uses_its_physical_seam() {
        let monitor = RECT {
            left: -1920,
            top: 0,
            right: 0,
            bottom: 1080,
        };
        let work = RECT {
            bottom: 1020,
            ..monitor
        };
        let icon = RECT {
            left: -62,
            top: 1040,
            right: -35,
            bottom: 1065,
        };
        let placement = Placement::in_area(monitor, work, icon, 378, 300, 120);
        assert_eq!(placement.y + placement.height, work.bottom);
        assert_eq!(placement.width, 473);
        assert_eq!(placement.offset(), 375);
        assert!(placement.x < 0);
    }

    #[test]
    fn top_taskbar_reverses_the_reveal() {
        let monitor = RECT {
            left: 0,
            top: 0,
            right: 1920,
            bottom: 1080,
        };
        let work = RECT { top: 45, ..monitor };
        let icon = RECT {
            left: 1800,
            top: 8,
            right: 1820,
            bottom: 28,
        };
        let placement = Placement::in_area(monitor, work, icon, 378, 300, 144);
        assert_eq!(placement.y, 45);
        assert_eq!(placement.offset(), -450);
    }
}
