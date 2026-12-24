use std::process::Command;
use std::os::windows::process::CommandExt;

use serde_json::Value;

use crate::models::{AppInfo, UpdateAsset, UpdateResult};
use crate::util::CREATE_NO_WINDOW;

const RELEASE_NOTES_JSON: &str = include_str!("../assets/ReleaseNotes.json");
const RELEASES_API: &str = "https://api.github.com/repos/Ayh-m1/Polar-Uninstaller/releases/latest";
const RELEASES_PAGE: &str = "https://github.com/Ayh-m1/Polar-Uninstaller/releases";
const FEEDBACK_ENDPOINT: &str = "https://fhismwsluqusboiasxlj.supabase.co/functions/v1/submit-feedback";

pub fn app_info() -> AppInfo {
    AppInfo {
        name: "Polar Uninstaller".into(),
        version: env!("CARGO_PKG_VERSION").to_string(),
        publisher: "Polar".into(),
        is_tauri: true,
    }
}

pub fn release_notes() -> Value {
    serde_json::from_str(RELEASE_NOTES_JSON).unwrap_or(Value::Array(Vec::new()))
}

fn parse_version(value: &str) -> Vec<u64> {
    value
        .trim()
        .trim_start_matches(['v', 'V'])
        .split(|c: char| !c.is_ascii_digit())
        .filter(|s| !s.is_empty())
        .filter_map(|s| s.parse::<u64>().ok())
        .collect()
}

fn is_newer(latest: &str, current: &str) -> bool {
    let a = parse_version(latest);
    let b = parse_version(current);
    for i in 0..a.len().max(b.len()) {
        let x = *a.get(i).unwrap_or(&0);
        let y = *b.get(i).unwrap_or(&0);
        if x != y {
            return x > y;
        }
    }
    false
}

pub fn check_update() -> UpdateResult {
    let current = env!("CARGO_PKG_VERSION").to_string();
    let output = Command::new("curl.exe")
        .args([
            "-sS",
            "-L",
            "--max-time",
            "25",
            "-H",
            "User-Agent: Polar-Uninstaller-Tauri",
            "-H",
            "Accept: application/vnd.github+json",
            RELEASES_API,
        ])
        .creation_flags(CREATE_NO_WINDOW)
        .output();
    let output = match output {
        Ok(o) => o,
        Err(e) => {
            return UpdateResult {
                status: "error".into(),
                current_version: current,
                latest_version: None,
                release_name: None,
                release_url: Some(RELEASES_PAGE.into()),
                notes: None,
                published_at: None,
                assets: Vec::new(),
                message: Some(format!("Could not start the network check: {}", e)),
            }
        }
    };
    let stdout = String::from_utf8_lossy(&output.stdout).to_string();
    let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
    if !output.status.success() {
        return UpdateResult {
            status: "error".into(),
            current_version: current,
            latest_version: None,
            release_name: None,
            release_url: Some(RELEASES_PAGE.into()),
            notes: None,
            published_at: None,
            assets: Vec::new(),
            message: Some(if stderr.is_empty() { "The update service could not be reached.".into() } else { stderr }),
        };
    }
    let Ok(value) = serde_json::from_str::<Value>(&stdout) else {
        return UpdateResult {
            status: "error".into(),
            current_version: current,
            latest_version: None,
            release_name: None,
            release_url: Some(RELEASES_PAGE.into()),
            notes: None,
            published_at: None,
            assets: Vec::new(),
            message: Some("The update service returned an unexpected response.".into()),
        };
    };
    let tag = value.get("tag_name").and_then(|v| v.as_str()).unwrap_or("").to_string();
    if tag.is_empty() {
        let message = value
            .get("message")
            .and_then(|v| v.as_str())
            .unwrap_or("No published release information was returned.");
        return UpdateResult {
            status: "error".into(),
            current_version: current,
            latest_version: None,
            release_name: None,
            release_url: Some(RELEASES_PAGE.into()),
            notes: None,
            published_at: None,
            assets: Vec::new(),
            message: Some(message.to_string()),
        };
    }
    let latest_version = tag.trim_start_matches(['v', 'V']).to_string();
    let mut assets: Vec<UpdateAsset> = Vec::new();
    if let Some(list) = value.get("assets").and_then(|v| v.as_array()) {
        for asset in list {
            let name = asset.get("name").and_then(|v| v.as_str()).unwrap_or("").to_string();
            let url = asset.get("browser_download_url").and_then(|v| v.as_str()).unwrap_or("").to_string();
            let size = asset.get("size").and_then(|v| v.as_u64()).unwrap_or(0);
            if name.to_lowercase().ends_with(".exe") || name.to_lowercase().ends_with(".msi") {
                assets.push(UpdateAsset { name, url, size });
            }
        }
    }
    let available = is_newer(&latest_version, &current);
    UpdateResult {
        status: if available { "available".into() } else { "up_to_date".into() },
        current_version: current,
        latest_version: Some(latest_version),
        release_name: value.get("name").and_then(|v| v.as_str()).map(|s| s.to_string()),
        release_url: value
            .get("html_url")
            .and_then(|v| v.as_str())
            .map(|s| s.to_string())
            .or_else(|| Some(RELEASES_PAGE.into())),
        notes: value.get("body").and_then(|v| v.as_str()).map(|s| s.to_string()),
        published_at: value.get("published_at").and_then(|v| v.as_str()).map(|s| s.to_string()),
        assets,
        message: None,
    }
}

pub fn open_url_inner(url: &str) -> Result<(), String> {
    let trimmed = url.trim();
    if !(trimmed.starts_with("https://") || trimmed.starts_with("http://")) {
        return Err("Only web links can be opened.".into());
    }
    crate::winapi::shell_open(trimmed, None)
}

pub fn submit_feedback_inner(category: &str, message: &str) -> Result<(), String> {
    let category = category.trim();
    if !["bug", "suggestion", "other"].contains(&category) {
        return Err("invalid_category".into());
    }
    let message = message.trim();
    let count = message.chars().count();
    if count < 5 {
        return Err("too_short".into());
    }
    if count > 2000 {
        return Err("too_long".into());
    }
    let body = serde_json::json!({
        "category": category,
        "message": message,
        "app_version": env!("CARGO_PKG_VERSION"),
    })
    .to_string();
    let output = Command::new("curl.exe")
        .args([
            "-sS",
            "-L",
            "--max-time",
            "20",
            "-X",
            "POST",
            FEEDBACK_ENDPOINT,
            "-H",
            "Content-Type: application/json",
            "-H",
            "Accept: application/json",
            "--data-raw",
            &body,
        ])
        .creation_flags(CREATE_NO_WINDOW)
        .output()
        .map_err(|_| "network".to_string())?;
    let stdout = String::from_utf8_lossy(&output.stdout);
    let stdout_trimmed = stdout.trim();
    if stdout_trimmed.len() > 8192 {
        return Err("invalid_response".into());
    }
    let parsed: Option<Value> = serde_json::from_str(stdout_trimmed).ok();
    let success = parsed
        .as_ref()
        .and_then(|v| v.get("success"))
        .and_then(|v| v.as_bool())
        .unwrap_or(false);
    if output.status.success() && success {
        return Ok(());
    }
    let error_text = parsed
        .as_ref()
        .and_then(|v| v.get("error").or_else(|| v.get("message")))
        .and_then(|v| v.as_str())
        .unwrap_or("")
        .to_string();
    if output.status.success() {
        if error_text.to_lowercase().contains("rate") {
            return Err("rate_limited".into());
        }
        return Err("rejected".into());
    }
    let stderr = String::from_utf8_lossy(&output.stderr).to_lowercase();
    if stderr.contains("429") || error_text.contains("429") || error_text.to_lowercase().contains("rate") {
        return Err("rate_limited".into());
    }
    Err("network".into())
}
