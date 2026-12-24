fn main() {
    // Match the WPF edition's application manifest: the shipped release
    // executable requests administrator rights (requireAdministrator) and
    // declares longPathAware / PerMonitorV2. Debug builds stay asInvoker so
    // developers can run the preview without an elevation prompt.
    let release = std::env::var("PROFILE").map(|p| p == "release").unwrap_or(false);
    let manifest = if release {
        include_str!("app.manifest")
    } else {
        include_str!("app.debug.manifest")
    };
    println!("cargo:rerun-if-changed=app.manifest");
    println!("cargo:rerun-if-changed=app.debug.manifest");
    let windows = tauri_build::WindowsAttributes::new().app_manifest(manifest);
    tauri_build::try_build(
        tauri_build::Attributes::new().windows_attributes(windows),
    )
    .expect("failed to run tauri-build");
}
