use std::ffi::c_void;
use std::os::windows::ffi::OsStrExt;
use std::ptr;

use crate::util::from_wide;

#[repr(C)]
struct ShFileOpStructW {
    hwnd: *mut c_void,
    w_func: u32,
    p_from: *const u16,
    p_to: *const u16,
    f_flags: u16,
    f_any_operations_aborted: i32,
    h_name_mappings: *mut c_void,
    lpsz_progress_title: *const u16,
}

#[repr(C)]
struct ShQueryRbInfo {
    cb_size: u32,
    i64_size: i64,
    i64_num_items: i64,
}

#[repr(C)]
struct MemoryStatusEx {
    dw_length: u32,
    dw_memory_load: u32,
    ull_total_phys: u64,
    ull_avail_phys: u64,
    ull_total_page_file: u64,
    ull_avail_page_file: u64,
    ull_total_virtual: u64,
    ull_avail_virtual: u64,
    ull_avail_extended_virtual: u64,
}

#[repr(C)]
struct Luid {
    low: u32,
    high: i32,
}

#[repr(C)]
struct TokenPrivilege {
    count: u32,
    luid: Luid,
    attributes: u32,
}

#[repr(C)]
struct SystemInfo {
    processor_architecture: u16,
    reserved: u16,
    page_size: u32,
    minimum_application_address: *mut c_void,
    maximum_application_address: *mut c_void,
    active_processor_mask: usize,
    number_of_processors: u32,
    processor_type: u32,
    allocation_granularity: u32,
    processor_level: u16,
    processor_revision: u16,
}

#[repr(C)]
#[allow(dead_code)]
struct PerformanceInformation {
    cb: u32,
    commit_total: usize,
    commit_limit: usize,
    commit_peak: usize,
    physical_total: usize,
    physical_available: usize,
    system_cache: usize,
    kernel_total: usize,
    kernel_paged: usize,
    kernel_nonpaged: usize,
    page_size: usize,
    handle_count: usize,
    process_count: usize,
    thread_count: usize,
}

#[link(name = "shell32")]
unsafe extern "system" {
    fn SHFileOperationW(lpfileop: *mut ShFileOpStructW) -> i32;
    fn SHEmptyRecycleBinW(hwnd: *mut c_void, psz_root_path: *const u16, dw_flags: u32) -> i32;
    fn SHQueryRecycleBinW(psz_root_path: *const u16, p_shquery_rb_info: *mut ShQueryRbInfo) -> i32;
    fn ShellExecuteW(
        hwnd: *mut c_void,
        lp_operation: *const u16,
        lp_file: *const u16,
        lp_parameters: *const u16,
        lp_directory: *const u16,
        n_show_cmd: i32,
    ) -> *mut c_void;
    fn CommandLineToArgvW(lp_cmd_line: *const u16, p_num_args: *mut i32) -> *mut *mut u16;
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetLogicalDriveStringsW(n_buffer_length: u32, lp_buffer: *mut u16) -> u32;
    fn LocalFree(h_mem: *mut c_void) -> *mut c_void;
    fn GetDriveTypeW(lp_root_path_name: *const u16) -> u32;
    fn GetDiskFreeSpaceExW(
        lp_directory_name: *const u16,
        lp_free_bytes_available_to_caller: *mut u64,
        lp_total_number_of_bytes: *mut u64,
        lp_total_number_of_free_bytes: *mut u64,
    ) -> i32;
    fn GetVolumeInformationW(
        lp_root_path_name: *const u16,
        lp_volume_name_buffer: *mut u16,
        n_volume_name_size: u32,
        lp_volume_serial_number: *mut u32,
        lp_maximum_component_length: *mut u32,
        lp_file_system_flags: *mut u32,
        lp_file_system_name_buffer: *mut u16,
        n_file_system_name_size: u32,
    ) -> i32;
    fn GlobalMemoryStatusEx(lp_buffer: *mut MemoryStatusEx) -> i32;
    fn K32GetPerformanceInfo(p_performance_information: *mut PerformanceInformation, cb: u32) -> i32;
    fn GetUserDefaultUILanguage() -> u16;
    fn GetCurrentProcess() -> *mut c_void;
    fn GetLastError() -> u32;
    fn CloseHandle(handle: *mut c_void) -> i32;
    fn GetSystemInfo(lp_system_info: *mut SystemInfo);
}

#[link(name = "advapi32")]
unsafe extern "system" {
    fn OpenProcessToken(process: *mut c_void, desired_access: u32, token: *mut *mut c_void) -> i32;
    fn LookupPrivilegeValueW(system_name: *const u16, name: *const u16, luid: *mut Luid) -> i32;
    fn AdjustTokenPrivileges(
        token: *mut c_void,
        disable_all: i32,
        new_state: *const TokenPrivilege,
        buffer_len: u32,
        previous_state: *mut TokenPrivilege,
        return_len: *mut u32,
    ) -> i32;
}

#[link(name = "ntdll")]
unsafe extern "system" {
    fn NtQuerySystemInformation(
        system_information_class: u32,
        system_information: *mut c_void,
        system_information_length: u32,
        return_length: *mut u32,
    ) -> i32;
    fn NtSetSystemInformation(info_class: u32, info: *mut c_void, len: u32) -> i32;
}

pub fn user_default_language() -> u16 {
    unsafe { GetUserDefaultUILanguage() }
}

/// Moves paths to the Windows Recycle Bin. All paths are sent in one operation.
pub fn recycle_paths(paths: &[String]) -> Result<(), String> {
    if paths.is_empty() {
        return Ok(());
    }
    let mut list: Vec<u16> = Vec::new();
    for p in paths {
        list.extend(std::ffi::OsStr::new(p).encode_wide());
        list.push(0);
    }
    list.push(0);
    let mut op = ShFileOpStructW {
        hwnd: ptr::null_mut(),
        w_func: 3, // FO_DELETE
        p_from: list.as_ptr(),
        p_to: ptr::null(),
        f_flags: 0x0040 | 0x0010 | 0x0004 | 0x0400, // ALLOWUNDO | NOCONFIRMATION | SILENT | NOERRORUI
        f_any_operations_aborted: 0,
        h_name_mappings: ptr::null_mut(),
        lpsz_progress_title: ptr::null(),
    };
    let result = unsafe { SHFileOperationW(&mut op) };
    if result != 0 {
        return Err(format!("Windows shell operation failed (0x{:X}).", result));
    }
    if op.f_any_operations_aborted != 0 {
        return Err("The operation was cancelled by Windows.".into());
    }
    Ok(())
}

pub fn query_recycle_bin() -> (u64, u64) {
    let mut info = ShQueryRbInfo {
        cb_size: std::mem::size_of::<ShQueryRbInfo>() as u32,
        i64_size: 0,
        i64_num_items: 0,
    };
    let hr = unsafe { SHQueryRecycleBinW(ptr::null(), &mut info) };
    if hr < 0 {
        return (0, 0);
    }
    (info.i64_size.max(0) as u64, info.i64_num_items.max(0) as u64)
}

pub fn empty_recycle_bin() -> Result<(), String> {
    let hr = unsafe { SHEmptyRecycleBinW(ptr::null_mut(), ptr::null(), 0x0001 | 0x0002 | 0x0004) };
    if hr < 0 {
        return Err(format!("Windows could not empty the Recycle Bin (0x{:08X}).", hr as u32));
    }
    Ok(())
}

/// Splits a Windows command line with the same rules as the shell
/// (`CommandLineToArgvW`). Returns `None` for invalid input such as NUL bytes.
pub fn split_command_line(command: &str) -> Option<Vec<String>> {
    if command.contains('\0') {
        return None;
    }
    let wide = crate::util::to_wide(command);
    let mut argc: i32 = 0;
    let argv = unsafe { CommandLineToArgvW(wide.as_ptr(), &mut argc) };
    if argv.is_null() {
        return None;
    }
    let mut parts = Vec::new();
    unsafe {
        for index in 0..argc.max(0) as isize {
            let ptr = *argv.offset(index);
            if ptr.is_null() {
                continue;
            }
            let mut len = 0usize;
            while *ptr.add(len) != 0 {
                len += 1;
            }
            let slice = std::slice::from_raw_parts(ptr, len);
            parts.push(String::from_utf16_lossy(slice));
        }
        LocalFree(argv as *mut c_void);
    }
    Some(parts)
}

pub fn shell_open(path: &str, parameters: Option<&str>) -> Result<(), String> {
    let file = crate::util::to_wide(path);
    let params = parameters.map(crate::util::to_wide);
    let verb = crate::util::to_wide("open");
    let result = unsafe {
        ShellExecuteW(
            ptr::null_mut(),
            verb.as_ptr(),
            file.as_ptr(),
            params.as_ref().map(|v| v.as_ptr()).unwrap_or(ptr::null()),
            ptr::null(),
            1,
        )
    };
    if (result as isize) > 32 {
        Ok(())
    } else {
        Err(format!("Windows could not open the item (code {}).", result as isize))
    }
}

pub fn list_drives_raw() -> Vec<(char, String, String, u64, u64, u32)> {
    let mut out = Vec::new();
    let mut buffer = [0u16; 512];
    let len = unsafe { GetLogicalDriveStringsW(buffer.len() as u32, buffer.as_mut_ptr()) };
    if len == 0 {
        return out;
    }
    let mut root = String::new();
    for &ch in buffer.iter().take(len as usize) {
        if ch == 0 {
            if !root.is_empty() {
                let kind = unsafe { GetDriveTypeW(crate::util::to_wide(&root).as_ptr()) };
                // 2 = removable, 3 = fixed; skip CD-ROM/network/ramdisk
                if kind == 2 || kind == 3 {
                    let mut free_to_caller: u64 = 0;
                    let mut total: u64 = 0;
                    let mut free: u64 = 0;
                    let wide_root = crate::util::to_wide(&root);
                    let ok = unsafe {
                        GetDiskFreeSpaceExW(
                            wide_root.as_ptr(),
                            &mut free_to_caller,
                            &mut total,
                            &mut free,
                        )
                    };
                    if ok != 0 && total > 0 {
                        let mut label_buf = [0u16; 261];
                        let mut fs_buf = [0u16; 64];
                        let mut serial = 0u32;
                        let mut max_comp = 0u32;
                        let mut flags = 0u32;
                        let has_label = unsafe {
                            GetVolumeInformationW(
                                wide_root.as_ptr(),
                                label_buf.as_mut_ptr(),
                                label_buf.len() as u32,
                                &mut serial,
                                &mut max_comp,
                                &mut flags,
                                fs_buf.as_mut_ptr(),
                                fs_buf.len() as u32,
                            )
                        } != 0;
                        let label = if has_label { from_wide(&label_buf) } else { String::new() };
                        let letter = root.chars().next().unwrap_or('C');
                        out.push((letter, root.clone(), label, total, free, kind));
                    }
                }
                root.clear();
            }
        } else {
            root.push(char::from_u32(ch as u32).unwrap_or('?'));
        }
    }
    out
}

/// Returns (total physical, available physical, system cache estimate).
pub fn memory_info() -> (u64, u64, u64) {
    let mut mem = MemoryStatusEx {
        dw_length: std::mem::size_of::<MemoryStatusEx>() as u32,
        dw_memory_load: 0,
        ull_total_phys: 0,
        ull_avail_phys: 0,
        ull_total_page_file: 0,
        ull_avail_page_file: 0,
        ull_total_virtual: 0,
        ull_avail_virtual: 0,
        ull_avail_extended_virtual: 0,
    };
    let ok = unsafe { GlobalMemoryStatusEx(&mut mem) };
    if ok == 0 {
        return (0, 0, 0);
    }
    let mut perf = PerformanceInformation {
        cb: std::mem::size_of::<PerformanceInformation>() as u32,
        commit_total: 0,
        commit_limit: 0,
        commit_peak: 0,
        physical_total: 0,
        physical_available: 0,
        system_cache: 0,
        kernel_total: 0,
        kernel_paged: 0,
        kernel_nonpaged: 0,
        page_size: 0,
        handle_count: 0,
        process_count: 0,
        thread_count: 0,
    };
    let mut cache = 0u64;
    let ok2 = unsafe { K32GetPerformanceInfo(&mut perf, perf.cb) };
    if ok2 != 0 {
        cache = (perf.system_cache as u64).saturating_mul(perf.page_size as u64);
    }
    (mem.ull_total_phys, mem.ull_avail_phys, cache)
}

const SYSTEM_MEMORY_LIST_INFORMATION: u32 = 80;
const MEMORY_PURGE_STANDBY_LIST: u32 = 4;
const TOKEN_ADJUST_PRIVILEGES: u32 = 0x0020;
const TOKEN_QUERY: u32 = 0x0008;
const SE_PRIVILEGE_ENABLED: u32 = 0x0000_0002;
const ERROR_SUCCESS: u32 = 0;
const ERROR_PRIVILEGE_NOT_HELD: u32 = 1314;

fn system_page_size() -> u64 {
    let mut info = SystemInfo {
        processor_architecture: 0,
        reserved: 0,
        page_size: 0,
        minimum_application_address: ptr::null_mut(),
        maximum_application_address: ptr::null_mut(),
        active_processor_mask: 0,
        number_of_processors: 0,
        processor_type: 0,
        allocation_granularity: 0,
        processor_level: 0,
        processor_revision: 0,
    };
    unsafe { GetSystemInfo(&mut info) };
    if info.page_size == 0 {
        4096
    } else {
        info.page_size as u64
    }
}

/// Total bytes currently on Windows' standby page lists: the cached RAM that
/// the RAM Cache cleaner releases.
pub fn standby_bytes() -> Option<u64> {
    let mut counters = [0usize; 22];
    let mut returned: u32 = 0;
    let length = (counters.len() * std::mem::size_of::<usize>()) as u32;
    let status = unsafe {
        NtQuerySystemInformation(
            SYSTEM_MEMORY_LIST_INFORMATION,
            counters.as_mut_ptr().cast::<c_void>(),
            length,
            &mut returned,
        )
    };
    if status < 0 || (returned as usize) < 13 * std::mem::size_of::<usize>() {
        return None;
    }
    let pages: u64 = counters[5..13].iter().map(|&value| value as u64).sum();
    Some(pages.saturating_mul(system_page_size()))
}

struct EnabledPrivilege {
    token: *mut c_void,
    previous: TokenPrivilege,
}

impl Drop for EnabledPrivilege {
    fn drop(&mut self) {
        let mut returned: u32 = 0;
        unsafe {
            AdjustTokenPrivileges(
                self.token,
                0,
                &self.previous,
                0,
                ptr::null_mut(),
                &mut returned,
            );
            CloseHandle(self.token);
        }
    }
}

fn enable_profile_single_process_privilege() -> Result<EnabledPrivilege, String> {
    let mut token: *mut c_void = ptr::null_mut();
    let opened = unsafe {
        OpenProcessToken(
            GetCurrentProcess(),
            TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY,
            &mut token,
        )
    };
    if opened == 0 || token.is_null() {
        return Err("Clearing standby memory requires administrator privileges.".into());
    }
    let name = crate::util::to_wide("SeProfileSingleProcessPrivilege");
    let mut luid = Luid { low: 0, high: 0 };
    let found = unsafe { LookupPrivilegeValueW(ptr::null(), name.as_ptr(), &mut luid) };
    if found == 0 {
        unsafe { CloseHandle(token) };
        return Err("Clearing standby memory requires administrator privileges.".into());
    }
    let desired = TokenPrivilege {
        count: 1,
        luid,
        attributes: SE_PRIVILEGE_ENABLED,
    };
    let mut previous = TokenPrivilege {
        count: 0,
        luid: Luid { low: 0, high: 0 },
        attributes: 0,
    };
    let mut returned: u32 = 0;
    let adjusted = unsafe {
        AdjustTokenPrivileges(
            token,
            0,
            &desired,
            std::mem::size_of::<TokenPrivilege>() as u32,
            &mut previous,
            &mut returned,
        )
    };
    let error = unsafe { GetLastError() };
    if adjusted == 0 || error == ERROR_PRIVILEGE_NOT_HELD {
        unsafe { CloseHandle(token) };
        return Err("Clearing standby memory requires administrator privileges.".into());
    }
    if error != ERROR_SUCCESS {
        unsafe { CloseHandle(token) };
        return Err(format!(
            "Windows could not enable the standby memory privilege (error {}).",
            error
        ));
    }
    Ok(EnabledPrivilege { token, previous })
}

/// Purges the Windows standby memory list and returns the number of standby
/// bytes released. Requires an elevated token with SeProfileSingleProcessPrivilege.
pub fn purge_standby() -> Result<u64, String> {
    let before = standby_bytes();
    if before == Some(0) {
        return Ok(0);
    }
    let (_, available_before, _) = memory_info();
    let privilege = enable_profile_single_process_privilege()?;
    let mut command: u32 = MEMORY_PURGE_STANDBY_LIST;
    let status = unsafe {
        NtSetSystemInformation(
            SYSTEM_MEMORY_LIST_INFORMATION,
            (&mut command as *mut u32).cast::<c_void>(),
            std::mem::size_of::<u32>() as u32,
        )
    };
    drop(privilege);
    if status < 0 {
        if status == 0xC000_0061u32 as i32 {
            return Err("Clearing standby memory requires administrator privileges.".into());
        }
        return Err(format!(
            "Windows refused to clear standby memory (status 0x{:08X}).",
            status as u32
        ));
    }
    let released = match (before, standby_bytes()) {
        (Some(before), Some(after)) => before.saturating_sub(after),
        _ => {
            let (_, available_after, _) = memory_info();
            available_after.saturating_sub(available_before)
        }
    };
    Ok(released)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn token_privilege_layout_matches_win32() {
        assert_eq!(std::mem::size_of::<Luid>(), 8);
        assert_eq!(std::mem::size_of::<TokenPrivilege>(), 16);
    }

    #[test]
    fn standby_page_query_reports_a_byte_count() {
        // The query is read-only and works without elevation on Windows.
        assert!(standby_bytes().is_some());
    }
}
