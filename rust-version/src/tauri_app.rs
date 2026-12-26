use crate::engine::{self, ScanConfig, ScanMode, TargetRule, UiEvent};
use serde::Deserialize;
use serde_json::{json, Value};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{mpsc, Arc, Mutex};
use std::thread;
use tauri::{Emitter, State};

#[derive(Default)]
struct AppState {
    active_stop: Mutex<Option<Arc<AtomicBool>>>,
    running: Arc<AtomicBool>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct ScanRequest {
    targets: String,
    ports: String,
    #[serde(default = "default_mode")]
    mode: String,
    #[serde(default = "default_port_concurrency")]
    port_concurrency: usize,
    #[serde(default = "default_proxy_concurrency")]
    proxy_concurrency: usize,
    #[serde(default = "default_timeout")]
    port_timeout_ms: u64,
    #[serde(default = "default_proxy_timeout")]
    proxy_timeout_ms: u64,
    #[serde(default = "default_interval")]
    recurring_interval_sec: u32,
    #[serde(default)]
    recurring_max_rounds: u32,
    #[serde(default = "default_true")]
    skip_ssh: bool,
}

fn default_mode() -> String { "smart".into() }
fn default_port_concurrency() -> usize { 100 }
fn default_proxy_concurrency() -> usize { 50 }
fn default_timeout() -> u64 { 1500 }
fn default_proxy_timeout() -> u64 { 3500 }
fn default_interval() -> u32 { 10 }
fn default_true() -> bool { true }

#[tauri::command]
fn start_scan(
    request: ScanRequest,
    app: tauri::AppHandle,
    state: State<'_, AppState>,
) -> Result<String, String> {
    if request.targets.trim().is_empty() {
        return Err("Enter at least one target IP, hostname, or range.".into());
    }
    if state.running.load(Ordering::Acquire) {
        return Err("A scan is already running. Stop it before starting another.".into());
    }

    let mode = match request.mode.as_str() {
        "recurring" => ScanMode::RecurringMonitor,
        "ports" => ScanMode::PortScanOnly,
        "proxy" => ScanMode::ProxyOnly,
        _ => ScanMode::SmartPipeline,
    };
    let config = ScanConfig {
        rules: vec![TargetRule {
            target_input: request.targets,
            ports_spec: request.ports,
            method_label: "Desktop UI".into(),
        }],
        mode,
        recurring_interval_sec: request.recurring_interval_sec.clamp(1, 86_400),
        recurring_max_rounds: request.recurring_max_rounds,
        port_concurrency: request.port_concurrency.clamp(4, 1000),
        proxy_concurrency: request.proxy_concurrency.clamp(4, 400),
        port_timeout_ms: request.port_timeout_ms.clamp(100, 60_000),
        proxy_timeout_ms: request.proxy_timeout_ms.clamp(250, 120_000),
        skip_ssh: request.skip_ssh,
    };

    let stop = Arc::new(AtomicBool::new(false));
    {
        let mut active = state.active_stop.lock()
            .map_err(|_| "Scan state is unavailable.".to_string())?;
        if state.running.swap(true, Ordering::AcqRel) {
            return Err("A scan is already running.".into());
        }
        *active = Some(Arc::clone(&stop));
    }

    let app_handle = app.clone();
    let running = state.running.clone();
    thread::spawn(move || {
        let (tx, rx) = mpsc::channel();
        let worker_stop = Arc::clone(&stop);
        let worker = thread::spawn(move || engine::run_pipeline(config, worker_stop, tx));

        while let Ok(event) = rx.recv() {
            let payload = event_to_json(event);
            let finished = payload.get("type").and_then(Value::as_str) == Some("finished");
            let _ = app_handle.emit("scan-event", payload);
            if finished { break; }
        }
        let _ = worker.join();
        stop.store(true, Ordering::Release);
        running.store(false, Ordering::Release);
    });
    Ok("Scan started in the background.".into())
}

#[tauri::command]
fn stop_scan(state: State<'_, AppState>) -> Result<String, String> {
    if !state.running.load(Ordering::Acquire) {
        return Ok("No scan is currently running.".into());
    }
    let active = state.active_stop.lock()
        .map_err(|_| "Scan state is unavailable.".to_string())?;
    if let Some(flag) = active.as_ref() {
        flag.store(true, Ordering::Release);
        Ok("Stop requested. Waiting for active network operations to finish.".into())
    } else {
        Err("The active scan control is unavailable.".into())
    }
}

#[tauri::command]
fn scan_status(state: State<'_, AppState>) -> bool {
    state.running.load(Ordering::Acquire)
}

#[tauri::command]
fn get_methods() -> Vec<Value> {
    engine::load_methods().into_iter().map(|m| json!({
        "id": m.id, "nameFa": m.name_fa, "nameEn": m.name_en,
        "ports": m.ports, "descriptionFa": m.desc_fa, "descriptionEn": m.desc_en
    })).collect()
}

fn event_to_json(event: UiEvent) -> Value {
    match event {
        UiEvent::StatusText(message) => json!({"type":"status","message":message}),
        UiEvent::Progress(percent) => json!({"type":"progress","percent":percent}),
        UiEvent::OpenPortFound(port) => json!({
            "type":"openPort","ip":port.ip.to_string(),"port":port.port,
            "latencyMs":port.tcp_ms,"service":port.service,"banner":port.banner,"method":port.method
        }),
        UiEvent::ProxyUpdated(proxy) => json!({
            "type":"proxy","ip":proxy.ip.to_string(),"port":proxy.port,"protocol":proxy.proto,
            "exitIp":proxy.exit_ip,"latencyMs":proxy.avg_ms,"tcpMs":proxy.tcp_ms,
            "online":proxy.online,"uptimePct":proxy.uptime_pct(),"flaps":proxy.flaps
        }),
        UiEvent::Counters { round, port_checked, port_total, open_total, proxy_total, flapping_total } => json!({
            "type":"counters","round":round,"checked":port_checked,"total":port_total,
            "open":open_total,"proxies":proxy_total,"flapping":flapping_total
        }),
        UiEvent::Finished => json!({"type":"finished"}),
    }
}

pub fn run() {
    tauri::Builder::default()
        .manage(AppState::default())
        .invoke_handler(tauri::generate_handler![start_scan, stop_scan, scan_status, get_methods])
        .run(tauri::generate_context!())
        .expect("failed to launch NETworkManager Pro desktop UI");
}
