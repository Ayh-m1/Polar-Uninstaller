use std::ffi::c_void;

#[link(name = "kernel32")]
unsafe extern "system" {
    fn IsDebuggerPresent() -> i32;
    fn CheckRemoteDebuggerPresent(handle: *mut c_void, present: *mut i32) -> i32;
    fn GetCurrentProcess() -> *mut c_void;
}

/// Release-only runtime hardening: refuse to run while a debugger is attached
/// so the updater helper and the app cannot be stepped through trivially.
pub fn enforce_release_protection() {
    #[cfg(not(debug_assertions))]
    unsafe {
        if IsDebuggerPresent() != 0 {
            std::process::exit(0xE0);
        }
        let mut present = 0i32;
        if CheckRemoteDebuggerPresent(GetCurrentProcess(), &mut present) != 0 && present != 0 {
            std::process::exit(0xE0);
        }
    }
}
