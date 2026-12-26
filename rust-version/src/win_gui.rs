#![cfg(target_os = "windows")]
#![allow(dead_code, non_upper_case_globals, clippy::upper_case_acronyms)]

use crate::engine::{
    count_total_targets, default_methods, expand_ports_dedup, load_methods, run_pipeline,
    save_methods, ProxyRecord, ScanConfig, ScanMethod, ScanMode, TargetRule, UiEvent,
};
use std::fs;
use std::mem::{size_of, zeroed};
use std::ptr::{null, null_mut};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{mpsc, Arc};
use std::thread;

// ============================================================================
// WIN32 FFI DECLARATIONS (INCLUDING DARK THEME & OWNER-DRAW SUPPORT)
// ============================================================================
type HWND = *mut core::ffi::c_void;
type HINSTANCE = *mut core::ffi::c_void;
type HMENU = *mut core::ffi::c_void;
type HFONT = *mut core::ffi::c_void;
type HBRUSH = *mut core::ffi::c_void;
type HPEN = *mut core::ffi::c_void;
type HDC = *mut core::ffi::c_void;
type HICON = *mut core::ffi::c_void;
type HCURSOR = *mut core::ffi::c_void;
type HANDLE = *mut core::ffi::c_void;
type HGLOBAL = *mut core::ffi::c_void;
type WPARAM = usize;
type LPARAM = isize;
type LRESULT = isize;
type UINT = u32;
type DWORD = u32;
type WORD = u16;
type BOOL = i32;
type COLORREF = DWORD;

const fn rgb(r: u8, g: u8, b: u8) -> COLORREF {
    (r as u32) | ((g as u32) << 8) | ((b as u32) << 16)
}

const WS_OVERLAPPEDWINDOW: DWORD = 0x00CF0000;
const WS_VISIBLE: DWORD = 0x10000000;
const WS_CHILD: DWORD = 0x40000000;
const WS_BORDER: DWORD = 0x00800000;
const WS_VSCROLL: DWORD = 0x00200000;
const WS_CLIPCHILDREN: DWORD = 0x02000000;

const BS_PUSHBUTTON: DWORD = 0x00000000;
const BS_OWNERDRAW: DWORD = 0x0000000B;

const ES_MULTILINE: DWORD = 0x0004;
const ES_AUTOVSCROLL: DWORD = 0x0040;
const ES_AUTOHSCROLL: DWORD = 0x0080;
const ES_WANTRETURN: DWORD = 0x1000;

const LBS_NOTIFY: DWORD = 0x0001;
const CBS_DROPDOWNLIST: DWORD = 0x0003;

const LVS_REPORT: DWORD = 0x0001;
const LVS_SINGLESEL: DWORD = 0x0004;
const LVS_SHOWSELALWAYS: DWORD = 0x0008;

const LVM_FIRST: UINT = 0x1000;
const LVM_SETBKCOLOR: UINT = LVM_FIRST + 1;
const LVM_GETITEMCOUNT: UINT = LVM_FIRST + 4;
const LVM_DELETEITEM: UINT = LVM_FIRST + 8;
const LVM_DELETEALLITEMS: UINT = LVM_FIRST + 9;
const LVM_SETTEXTCOLOR: UINT = LVM_FIRST + 36;
const LVM_SETTEXTBKCOLOR: UINT = LVM_FIRST + 38;
const LVM_SETEXTENDEDLISTVIEWSTYLE: UINT = LVM_FIRST + 54;
const LVM_INSERTITEMW: UINT = LVM_FIRST + 77;
const LVM_SETCOLUMNW: UINT = LVM_FIRST + 96;
const LVM_INSERTCOLUMNW: UINT = LVM_FIRST + 97;
const LVM_SETITEMTEXTW: UINT = LVM_FIRST + 116;

const LVS_EX_GRIDLINES: DWORD = 0x00000001;
const LVS_EX_FULLROWSELECT: DWORD = 0x00000020;
const LVS_EX_DOUBLEBUFFER: DWORD = 0x00010000;

const LVCF_FMT: UINT = 0x0001;
const LVCF_WIDTH: UINT = 0x0002;
const LVCF_TEXT: UINT = 0x0004;
const LVCFMT_LEFT: i32 = 0x0000;
const LVIF_TEXT: UINT = 0x0001;

const LB_ADDSTRING: UINT = 0x0180;
const LB_RESETCONTENT: UINT = 0x0184;
const LB_SETCURSEL: UINT = 0x0186;
const LB_GETCURSEL: UINT = 0x0188;
const LBN_SELCHANGE: WORD = 1;

const CB_ADDSTRING: UINT = 0x0143;
const CB_GETCURSEL: UINT = 0x0147;
const CB_RESETCONTENT: UINT = 0x014B;
const CB_SETCURSEL: UINT = 0x014E;
const CBN_SELCHANGE: WORD = 1;

const PBM_SETPOS: UINT = 0x0402;
const PBM_SETRANGE32: UINT = 0x0406;
const PBM_SETBARCOLOR: UINT = 0x0409;
const PBM_SETBKCOLOR: UINT = 0x2001;

const WM_CREATE: UINT = 0x0001;
const WM_DESTROY: UINT = 0x0002;
const WM_ERASEBKGND: UINT = 0x0014;
const WM_DRAWITEM: UINT = 0x002B;
const WM_SETFONT: UINT = 0x0030;
const WM_COMMAND: UINT = 0x0111;
const WM_TIMER: UINT = 0x0113;
const WM_CTLCOLOREDIT: UINT = 0x0133;
const WM_CTLCOLORLISTBOX: UINT = 0x0134;
const WM_CTLCOLORBTN: UINT = 0x0135;
const WM_CTLCOLORSTATIC: UINT = 0x0138;

const SW_SHOW: i32 = 5;
const IDC_ARROW: *const u16 = 32512 as *const u16;
const CF_UNICODETEXT: UINT = 13;
const GMEM_MOVEABLE: UINT = 0x0002;
const TRANSPARENT: i32 = 1;
const DT_CENTER: UINT = 0x0001;
const DT_VCENTER: UINT = 0x0004;
const DT_SINGLELINE: UINT = 0x0020;
const ODS_SELECTED: UINT = 0x0001;

#[repr(C)]
#[derive(Copy, Clone)]
struct RECT {
    left: i32,
    top: i32,
    right: i32,
    bottom: i32,
}

#[repr(C)]
struct DRAWITEMSTRUCT {
    ctl_type: UINT,
    ctl_id: UINT,
    item_id: UINT,
    item_action: UINT,
    item_state: UINT,
    hwnd_item: HWND,
    h_dc: HDC,
    rc_item: RECT,
    item_data: usize,
}

#[repr(C)]
struct WNDCLASSEXW {
    cb_size: UINT,
    style: UINT,
    lpfn_wnd_proc: Option<unsafe extern "system" fn(HWND, UINT, WPARAM, LPARAM) -> LRESULT>,
    cb_cls_extra: i32,
    cb_wnd_extra: i32,
    h_instance: HINSTANCE,
    h_icon: HICON,
    h_cursor: HCURSOR,
    hbr_background: HBRUSH,
    lpsz_menu_name: *const u16,
    lpsz_class_name: *const u16,
    h_icon_sm: HICON,
}

#[repr(C)]
struct POINT {
    x: i32,
    y: i32,
}

#[repr(C)]
struct MSG {
    hwnd: HWND,
    message: UINT,
    w_param: WPARAM,
    l_param: LPARAM,
    time: DWORD,
    pt: POINT,
}

#[repr(C)]
struct INITCOMMONCONTROLSEX {
    dw_size: DWORD,
    dw_icc: DWORD,
}

#[repr(C)]
struct LVCOLUMNW {
    mask: UINT,
    fmt: i32,
    cx: i32,
    psz_text: *mut u16,
    cch_text_max: i32,
    i_sub_item: i32,
    i_image: i32,
    i_order: i32,
    cx_min: i32,
    cx_default: i32,
    cx_ideal: i32,
}

#[repr(C)]
struct LVITEMW {
    mask: UINT,
    i_item: i32,
    i_sub_item: i32,
    state: UINT,
    state_mask: UINT,
    psz_text: *mut u16,
    cch_text_max: i32,
    i_image: i32,
    l_param: LPARAM,
    i_indent: i32,
    i_group_id: i32,
    c_columns: UINT,
    pu_columns: *mut UINT,
    pi_col_fmt: *mut i32,
    i_group: i32,
}

#[repr(C)]
struct PROCESS_MEMORY_COUNTERS {
    cb: DWORD,
    page_fault_count: DWORD,
    peak_working_set_size: usize,
    working_set_size: usize,
    quota_peak_paged_pool_usage: usize,
    quota_paged_pool_usage: usize,
    quota_peak_non_paged_pool_usage: usize,
    quota_non_paged_pool_usage: usize,
    pagefile_usage: usize,
    peak_pagefile_usage: usize,
}

#[link(name = "user32")]
extern "system" {
    fn RegisterClassExW(lpwcx: *const WNDCLASSEXW) -> WORD;
    fn CreateWindowExW(
        dw_ex_style: DWORD,
        lp_class_name: *const u16,
        lp_window_name: *const u16,
        dw_style: DWORD,
        x: i32,
        y: i32,
        n_width: i32,
        n_height: i32,
        h_wnd_parent: HWND,
        h_menu: HMENU,
        h_instance: HINSTANCE,
        lp_param: *mut core::ffi::c_void,
    ) -> HWND;
    fn ShowWindow(h_wnd: HWND, n_cmd_show: i32) -> BOOL;
    fn UpdateWindow(h_wnd: HWND) -> BOOL;
    fn InvalidateRect(h_wnd: HWND, lp_rect: *const RECT, b_erase: BOOL) -> BOOL;
    fn GetClientRect(h_wnd: HWND, lp_rect: *mut RECT) -> BOOL;
    fn FillRect(h_dc: HDC, lprc: *const RECT, hbr: HBRUSH) -> i32;
    fn FrameRect(h_dc: HDC, lprc: *const RECT, hbr: HBRUSH) -> i32;
    fn DrawTextW(h_dc: HDC, lpch_text: *const u16, cch_text: i32, lprc: *mut RECT, format: UINT) -> i32;
    fn GetMessageW(lp_msg: *mut MSG, h_wnd: HWND, w_msg_filter_min: UINT, w_msg_filter_max: UINT) -> BOOL;
    fn TranslateMessage(lp_msg: *const MSG) -> BOOL;
    fn DispatchMessageW(lp_msg: *const MSG) -> LRESULT;
    fn DefWindowProcW(h_wnd: HWND, msg: UINT, w_param: WPARAM, l_param: LPARAM) -> LRESULT;
    fn PostQuitMessage(n_exit_code: i32);
    fn LoadCursorW(h_instance: HINSTANCE, lp_cursor_name: *const u16) -> HCURSOR;
    fn SendMessageW(h_wnd: HWND, msg: UINT, w_param: WPARAM, l_param: LPARAM) -> LRESULT;
    fn SetWindowTextW(h_wnd: HWND, lp_string: *const u16) -> BOOL;
    fn GetWindowTextLengthW(h_wnd: HWND) -> i32;
    fn GetWindowTextW(h_wnd: HWND, lp_string: *mut u16, n_max_count: i32) -> i32;
    fn SetTimer(h_wnd: HWND, n_id_event: usize, u_elapse: UINT, lp_timer_func: *const core::ffi::c_void) -> usize;
    fn MessageBoxW(h_wnd: HWND, lp_text: *const u16, lp_caption: *const u16, u_type: UINT) -> i32;
    fn OpenClipboard(h_wnd_new_owner: HWND) -> BOOL;
    fn EmptyClipboard() -> BOOL;
    fn SetClipboardData(u_format: UINT, h_mem: HGLOBAL) -> HANDLE;
    fn CloseClipboard() -> BOOL;
}

#[link(name = "gdi32")]
extern "system" {
    fn CreateFontW(
        c_height: i32,
        c_width: i32,
        c_escapement: i32,
        c_orientation: i32,
        c_weight: i32,
        b_italic: DWORD,
        b_underline: DWORD,
        b_strike_out: DWORD,
        i_char_set: DWORD,
        i_out_precision: DWORD,
        i_clip_precision: DWORD,
        i_quality: DWORD,
        i_pitch_and_family: DWORD,
        psz_face_name: *const u16,
    ) -> HFONT;
    fn CreateSolidBrush(color: COLORREF) -> HBRUSH;
    fn SetBkMode(hdc: HDC, mode: i32) -> i32;
    fn SetBkColor(hdc: HDC, color: COLORREF) -> COLORREF;
    fn SetTextColor(hdc: HDC, color: COLORREF) -> COLORREF;
    fn SelectObject(hdc: HDC, h: *mut core::ffi::c_void) -> *mut core::ffi::c_void;
}

#[link(name = "kernel32")]
extern "system" {
    fn GetModuleHandleW(lp_module_name: *const u16) -> HINSTANCE;
    fn GetCurrentProcess() -> HANDLE;
    fn GlobalAlloc(u_flags: UINT, dw_bytes: usize) -> HGLOBAL;
    fn GlobalLock(h_mem: HGLOBAL) -> *mut core::ffi::c_void;
    fn GlobalUnlock(h_mem: HGLOBAL) -> BOOL;
}

#[link(name = "comctl32")]
extern "system" {
    fn InitCommonControlsEx(picce: *const INITCOMMONCONTROLSEX) -> BOOL;
}

#[link(name = "psapi")]
extern "system" {
    fn K32GetProcessMemoryInfo(process: HANDLE, ppsmem_counters: *mut PROCESS_MEMORY_COUNTERS, cb: DWORD) -> BOOL;
}

#[link(name = "shell32")]
extern "system" {
    fn ShellExecuteW(
        hwnd: HWND,
        lp_operation: *const u16,
        lp_file: *const u16,
        lp_parameters: *const u16,
        lp_directory: *const u16,
        n_show_cmd: i32,
    ) -> HINSTANCE;
}

#[link(name = "uxtheme")]
extern "system" {
    fn SetWindowTheme(hwnd: HWND, psz_sub_app_name: *const u16, psz_sub_id_list: *const u16) -> i32;
}

#[link(name = "dwmapi")]
extern "system" {
    fn DwmSetWindowAttribute(hwnd: HWND, dw_attribute: DWORD, pv_attribute: *const core::ffi::c_void, cb_attribute: DWORD) -> i32;
}

fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

unsafe fn set_text(hwnd: HWND, text: &str) {
    let w = wide(text);
    SetWindowTextW(hwnd, w.as_ptr());
}

unsafe fn get_text(hwnd: HWND) -> String {
    let len = GetWindowTextLengthW(hwnd);
    if len <= 0 {
        return String::new();
    }
    let mut buf = vec![0u16; (len + 1) as usize];
    let read = GetWindowTextW(hwnd, buf.as_mut_ptr(), len + 1);
    String::from_utf16_lossy(&buf[..read as usize])
}

unsafe fn get_ram_mb() -> f64 {
    let mut pmc: PROCESS_MEMORY_COUNTERS = zeroed();
    pmc.cb = size_of::<PROCESS_MEMORY_COUNTERS>() as DWORD;
    if K32GetProcessMemoryInfo(GetCurrentProcess(), &mut pmc, pmc.cb) != 0 {
        (pmc.working_set_size as f64) / (1024.0 * 1024.0)
    } else {
        0.0
    }
}

unsafe fn copy_to_clipboard(hwnd: HWND, text: &str) {
    let w = wide(text);
    let bytes = w.len() * 2;
    if OpenClipboard(hwnd) != 0 {
        EmptyClipboard();
        let h_mem = GlobalAlloc(GMEM_MOVEABLE, bytes);
        if !h_mem.is_null() {
            let ptr = GlobalLock(h_mem) as *mut u16;
            if !ptr.is_null() {
                std::ptr::copy_nonoverlapping(w.as_ptr(), ptr, w.len());
                GlobalUnlock(h_mem);
                SetClipboardData(CF_UNICODETEXT, h_mem);
            }
        }
        CloseClipboard();
    }
}

// ============================================================================
// CONTROL IDS
// ============================================================================
const ID_BTN_LANG: usize = 101;
const ID_BTN_THEME: usize = 102;
const ID_LIST_METHODS: usize = 104;
const ID_BTN_SAVE_METHOD: usize = 105;
const ID_BTN_DEL_METHOD: usize = 106;
const ID_BTN_RESET_METHODS: usize = 107;
const ID_BTN_ADD_QUEUE: usize = 108;
const ID_BTN_CLEAR_QUEUE: usize = 109;
const ID_CMB_MODE: usize = 110;
const ID_BTN_START: usize = 111;
const ID_BTN_STOP: usize = 112;
const ID_BTN_COPY_URI: usize = 113;
const ID_BTN_COPY_RAW: usize = 114;
const ID_BTN_OPEN_FOLDER: usize = 115;
const ID_CMB_FILTER: usize = 116;

const TIMER_UI_POLL: usize = 1;
const TIMER_RAM: usize = 2;

const MAX_UI_ROWS: usize = 400;

// DARK & LIGHT THEME PALETTES
const CLR_DARK_BG: COLORREF = rgb(11, 15, 23);         // #0B0F17 Deep Black-Slate
const CLR_DARK_PANEL: COLORREF = rgb(17, 24, 39);      // #111827 Card/Input
const CLR_DARK_TEXT: COLORREF = rgb(241, 245, 249);    // #F1F5F9 Crisp White
const CLR_DARK_ACCENT_TEXT: COLORREF = rgb(96, 165, 250); // #60A5FA Ice Blue
const CLR_DARK_BORDER: COLORREF = rgb(51, 65, 85);     // #334155 Slate Border

const CLR_LIGHT_BG: COLORREF = rgb(241, 245, 249);
const CLR_LIGHT_PANEL: COLORREF = rgb(255, 255, 255);
const CLR_LIGHT_TEXT: COLORREF = rgb(15, 23, 42);

struct AppState {
    lang_fa: bool,
    dark_mode: bool,
    methods: Vec<ScanMethod>,
    selected_method: usize,
    rules_queue: Vec<TargetRule>,
    proxies: Vec<ProxyRecord>,
    stop_flag: Arc<AtomicBool>,
    ui_rx: Option<mpsc::Receiver<UiEvent>>,

    hwnd_main: HWND,
    hfont_ui: HFONT,
    hfont_bold: HFONT,
    hfont_mono: HFONT,

    hbr_dark_bg: HBRUSH,
    hbr_dark_panel: HBRUSH,
    hbr_dark_border: HBRUSH,
    hbr_light_bg: HBRUSH,
    hbr_light_panel: HBRUSH,
    hbr_btn_start: HBRUSH,
    hbr_btn_stop: HBRUSH,
    hbr_btn_copy: HBRUSH,
    hbr_btn_dark: HBRUSH,
    hbr_btn_light: HBRUSH,

    lbl_header: HWND,
    lbl_ram: HWND,
    btn_theme: HWND,
    btn_lang: HWND,

    lbl_methods_sec: HWND,
    list_methods: HWND,
    lbl_m_name: HWND,
    edt_m_name: HWND,
    lbl_m_ports: HWND,
    edt_m_ports: HWND,
    btn_save_m: HWND,
    btn_del_m: HWND,
    btn_reset_m: HWND,

    lbl_targets_sec: HWND,
    lbl_targets: HWND,
    edt_targets: HWND,
    btn_add_q: HWND,
    btn_clear_q: HWND,
    lbl_queue_cnt: HWND,

    lbl_mode: HWND,
    cmb_mode: HWND,
    lbl_interval: HWND,
    edt_interval: HWND,
    lbl_rounds: HWND,
    edt_rounds: HWND,
    lbl_p_conc: HWND,
    edt_p_conc: HWND,
    lbl_x_conc: HWND,
    edt_x_conc: HWND,
    lbl_timeout: HWND,
    edt_timeout: HWND,

    btn_start: HWND,
    btn_stop: HWND,
    btn_copy_uri: HWND,
    btn_copy_raw: HWND,
    btn_open_dir: HWND,

    progress_bar: HWND,
    lbl_status: HWND,

    lbl_proxies_hdr: HWND,
    cmb_filter: HWND,
    lv_proxies: HWND,
    lbl_ports_hdr: HWND,
    lv_ports: HWND,
}

static mut APP: Option<AppState> = None;

unsafe fn create_ctrl(
    class: &str,
    text: &str,
    style: DWORD,
    x: i32,
    y: i32,
    w: i32,
    h: i32,
    parent: HWND,
    id: usize,
    font: HFONT,
) -> HWND {
    let cls_w = wide(class);
    let txt_w = wide(text);
    let hwnd = CreateWindowExW(
        0,
        cls_w.as_ptr(),
        txt_w.as_ptr(),
        WS_VISIBLE | WS_CHILD | style,
        x,
        y,
        w,
        h,
        parent,
        id as HMENU,
        GetModuleHandleW(null()),
        null_mut(),
    );
    if !font.is_null() {
        SendMessageW(hwnd, WM_SETFONT, font as WPARAM, 1);
    }
    hwnd
}

unsafe fn lv_insert_col(lv: HWND, idx: i32, width: i32, text: &str) {
    let mut txt = wide(text);
    let mut col: LVCOLUMNW = zeroed();
    col.mask = LVCF_FMT | LVCF_WIDTH | LVCF_TEXT;
    col.fmt = LVCFMT_LEFT;
    col.cx = width;
    col.psz_text = txt.as_mut_ptr();
    SendMessageW(lv, LVM_INSERTCOLUMNW, idx as WPARAM, (&col as *const LVCOLUMNW) as LPARAM);
}

unsafe fn lv_set_col_text(lv: HWND, idx: i32, text: &str) {
    let mut txt = wide(text);
    let mut col: LVCOLUMNW = zeroed();
    col.mask = LVCF_TEXT;
    col.psz_text = txt.as_mut_ptr();
    SendMessageW(lv, LVM_SETCOLUMNW, idx as WPARAM, (&col as *const LVCOLUMNW) as LPARAM);
}

unsafe fn lv_add_row(lv: HWND, cols: &[String]) {
    let count = SendMessageW(lv, LVM_GETITEMCOUNT, 0, 0) as usize;
    if count >= MAX_UI_ROWS {
        SendMessageW(lv, LVM_DELETEITEM, 0, 0);
    }
    let row_idx = SendMessageW(lv, LVM_GETITEMCOUNT, 0, 0) as i32;
    let mut first = wide(cols.first().map(|s| s.as_str()).unwrap_or(""));
    let mut item: LVITEMW = zeroed();
    item.mask = LVIF_TEXT;
    item.i_item = row_idx;
    item.i_sub_item = 0;
    item.psz_text = first.as_mut_ptr();
    let inserted = SendMessageW(lv, LVM_INSERTITEMW, 0, (&item as *const LVITEMW) as LPARAM) as i32;

    for (sub_idx, text) in cols.iter().enumerate().skip(1) {
        let mut w = wide(text);
        let mut sub: LVITEMW = zeroed();
        sub.i_sub_item = sub_idx as i32;
        sub.psz_text = w.as_mut_ptr();
        SendMessageW(lv, LVM_SETITEMTEXTW, inserted as WPARAM, (&sub as *const LVITEMW) as LPARAM);
    }
}

unsafe fn apply_theme(app: &mut AppState) {
    let dark_val: BOOL = if app.dark_mode { 1 } else { 0 };
    // Set Windows 10/11 Title Bar to Dark Mode (attribute 20 = DWMWA_USE_IMMERSIVE_DARK_MODE)
    DwmSetWindowAttribute(
        app.hwnd_main,
        20,
        &dark_val as *const BOOL as *const core::ffi::c_void,
        size_of::<BOOL>() as DWORD,
    );

    let (lv_bg, lv_fg) = if app.dark_mode {
        (CLR_DARK_PANEL, CLR_DARK_TEXT)
    } else {
        (CLR_LIGHT_PANEL, CLR_LIGHT_TEXT)
    };

    let theme_name = if app.dark_mode {
        wide("DarkMode_Explorer")
    } else {
        wide("Explorer")
    };

    for &lv in &[app.lv_proxies, app.lv_ports] {
        SetWindowTheme(lv, theme_name.as_ptr(), null());
        SendMessageW(lv, LVM_SETBKCOLOR, 0, lv_bg as LPARAM);
        SendMessageW(lv, LVM_SETTEXTBKCOLOR, 0, lv_bg as LPARAM);
        SendMessageW(lv, LVM_SETTEXTCOLOR, 0, lv_fg as LPARAM);
    }

    for &ctrl in &[app.list_methods, app.edt_targets, app.cmb_mode, app.cmb_filter] {
        SetWindowTheme(ctrl, theme_name.as_ptr(), null());
    }

    SendMessageW(
        app.progress_bar,
        PBM_SETBKCOLOR,
        0,
        (if app.dark_mode { CLR_DARK_PANEL } else { CLR_LIGHT_PANEL }) as LPARAM,
    );
    SendMessageW(app.progress_bar, PBM_SETBARCOLOR, 0, rgb(16, 185, 129) as LPARAM);

    let theme_btn_txt = if app.lang_fa {
        if app.dark_mode { "☀️ تم روشن" } else { "🌙 تم مشکی" }
    } else if app.dark_mode {
        "☀️ Light Theme"
    } else {
        "🌙 Dark Theme"
    };
    set_text(app.btn_theme, theme_btn_txt);

    InvalidateRect(app.hwnd_main, null(), 1);
}

unsafe fn refresh_methods_list(app: &mut AppState) {
    SendMessageW(app.list_methods, LB_RESETCONTENT, 0, 0);
    for m in &app.methods {
        let name = if app.lang_fa { &m.name_fa } else { &m.name_en };
        let unit = if app.lang_fa { "پورت" } else { "ports" };
        let line = format!("{}  [{} {}]", name, m.port_count(), unit);
        let w = wide(&line);
        SendMessageW(app.list_methods, LB_ADDSTRING, 0, w.as_ptr() as LPARAM);
    }
    if !app.methods.is_empty() {
        app.selected_method = app.selected_method.min(app.methods.len() - 1);
        SendMessageW(app.list_methods, LB_SETCURSEL, app.selected_method, 0);
        let m = &app.methods[app.selected_method];
        set_text(app.edt_m_name, if app.lang_fa { &m.name_fa } else { &m.name_en });
        set_text(app.edt_m_ports, &m.ports);
    }
}

unsafe fn refresh_proxies_table(app: &mut AppState) {
    SendMessageW(app.lv_proxies, LVM_DELETEALLITEMS, 0, 0);
    let flt_idx = SendMessageW(app.cmb_filter, CB_GETCURSEL, 0, 0);

    let mut row_num = 0;
    for p in &app.proxies {
        match flt_idx {
            1 if p.is_flapping() => continue,
            2 if !p.is_flapping() => continue,
            3 if !p.online => continue,
            _ => {}
        }
        row_num += 1;
        let state_str = if p.online {
            if app.lang_fa { "🟢 وصل (Online)" } else { "🟢 Online" }
        } else {
            if app.lang_fa { "🔴 قطع (Offline)" } else { "🔴 Offline" }
        };
        let stab_str = if p.is_flapping() {
            if app.lang_fa {
                format!("🟡 نوسانی ({} بار قطع/وصل)", p.flaps)
            } else {
                format!("🟡 Flapping ({}x)", p.flaps)
            }
        } else if app.lang_fa {
            "🟢 پایدار (100%)".to_string()
        } else {
            "🟢 Stable (100%)".to_string()
        };

        let cols = vec![
            row_num.to_string(),
            p.proxy_str(),
            p.proto.to_uppercase(),
            p.exit_ip.clone(),
            state_str.to_string(),
            stab_str,
            format!("{}/{} ({}%)", p.checks_up, p.checks_total, p.uptime_pct()),
            format!("{} ms", p.avg_ms),
            p.method.clone(),
        ];
        lv_add_row(app.lv_proxies, &cols);
    }
}

unsafe fn apply_language(app: &mut AppState) {
    let fa = app.lang_fa;
    set_text(
        app.hwnd_main,
        if fa {
            "NETworkManager Pro v4.1 (Rust Native) — پورت اسکنر فوق سریع و مانیتور پراکسی (تم مشکی)"
        } else {
            "NETworkManager Pro v4.1 (Rust Native) — Ultra-Fast Port Scanner & Recurring Proxy Monitor"
        },
    );
    set_text(
        app.lbl_header,
        if fa {
            "🛡️ NETworkManager Pro v4.1 — نسخه بومی Rust (فوق سریع + کم‌مصرف + ذخیره مستقیم در پوشه output)"
        } else {
            "🛡️ NETworkManager Pro v4.1 — Native Rust Engine (Ultra-Low RAM + Direct Disk Streaming)"
        },
    );
    set_text(app.btn_lang, if fa { "🌐 Language: English" } else { "🌐 زبان: فارسی" });

    let theme_btn_txt = if fa {
        if app.dark_mode { "☀️ تم روشن" } else { "🌙 تم مشکی" }
    } else if app.dark_mode {
        "☀️ Light Theme"
    } else {
        "🌙 Dark Theme"
    };
    set_text(app.btn_theme, theme_btn_txt);

    set_text(
        app.lbl_methods_sec,
        if fa { "⚙️ متودهای اسکن پورت (Profiles)" } else { "⚙️ Port Scan Methods (Profiles)" },
    );
    set_text(app.lbl_m_name, if fa { "نام متود:" } else { "Method Name:" });
    set_text(
        app.lbl_m_ports,
        if fa { "پورت‌ها یا رنج (مثلاً 22 443 80 یا 1-1000):" } else { "Ports or Range (e.g. 22 443 80 or 1-1000):" },
    );
    set_text(app.btn_save_m, if fa { "💾 ذخیره متود جدید" } else { "💾 Save New Method" });
    set_text(app.btn_del_m, if fa { "🗑 حذف متود انتخابی" } else { "🗑 Delete Selected" });
    set_text(app.btn_reset_m, if fa { "↺ بازنشانی پیش‌فرض" } else { "↺ Reset Defaults" });

    set_text(
        app.lbl_targets_sec,
        if fa {
            "🎯 تعریف آی‌پی / رنج آی‌پی / IP:Port، حالت تکرار و تنظیمات موتور"
        } else {
            "🎯 Target IP / Range / IP:Port, Recurring Mode & Engine Settings"
        },
    );
    set_text(
        app.lbl_targets,
        if fa {
            "آدرس IP، رنج (192.168.1.1-50 یا CIDR /24) یا لیست IP:Port (هر خط یک مورد):"
        } else {
            "Target IP, Range (192.168.1.1-50 or CIDR /24) or IP:Port list (one per line):"
        },
    );
    set_text(app.btn_add_q, if fa { "➕ افزودن با متود به صف" } else { "➕ Add with Method to Queue" });
    set_text(app.btn_clear_q, if fa { "پاک کردن صف" } else { "Clear Queue" });
    set_text(
        app.lbl_queue_cnt,
        &if fa {
            format!("صف اهداف: {} قانون", app.rules_queue.len())
        } else {
            format!("Queue: {} rules", app.rules_queue.len())
        },
    );

    set_text(app.lbl_mode, if fa { "حالت اجرای عملیات (Scan Mode):" } else { "Scan Execution Mode:" });
    let cur_mode = SendMessageW(app.cmb_mode, CB_GETCURSEL, 0, 0).max(0);
    SendMessageW(app.cmb_mode, CB_RESETCONTENT, 0, 0);
    let modes = if fa {
        [
            "۱. دو مرحله‌ای هوشمند (اسکن پورت با متود ← تست خودکار پراکسی و اینترنت)",
            "۲. تست تکرار شونده (مانیتورینگ هر N ثانیه برای شکار پراکسی‌های نوسانی/قطع و وصل‌شونده)",
            "۳. فقط مرحله ۱ (اسکن سریع پورت‌های باز TCP و بنر سرویس)",
            "۴. فقط مرحله ۲ (تست مستقیم لیست IP:Port برای پراکسی و اینترنت)",
        ]
    } else {
        [
            "1. Smart 2-Stage (Port Scan with Method -> Auto Proxy & Internet Check)",
            "2. Recurring Proxy Monitor (Every N sec to catch intermittent/flapping proxies)",
            "3. Stage 1 Only (Fast TCP Open Port Scanner & Banner Grabber)",
            "4. Stage 2 Only (Direct IP:Port Proxy & Internet Verifier)",
        ]
    };
    for m in modes {
        let w = wide(m);
        SendMessageW(app.cmb_mode, CB_ADDSTRING, 0, w.as_ptr() as LPARAM);
    }
    SendMessageW(app.cmb_mode, CB_SETCURSEL, cur_mode as WPARAM, 0);

    set_text(app.lbl_interval, if fa { "فاصله تکرار (ثانیه):" } else { "Interval (sec):" });
    set_text(app.lbl_rounds, if fa { "حداکثر دور (0=بی‌نهایت):" } else { "Max Rounds (0=Inf):" });
    set_text(app.lbl_p_conc, if fa { "همزمانی اسکن پورت:" } else { "Port Workers:" });
    set_text(app.lbl_x_conc, if fa { "همزمانی تست پراکسی:" } else { "Proxy Workers:" });
    set_text(app.lbl_timeout, if fa { "تایم‌اوت پورت (ms):" } else { "Port Timeout (ms):" });

    set_text(app.btn_start, if fa { "🚀 شروع اسکن و تست (Start)" } else { "🚀 Start Scan & Test" });
    set_text(app.btn_stop, if fa { "⏹ توقف عملیات (Stop)" } else { "⏹ Stop Operation" });
    set_text(app.btn_copy_uri, if fa { "📋 کپی پراکسی‌ها (type://ip:port)" } else { "📋 Copy (type://ip:port)" });
    set_text(app.btn_copy_raw, if fa { "📋 کپی خام (ip:port)" } else { "📋 Copy Raw (ip:port)" });
    set_text(app.btn_open_dir, if fa { "📂 پوشه خروجی (output)" } else { "📂 Open /output Folder" });

    set_text(
        app.lbl_proxies_hdr,
        if fa {
            "🌐 جدول ۱: پراکسی‌های فعال دارای دسترسی اینترنت (پایدار و نوسانی)"
        } else {
            "🌐 Table 1: Verified Internet Proxies (Stable & Intermittent/Flapping)"
        },
    );
    set_text(
        app.lbl_ports_hdr,
        if fa {
            "🔓 جدول ۲: پورت‌های باز شناسایی‌شده در مرحله اول (ذخیره خودکار در output/open_ports.txt)"
        } else {
            "🔓 Table 2: Discovered Open TCP Ports (Auto-saved to output/open_ports.txt)"
        },
    );

    let cur_flt = SendMessageW(app.cmb_filter, CB_GETCURSEL, 0, 0).max(0);
    SendMessageW(app.cmb_filter, CB_RESETCONTENT, 0, 0);
    let flts = if fa {
        [
            "فیلتر: همه پراکسی‌ها",
            "🟢 فقط پایدارها (100% Stable)",
            "🟡 فقط نوسانی‌ها (قطع و وصل‌شونده)",
            "⚡ فقط وصل‌های دور آخر (Online)",
        ]
    } else {
        [
            "Filter: All Proxies",
            "🟢 Stable Only (100%)",
            "🟡 Intermittent / Flapping Only",
            "⚡ Currently Online Only",
        ]
    };
    for f in flts {
        let w = wide(f);
        SendMessageW(app.cmb_filter, CB_ADDSTRING, 0, w.as_ptr() as LPARAM);
    }
    SendMessageW(app.cmb_filter, CB_SETCURSEL, cur_flt as WPARAM, 0);

    let p_headers = if fa {
        ["#", "پراکسی (IP:Port)", "پروتکل", "آی‌پی خروجی (Exit IP)", "وضعیت دور آخر", "پایداری / نوسان", "آپتایم دورها", "پینگ", "متود اسکن"]
    } else {
        ["#", "Proxy (IP:Port)", "Protocol", "Exit IP", "Latest State", "Stability / Flap", "Uptime (Rounds)", "Ping", "Method"]
    };
    for (i, h) in p_headers.iter().enumerate() {
        lv_set_col_text(app.lv_proxies, i as i32, h);
    }

    let o_headers = if fa {
        ["#", "هدف (IP:Port)", "آی‌پی", "پورت", "پینگ TCP", "سرویس", "بنر دریافتی (Banner)", "متود اسکن"]
    } else {
        ["#", "Target (IP:Port)", "IP", "Port", "TCP Ping", "Service", "Service Banner", "Method"]
    };
    for (i, h) in o_headers.iter().enumerate() {
        lv_set_col_text(app.lv_ports, i as i32, h);
    }

    refresh_methods_list(app);
    refresh_proxies_table(app);
    InvalidateRect(app.hwnd_main, null(), 1);
}

unsafe fn trigger_start_scan(app: &mut AppState) {
    app.stop_flag.store(true, Ordering::Relaxed);
    app.stop_flag = Arc::new(AtomicBool::new(false));
    app.proxies.clear();
    SendMessageW(app.lv_proxies, LVM_DELETEALLITEMS, 0, 0);
    SendMessageW(app.lv_ports, LVM_DELETEALLITEMS, 0, 0);

    let rules = if !app.rules_queue.is_empty() {
        app.rules_queue.clone()
    } else {
        let raw_t = get_text(app.edt_targets);
        let m = app.methods.get(app.selected_method).cloned().unwrap_or_else(|| default_methods()[0].clone());
        let label = if app.lang_fa { m.name_fa.clone() } else { m.name_en.clone() };
        vec![TargetRule {
            target_input: raw_t,
            ports_spec: m.ports,
            method_label: label,
        }]
    };

    let total = count_total_targets(&rules);
    if total == 0 {
        let msg = if app.lang_fa {
            "لطفاً حداقل یک آدرس IP، رنج آی‌پی یا IP:Port معتبر در کادر ورودی وارد کنید."
        } else {
            "Please enter at least one valid IP, IP range, or IP:Port."
        };
        let w_msg = wide(msg);
        let w_cap = wide("NETworkManager Pro");
        MessageBoxW(app.hwnd_main, w_msg.as_ptr(), w_cap.as_ptr(), 0x30);
        return;
    }

    let mode_idx = SendMessageW(app.cmb_mode, CB_GETCURSEL, 0, 0);
    let mode = match mode_idx {
        1 => ScanMode::RecurringMonitor,
        2 => ScanMode::PortScanOnly,
        3 => ScanMode::ProxyOnly,
        _ => ScanMode::SmartPipeline,
    };

    let interval_sec = get_text(app.edt_interval).trim().parse::<u32>().unwrap_or(10).max(2);
    let max_rounds = get_text(app.edt_rounds).trim().parse::<u32>().unwrap_or(0);
    let p_conc = get_text(app.edt_p_conc).trim().parse::<usize>().unwrap_or(400).clamp(4, 1000);
    let x_conc = get_text(app.edt_x_conc).trim().parse::<usize>().unwrap_or(100).clamp(4, 400);
    let port_to = get_text(app.edt_timeout).trim().parse::<u64>().unwrap_or(1500).clamp(200, 10000);

    let cfg = ScanConfig {
        rules,
        mode,
        recurring_interval_sec: interval_sec,
        recurring_max_rounds: max_rounds,
        port_concurrency: p_conc,
        proxy_concurrency: x_conc,
        port_timeout_ms: port_to,
        proxy_timeout_ms: 4200,
        skip_ssh: true,
    };

    let (tx, rx) = mpsc::channel();
    app.ui_rx = Some(rx);
    let stop_clone = Arc::clone(&app.stop_flag);

    thread::spawn(move || {
        run_pipeline(cfg, stop_clone, tx);
    });
}

unsafe extern "system" fn wnd_proc(hwnd: HWND, msg: UINT, w_param: WPARAM, l_param: LPARAM) -> LRESULT {
    match msg {
        WM_CREATE => {
            let font_name = wide("Segoe UI");
            let mono_name = wide("Consolas");
            let hfont_ui = CreateFontW(-13, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, font_name.as_ptr());
            let hfont_bold = CreateFontW(-14, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 5, 0, font_name.as_ptr());
            let hfont_mono = CreateFontW(-13, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, mono_name.as_ptr());

            let hbr_dark_bg = CreateSolidBrush(CLR_DARK_BG);
            let hbr_dark_panel = CreateSolidBrush(CLR_DARK_PANEL);
            let hbr_dark_border = CreateSolidBrush(CLR_DARK_BORDER);
            let hbr_light_bg = CreateSolidBrush(CLR_LIGHT_BG);
            let hbr_light_panel = CreateSolidBrush(CLR_LIGHT_PANEL);

            let hbr_btn_start = CreateSolidBrush(rgb(37, 99, 235));   // Royal Blue
            let hbr_btn_stop = CreateSolidBrush(rgb(220, 38, 38));    // Crimson Red
            let hbr_btn_copy = CreateSolidBrush(rgb(5, 150, 105));    // Emerald Green
            let hbr_btn_dark = CreateSolidBrush(rgb(30, 41, 59));     // Dark Slate Button
            let hbr_btn_light = CreateSolidBrush(rgb(226, 232, 240)); // Light Button

            // Top Header Bar (No Demo Buttons! Clean Theme + Language Switcher)
            let lbl_header = create_ctrl("STATIC", "", 0, 14, 10, 720, 26, hwnd, 0, hfont_bold);
            let lbl_ram = create_ctrl("STATIC", "RAM: 4.5 MB", 0, 845, 12, 115, 24, hwnd, 0, hfont_bold);
            let btn_theme = create_ctrl("BUTTON", "", BS_OWNERDRAW, 970, 8, 135, 28, hwnd, ID_BTN_THEME, hfont_bold);
            let btn_lang = create_ctrl("BUTTON", "", BS_OWNERDRAW, 1115, 8, 140, 28, hwnd, ID_BTN_LANG, hfont_bold);

            // Left Sidebar: Methods
            let lbl_methods_sec = create_ctrl("STATIC", "", 0, 16, 46, 300, 22, hwnd, 0, hfont_bold);
            let list_methods = create_ctrl(
                "LISTBOX",
                "",
                LBS_NOTIFY | WS_BORDER | WS_VSCROLL,
                16,
                70,
                298,
                125,
                hwnd,
                ID_LIST_METHODS,
                hfont_ui,
            );
            let lbl_m_name = create_ctrl("STATIC", "", 0, 16, 198, 298, 18, hwnd, 0, hfont_ui);
            let edt_m_name = create_ctrl("EDIT", "", WS_BORDER | ES_AUTOHSCROLL, 16, 217, 298, 24, hwnd, 0, hfont_ui);
            let lbl_m_ports = create_ctrl("STATIC", "", 0, 16, 246, 298, 18, hwnd, 0, hfont_ui);
            let edt_m_ports = create_ctrl("EDIT", "", WS_BORDER | ES_AUTOHSCROLL, 16, 265, 298, 24, hwnd, 0, hfont_mono);
            let btn_save_m = create_ctrl("BUTTON", "", BS_OWNERDRAW, 16, 296, 145, 28, hwnd, ID_BTN_SAVE_METHOD, hfont_bold);
            let btn_del_m = create_ctrl("BUTTON", "", BS_OWNERDRAW, 169, 296, 145, 28, hwnd, ID_BTN_DEL_METHOD, hfont_ui);
            let btn_reset_m = create_ctrl("BUTTON", "", BS_OWNERDRAW, 16, 328, 298, 26, hwnd, ID_BTN_RESET_METHODS, hfont_ui);

            // Right Panel: Targets & Mode
            let lbl_targets_sec = create_ctrl("STATIC", "", 0, 340, 46, 900, 22, hwnd, 0, hfont_bold);
            let lbl_targets = create_ctrl("STATIC", "", 0, 340, 70, 435, 18, hwnd, 0, hfont_ui);
            let edt_targets = create_ctrl(
                "EDIT",
                "",
                WS_BORDER | WS_VSCROLL | ES_MULTILINE | ES_AUTOVSCROLL | ES_WANTRETURN,
                340,
                92,
                435,
                115,
                hwnd,
                0,
                hfont_mono,
            );
            let btn_add_q = create_ctrl("BUTTON", "", BS_OWNERDRAW, 340, 214, 195, 28, hwnd, ID_BTN_ADD_QUEUE, hfont_ui);
            let btn_clear_q = create_ctrl("BUTTON", "", BS_OWNERDRAW, 542, 214, 105, 28, hwnd, ID_BTN_CLEAR_QUEUE, hfont_ui);
            let lbl_queue_cnt = create_ctrl("STATIC", "Queue: 0", 0, 656, 219, 120, 20, hwnd, 0, hfont_bold);

            // Mode & Concurrency settings
            let lbl_mode = create_ctrl("STATIC", "", 0, 790, 70, 450, 18, hwnd, 0, hfont_ui);
            let cmb_mode = create_ctrl("COMBOBOX", "", CBS_DROPDOWNLIST | WS_VSCROLL, 790, 92, 460, 140, hwnd, ID_CMB_MODE, hfont_ui);

            let lbl_interval = create_ctrl("STATIC", "", 0, 790, 128, 140, 18, hwnd, 0, hfont_ui);
            let edt_interval = create_ctrl("EDIT", "10", WS_BORDER | ES_AUTOHSCROLL, 935, 125, 65, 23, hwnd, 0, hfont_mono);
            let lbl_rounds = create_ctrl("STATIC", "", 0, 1015, 128, 155, 18, hwnd, 0, hfont_ui);
            let edt_rounds = create_ctrl("EDIT", "0", WS_BORDER | ES_AUTOHSCROLL, 1175, 125, 70, 23, hwnd, 0, hfont_mono);

            let lbl_p_conc = create_ctrl("STATIC", "", 0, 790, 160, 140, 18, hwnd, 0, hfont_ui);
            let edt_p_conc = create_ctrl("EDIT", "400", WS_BORDER | ES_AUTOHSCROLL, 935, 157, 65, 23, hwnd, 0, hfont_mono);
            let lbl_x_conc = create_ctrl("STATIC", "", 0, 1015, 160, 155, 18, hwnd, 0, hfont_ui);
            let edt_x_conc = create_ctrl("EDIT", "100", WS_BORDER | ES_AUTOHSCROLL, 1175, 157, 70, 23, hwnd, 0, hfont_mono);

            let lbl_timeout = create_ctrl("STATIC", "", 0, 790, 192, 140, 18, hwnd, 0, hfont_ui);
            let edt_timeout = create_ctrl("EDIT", "1500", WS_BORDER | ES_AUTOHSCROLL, 935, 189, 65, 23, hwnd, 0, hfont_mono);

            // Action Buttons
            let btn_start = create_ctrl("BUTTON", "", BS_OWNERDRAW, 340, 254, 205, 34, hwnd, ID_BTN_START, hfont_bold);
            let btn_stop = create_ctrl("BUTTON", "", BS_OWNERDRAW, 553, 254, 140, 34, hwnd, ID_BTN_STOP, hfont_bold);
            let btn_copy_uri = create_ctrl("BUTTON", "", BS_OWNERDRAW, 702, 254, 210, 34, hwnd, ID_BTN_COPY_URI, hfont_bold);
            let btn_copy_raw = create_ctrl("BUTTON", "", BS_OWNERDRAW, 920, 254, 155, 34, hwnd, ID_BTN_COPY_RAW, hfont_ui);
            let btn_open_dir = create_ctrl("BUTTON", "", BS_OWNERDRAW, 1083, 254, 168, 34, hwnd, ID_BTN_OPEN_FOLDER, hfont_ui);

            // Progress bar & Status
            let progress_bar = create_ctrl("msctls_progress32", "", WS_BORDER, 340, 298, 910, 18, hwnd, 0, null_mut());
            SendMessageW(progress_bar, PBM_SETRANGE32, 0, 100);
            let lbl_status = create_ctrl("STATIC", "Ready.", 0, 340, 322, 910, 22, hwnd, 0, hfont_bold);

            // Table 1: Verified Proxies
            let lbl_proxies_hdr = create_ctrl("STATIC", "", 0, 16, 372, 820, 22, hwnd, 0, hfont_bold);
            let cmb_filter = create_ctrl("COMBOBOX", "", CBS_DROPDOWNLIST | WS_VSCROLL, 975, 368, 280, 140, hwnd, ID_CMB_FILTER, hfont_ui);

            let lv_proxies = create_ctrl(
                "SysListView32",
                "",
                WS_BORDER | LVS_REPORT | LVS_SINGLESEL | LVS_SHOWSELALWAYS,
                14,
                396,
                1242,
                220,
                hwnd,
                0,
                hfont_mono,
            );
            SendMessageW(
                lv_proxies,
                LVM_SETEXTENDEDLISTVIEWSTYLE,
                0,
                (LVS_EX_FULLROWSELECT | LVS_EX_GRIDLINES | LVS_EX_DOUBLEBUFFER) as LPARAM,
            );
            let p_widths = [45, 165, 85, 135, 130, 195, 145, 95, 220];
            for (i, &w) in p_widths.iter().enumerate() {
                lv_insert_col(lv_proxies, i as i32, w, "");
            }

            // Table 2: Discovered Open Ports
            let lbl_ports_hdr = create_ctrl("STATIC", "", 0, 16, 624, 1100, 20, hwnd, 0, hfont_bold);
            let lv_ports = create_ctrl(
                "SysListView32",
                "",
                WS_BORDER | LVS_REPORT | LVS_SINGLESEL | LVS_SHOWSELALWAYS,
                14,
                646,
                1242,
                165,
                hwnd,
                0,
                hfont_mono,
            );
            SendMessageW(
                lv_ports,
                LVM_SETEXTENDEDLISTVIEWSTYLE,
                0,
                (LVS_EX_FULLROWSELECT | LVS_EX_GRIDLINES | LVS_EX_DOUBLEBUFFER) as LPARAM,
            );
            let o_widths = [45, 175, 135, 80, 100, 135, 320, 220];
            for (i, &w) in o_widths.iter().enumerate() {
                lv_insert_col(lv_ports, i as i32, w, "");
            }

            let methods = load_methods();
            APP = Some(AppState {
                lang_fa: true,
                dark_mode: true, // Default to Black/Dark Theme!
                methods,
                selected_method: 1,
                rules_queue: Vec::new(),
                proxies: Vec::new(),
                stop_flag: Arc::new(AtomicBool::new(false)),
                ui_rx: None,
                hwnd_main: hwnd,
                hfont_ui,
                hfont_bold,
                hfont_mono,
                hbr_dark_bg,
                hbr_dark_panel,
                hbr_dark_border,
                hbr_light_bg,
                hbr_light_panel,
                hbr_btn_start,
                hbr_btn_stop,
                hbr_btn_copy,
                hbr_btn_dark,
                hbr_btn_light,
                lbl_header,
                lbl_ram,
                btn_theme,
                btn_lang,
                lbl_methods_sec,
                list_methods,
                lbl_m_name,
                edt_m_name,
                lbl_m_ports,
                edt_m_ports,
                btn_save_m,
                btn_del_m,
                btn_reset_m,
                lbl_targets_sec,
                lbl_targets,
                edt_targets,
                btn_add_q,
                btn_clear_q,
                lbl_queue_cnt,
                lbl_mode,
                cmb_mode,
                lbl_interval,
                edt_interval,
                lbl_rounds,
                edt_rounds,
                lbl_p_conc,
                edt_p_conc,
                lbl_x_conc,
                edt_x_conc,
                lbl_timeout,
                edt_timeout,
                btn_start,
                btn_stop,
                btn_copy_uri,
                btn_copy_raw,
                btn_open_dir,
                progress_bar,
                lbl_status,
                lbl_proxies_hdr,
                cmb_filter,
                lv_proxies,
                lbl_ports_hdr,
                lv_ports,
            });

            if let Some(ref mut app) = APP {
                apply_theme(app);
                apply_language(app);
            }

            SetTimer(hwnd, TIMER_UI_POLL, 80, null());
            SetTimer(hwnd, TIMER_RAM, 1200, null());
            0
        }

        WM_ERASEBKGND => {
            if let Some(ref app) = APP {
                let hdc = w_param as HDC;
                let mut rc: RECT = zeroed();
                GetClientRect(hwnd, &mut rc);
                FillRect(
                    hdc,
                    &rc,
                    if app.dark_mode { app.hbr_dark_bg } else { app.hbr_light_bg },
                );
                return 1;
            }
            DefWindowProcW(hwnd, msg, w_param, l_param)
        }

        WM_CTLCOLORSTATIC => {
            if let Some(ref app) = APP {
                let hdc = w_param as HDC;
                let ctrl = l_param as HWND;
                SetBkMode(hdc, TRANSPARENT);
                if app.dark_mode {
                    SetBkColor(hdc, CLR_DARK_BG);
                    if ctrl == app.lbl_header
                        || ctrl == app.lbl_methods_sec
                        || ctrl == app.lbl_targets_sec
                        || ctrl == app.lbl_proxies_hdr
                        || ctrl == app.lbl_ports_hdr
                    {
                        SetTextColor(hdc, CLR_DARK_ACCENT_TEXT);
                    } else if ctrl == app.lbl_ram || ctrl == app.lbl_status {
                        SetTextColor(hdc, rgb(52, 211, 153)); // Emerald Green
                    } else {
                        SetTextColor(hdc, CLR_DARK_TEXT);
                    }
                    return app.hbr_dark_bg as LRESULT;
                } else {
                    SetBkColor(hdc, CLR_LIGHT_BG);
                    SetTextColor(hdc, CLR_LIGHT_TEXT);
                    return app.hbr_light_bg as LRESULT;
                }
            }
            DefWindowProcW(hwnd, msg, w_param, l_param)
        }

        WM_CTLCOLOREDIT | WM_CTLCOLORLISTBOX => {
            if let Some(ref app) = APP {
                let hdc = w_param as HDC;
                if app.dark_mode {
                    SetBkColor(hdc, CLR_DARK_PANEL);
                    SetTextColor(hdc, CLR_DARK_TEXT);
                    return app.hbr_dark_panel as LRESULT;
                } else {
                    SetBkColor(hdc, CLR_LIGHT_PANEL);
                    SetTextColor(hdc, CLR_LIGHT_TEXT);
                    return app.hbr_light_panel as LRESULT;
                }
            }
            DefWindowProcW(hwnd, msg, w_param, l_param)
        }

        WM_DRAWITEM => {
            if let Some(ref app) = APP {
                let dis = &*(l_param as *const DRAWITEMSTRUCT);
                let id = dis.ctl_id as usize;
                let pressed = (dis.item_state & ODS_SELECTED) != 0;

                let (fill_brush, txt_color) = match id {
                    ID_BTN_START => (app.hbr_btn_start, rgb(255, 255, 255)),
                    ID_BTN_STOP => (app.hbr_btn_stop, rgb(255, 255, 255)),
                    ID_BTN_COPY_URI => (app.hbr_btn_copy, rgb(255, 255, 255)),
                    _ => {
                        if app.dark_mode {
                            (app.hbr_btn_dark, CLR_DARK_TEXT)
                        } else {
                            (app.hbr_btn_light, CLR_LIGHT_TEXT)
                        }
                    }
                };

                FillRect(dis.h_dc, &dis.rc_item, fill_brush);
                FrameRect(dis.h_dc, &dis.rc_item, app.hbr_dark_border);

                let txt = get_text(dis.hwnd_item);
                let w_txt = wide(&txt);
                SetBkMode(dis.h_dc, TRANSPARENT);
                SetTextColor(dis.h_dc, txt_color);
                SelectObject(dis.h_dc, app.hfont_bold as *mut core::ffi::c_void);

                let mut rc_txt = dis.rc_item;
                if pressed {
                    rc_txt.left += 1;
                    rc_txt.top += 1;
                }
                DrawTextW(
                    dis.h_dc,
                    w_txt.as_ptr(),
                    -1,
                    &mut rc_txt,
                    DT_CENTER | DT_VCENTER | DT_SINGLELINE,
                );
                return 1;
            }
            0
        }

        WM_COMMAND => {
            let id = (w_param & 0xFFFF) as usize;
            let code = ((w_param >> 16) & 0xFFFF) as WORD;

            if let Some(ref mut app) = APP {
                match id {
                    ID_BTN_LANG => {
                        app.lang_fa = !app.lang_fa;
                        apply_language(app);
                    }
                    ID_BTN_THEME => {
                        app.dark_mode = !app.dark_mode;
                        apply_theme(app);
                    }
                    ID_LIST_METHODS if code == LBN_SELCHANGE => {
                        let sel = SendMessageW(app.list_methods, LB_GETCURSEL, 0, 0);
                        if sel >= 0 && (sel as usize) < app.methods.len() {
                            app.selected_method = sel as usize;
                            let m = &app.methods[app.selected_method];
                            set_text(app.edt_m_name, if app.lang_fa { &m.name_fa } else { &m.name_en });
                            set_text(app.edt_m_ports, &m.ports);
                        }
                    }
                    ID_CMB_FILTER if code == CBN_SELCHANGE => {
                        refresh_proxies_table(app);
                    }
                    ID_BTN_SAVE_METHOD => {
                        let name = get_text(app.edt_m_name).trim().to_string();
                        let ports = get_text(app.edt_m_ports).trim().to_string();
                        if !name.is_empty() && !expand_ports_dedup(&ports).is_empty() {
                            app.methods.push(ScanMethod {
                                id: format!("m-{}", app.methods.len() + 1),
                                name_fa: name.clone(),
                                name_en: name,
                                ports,
                                desc_fa: String::new(),
                                desc_en: String::new(),
                            });
                            save_methods(&app.methods);
                            app.selected_method = app.methods.len() - 1;
                            refresh_methods_list(app);
                        }
                    }
                    ID_BTN_DEL_METHOD => {
                        if app.methods.len() > 1 && app.selected_method < app.methods.len() {
                            app.methods.remove(app.selected_method);
                            save_methods(&app.methods);
                            app.selected_method = 0;
                            refresh_methods_list(app);
                        }
                    }
                    ID_BTN_RESET_METHODS => {
                        app.methods = default_methods();
                        save_methods(&app.methods);
                        app.selected_method = 1;
                        refresh_methods_list(app);
                    }
                    ID_BTN_ADD_QUEUE => {
                        let raw_t = get_text(app.edt_targets);
                        if !raw_t.trim().is_empty() {
                            let m = app.methods.get(app.selected_method).cloned().unwrap_or_else(|| default_methods()[0].clone());
                            let lbl = if app.lang_fa { m.name_fa } else { m.name_en };
                            app.rules_queue.push(TargetRule {
                                target_input: raw_t,
                                ports_spec: m.ports,
                                method_label: lbl,
                            });
                            set_text(
                                app.lbl_queue_cnt,
                                &if app.lang_fa {
                                    format!("صف اهداف: {} قانون", app.rules_queue.len())
                                } else {
                                    format!("Queue: {} rules", app.rules_queue.len())
                                },
                            );
                        }
                    }
                    ID_BTN_CLEAR_QUEUE => {
                        app.rules_queue.clear();
                        set_text(
                            app.lbl_queue_cnt,
                            if app.lang_fa { "صف اهداف: 0 قانون" } else { "Queue: 0 rules" },
                        );
                    }
                    ID_BTN_START => {
                        trigger_start_scan(app);
                    }
                    ID_BTN_STOP => {
                        app.stop_flag.store(true, Ordering::Relaxed);
                        set_text(
                            app.lbl_status,
                            if app.lang_fa { "⏹ عملیات توسط کاربر متوقف شد." } else { "⏹ Stopped by user." },
                        );
                    }
                    ID_BTN_COPY_URI | ID_BTN_COPY_RAW => {
                        let with_scheme = id == ID_BTN_COPY_URI;
                        let mut lines = Vec::new();
                        for p in &app.proxies {
                            if with_scheme {
                                lines.push(format!("{}://{}:{}", p.proto, p.ip, p.port));
                            } else {
                                lines.push(format!("{}:{}", p.ip, p.port));
                            }
                        }
                        if lines.is_empty() {
                            if let Ok(disk_txt) = fs::read_to_string("output/verified_proxies.txt") {
                                for l in disk_txt.lines() {
                                    let t = l.trim();
                                    if !t.is_empty() {
                                        if with_scheme {
                                            lines.push(t.to_string());
                                        } else if let Some((_, raw)) = t.split_once("://") {
                                            lines.push(raw.to_string());
                                        }
                                    }
                                }
                            }
                        }
                        if !lines.is_empty() {
                            copy_to_clipboard(hwnd, &lines.join("\r\n"));
                            let msg = if app.lang_fa {
                                format!("✅ تعداد {} پراکسی در کلیپ‌بورد ویندوز کپی شد!", lines.len())
                            } else {
                                format!("✅ Copied {} proxies to clipboard!", lines.len())
                            };
                            set_text(app.lbl_status, &msg);
                        }
                    }
                    ID_BTN_OPEN_FOLDER => {
                        let _ = fs::create_dir_all("output");
                        let op = wide("open");
                        let dir = wide("output");
                        ShellExecuteW(hwnd, op.as_ptr(), dir.as_ptr(), null(), null(), SW_SHOW);
                    }
                    _ => {}
                }
            }
            0
        }

        WM_TIMER => {
            if w_param == TIMER_RAM {
                if let Some(ref mut app) = APP {
                    let mb = get_ram_mb();
                    set_text(app.lbl_ram, &format!("RAM: {:.1} MB", mb));
                }
            } else if w_param == TIMER_UI_POLL {
                if let Some(ref mut app) = APP {
                    let mut proxy_table_dirty = false;
                    let mut processed = 0;

                    if let Some(ref rx) = app.ui_rx {
                        while processed < 80 {
                            match rx.try_recv() {
                                Ok(ev) => {
                                    processed += 1;
                                    match ev {
                                        UiEvent::StatusText(s) => set_text(app.lbl_status, &s),
                                        UiEvent::Progress(pct) => {
                                            SendMessageW(app.progress_bar, PBM_SETPOS, pct as WPARAM, 0);
                                        }
                                        UiEvent::OpenPortFound(op) => {
                                            let row_n = SendMessageW(app.lv_ports, LVM_GETITEMCOUNT, 0, 0) + 1;
                                            let cols = vec![
                                                row_n.to_string(),
                                                op.target_str(),
                                                op.ip.to_string(),
                                                op.port.to_string(),
                                                format!("{} ms", op.tcp_ms),
                                                op.service,
                                                op.banner,
                                                op.method,
                                            ];
                                            lv_add_row(app.lv_ports, &cols);
                                        }
                                        UiEvent::ProxyUpdated(pr) => {
                                            if let Some(existing) = app.proxies.iter_mut().find(|x| x.ip == pr.ip && x.port == pr.port) {
                                                *existing = pr;
                                            } else {
                                                if app.proxies.len() >= MAX_UI_ROWS {
                                                    app.proxies.remove(0);
                                                }
                                                app.proxies.push(pr);
                                            }
                                            proxy_table_dirty = true;
                                        }
                                        UiEvent::Counters {
                                            round,
                                            port_checked,
                                            port_total,
                                            open_total,
                                            proxy_total,
                                            flapping_total,
                                        } => {
                                            let st = if app.lang_fa {
                                                format!(
                                                    "دور #{} | بررسی‌شده: {}/{} | پورت باز: {} | پراکسی فعال: {} | نوسانی (قطع/وصل): {}",
                                                    round, port_checked, port_total, open_total, proxy_total, flapping_total
                                                )
                                            } else {
                                                format!(
                                                    "Round #{} | Checked: {}/{} | Open Ports: {} | Working Proxies: {} | Flapping: {}",
                                                    round, port_checked, port_total, open_total, proxy_total, flapping_total
                                                )
                                            };
                                            set_text(app.lbl_status, &st);
                                        }
                                        UiEvent::Finished => {}
                                    }
                                }
                                Err(_) => break,
                            }
                        }
                    }

                    if proxy_table_dirty {
                        refresh_proxies_table(app);
                    }
                }
            }
            0
        }

        WM_DESTROY => {
            PostQuitMessage(0);
            0
        }

        _ => DefWindowProcW(hwnd, msg, w_param, l_param),
    }
}

pub fn run_windows_gui() {
    unsafe {
        let icc = INITCOMMONCONTROLSEX {
            dw_size: size_of::<INITCOMMONCONTROLSEX>() as DWORD,
            dw_icc: 0x0000FFFF,
        };
        InitCommonControlsEx(&icc);

        let h_instance = GetModuleHandleW(null());
        let cls_name = wide("NETworkManagerProRustClass");

        let mut wc: WNDCLASSEXW = zeroed();
        wc.cb_size = size_of::<WNDCLASSEXW>() as UINT;
        wc.lpfn_wnd_proc = Some(wnd_proc);
        wc.h_instance = h_instance;
        wc.h_cursor = LoadCursorW(null_mut(), IDC_ARROW);
        wc.hbr_background = CreateSolidBrush(CLR_DARK_BG);
        wc.lpsz_class_name = cls_name.as_ptr();

        RegisterClassExW(&wc);

        let title = wide("NETworkManager Pro v4.1 — Rust Native Dark Edition");
        let hwnd = CreateWindowExW(
            0,
            cls_name.as_ptr(),
            title.as_ptr(),
            WS_OVERLAPPEDWINDOW | WS_VISIBLE | WS_CLIPCHILDREN,
            60,
            40,
            1285,
            865,
            null_mut(),
            null_mut(),
            h_instance,
            null_mut(),
        );

        ShowWindow(hwnd, SW_SHOW);
        UpdateWindow(hwnd);

        let mut msg: MSG = zeroed();
        while GetMessageW(&mut msg, null_mut(), 0, 0) > 0 {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }
}
