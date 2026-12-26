#![cfg_attr(target_os = "windows", windows_subsystem = "windows")]

pub mod engine;
#[cfg(target_os = "windows")]
pub mod win_gui;

fn main() {
    #[cfg(target_os = "windows")]
    {
        win_gui::run_windows_gui();
    }

    #[cfg(not(target_os = "windows"))]
    {
        use engine::*;
        use std::sync::atomic::AtomicBool;
        use std::sync::{mpsc, Arc};
        use std::thread;

        println!("=== NETworkManager Pro v4.1 (Rust Native Dark Edition) ===");
        let cfg = ScanConfig {
            rules: vec![TargetRule {
                target_input: "1.1.1.1".to_string(),
                ports_spec: "22 443 80".to_string(),
                method_label: "Method 2 - Web & SSH".to_string(),
            }],
            mode: ScanMode::SmartPipeline,
            recurring_interval_sec: 10,
            recurring_max_rounds: 1,
            port_concurrency: 100,
            proxy_concurrency: 50,
            port_timeout_ms: 1500,
            proxy_timeout_ms: 3500,
            skip_ssh: true,
        };

        let stop = Arc::new(AtomicBool::new(false));
        let (tx, rx) = mpsc::channel();
        let handle = thread::spawn(move || {
            run_pipeline(cfg, stop, tx);
        });

        while let Ok(ev) = rx.recv() {
            match ev {
                UiEvent::StatusText(s) => println!("[STATUS] {}", s),
                UiEvent::OpenPortFound(op) => println!(
                    "  [OPEN PORT] {}:{} ({}) - {}ms - banner: '{}'",
                    op.ip, op.port, op.service, op.tcp_ms, op.banner
                ),
                UiEvent::ProxyUpdated(pr) => println!(
                    "  [PROXY] {}://{}:{} | Exit IP: {} | {}ms",
                    pr.proto, pr.ip, pr.port, pr.exit_ip, pr.avg_ms
                ),
                UiEvent::Finished => break,
                _ => {}
            }
        }
        let _ = handle.join();
    }
}
