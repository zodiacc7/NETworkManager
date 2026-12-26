use std::env;
use std::path::Path;
use std::process::Command;

fn main() {
    let target_os = env::var("CARGO_CFG_TARGET_OS").unwrap_or_default();
    if target_os == "windows" {
        let out_dir = env::var("OUT_DIR").unwrap();
        let rc_path = Path::new("app.rc");
        let obj_path = Path::new(&out_dir).join("app_res.o");

        // Try x86_64-w64-mingw32-windres (cross-compile) or windres (native Windows GNU)
        let windres_bins = ["x86_64-w64-mingw32-windres", "windres"];
        for bin in windres_bins {
            if let Ok(status) = Command::new(bin)
                .args([rc_path.to_str().unwrap(), "-O", "coff", "-o", obj_path.to_str().unwrap()])
                .status()
            {
                if status.success() {
                    println!("cargo:rustc-link-arg-bins={}", obj_path.display());
                    break;
                }
            }
        }
        println!("cargo:rerun-if-changed=app.rc");
        println!("cargo:rerun-if-changed=app.manifest");
    }
}
