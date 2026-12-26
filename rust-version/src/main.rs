#![cfg_attr(target_os = "windows", windows_subsystem = "windows")]

pub mod engine;
mod egui_app;

fn main() -> eframe::Result<()> {
    let options = eframe::NativeOptions {
        viewport: eframe::egui::ViewportBuilder::default()
            .with_title("NETworkManager Pro")
            .with_inner_size([1440.0, 900.0])
            .with_min_inner_size([1100.0, 700.0]),
        ..Default::default()
    };
    eframe::run_native(
        "NETworkManager Pro",
        options,
        Box::new(|cc| Ok(Box::new(egui_app::NetworkManagerApp::new(cc)))),
    )
}
