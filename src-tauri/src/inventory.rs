//! Installed application inventory.
//!
//! This is a faithful port of the WPF edition's discovery pipeline:
//! * `WindowsInventoryService`: reads the four registry views (HKLM/HKCU x 64/32),
//!   resolves install locations through `InstallationPathResolver`, gathers icon
//!   candidates (DisplayIcon, App Paths, uninstaller executable) and keeps every
//!   registered product (updates and managed entries included, like WPF).
//! * `StorePackageService`: reads the AppModel package repository, parses each
//!   `AppxManifest.xml`, excludes helper/framework packages, resolves localized
//!   display names and the package logo, then groups side-by-side registrations.
//! * `LauncherInventoryService`: Steam libraries and Epic manifests.
//! * `InventoryMerger`: groups records that describe the same installation and
//!   combines them the same way WPF does.

use std::collections::{HashMap, HashSet};
use std::fs;
use std::path::{Path, PathBuf};
use std::time::{Duration, Instant};

use winreg::enums::{
    HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_READ, KEY_WOW64_32KEY, KEY_WOW64_64KEY,
};
use winreg::RegKey;

use crate::models::Program;
use crate::state::{AppState, CachedInventory};
use crate::util::{expand_env, fnv1a};
use crate::winapi;

// ---------------------------------------------------------------------------
// Small registry helpers
// ---------------------------------------------------------------------------

fn reg_string(key: &RegKey, name: &str) -> String {
    match key.get_value::<String, _>(name) {
        Ok(v) => v.trim().to_string(),
        Err(_) => String::new(),
    }
}

fn reg_u32(key: &RegKey, name: &str) -> Option<u32> {
    if let Ok(v) = key.get_value::<u32, _>(name) {
        return Some(v);
    }
    if let Ok(v) = key.get_value::<u64, _>(name) {
        return Some(v as u32);
    }
    if let Ok(v) = key.get_value::<String, _>(name) {
        if let Ok(parsed) = v.trim().parse::<u64>() {
            return Some(parsed.min(u32::MAX as u64) as u32);
        }
    }
    None
}

fn reg_size_kb(key: &RegKey, name: &str) -> Option<u64> {
    if let Ok(v) = key.get_value::<u32, _>(name) {
        return if v > 0 { Some(v as u64) } else { None };
    }
    if let Ok(v) = key.get_value::<u64, _>(name) {
        return if v > 0 { Some(v) } else { None };
    }
    if let Ok(v) = key.get_value::<String, _>(name) {
        if let Ok(parsed) = v.trim().parse::<i64>() {
            return if parsed > 0 { Some(parsed as u64) } else { None };
        }
    }
    None
}

/// Extracts the usable path from a shell command / icon reference
/// (`"C:\x\app.exe",0`, `C:\x\app.exe -uninstall`, ...).
fn executable_from_command(input: &str) -> String {
    let expanded = expand_env(input.trim());
    let text = expanded.trim();
    if let Some(rest) = text.strip_prefix('"') {
        if let Some(end) = rest.find('"') {
            return rest[..end].to_string();
        }
        return rest.to_string();
    }
    let lower = text.to_lowercase();
    if let Some(index) = lower.find(".exe") {
        return text[..index + 4].trim().to_string();
    }
    if let Some(index) = lower.find(".ico") {
        return text[..index + 4].trim().to_string();
    }
    if let Some(index) = lower.find(".dll") {
        return text[..index + 4].trim().to_string();
    }
    String::new()
}

fn clean_icon(raw: &str) -> String {
    let trimmed = raw.trim();
    let without_index = if let Some(stripped) = trimmed.strip_prefix('"') {
        match stripped.find('"') {
            Some(end) => stripped[..end].to_string(),
            None => stripped.to_string(),
        }
    } else {
        match trimmed.rfind(',') {
            Some(idx)
                if trimmed[idx + 1..]
                    .trim()
                    .chars()
                    .all(|c| c.is_ascii_digit() || c == '-') =>
            {
                trimmed[..idx].trim().to_string()
            }
            _ => trimmed.to_string(),
        }
    };
    expand_env(&without_index)
}

fn parse_install_date(raw: &str) -> String {
    let digits: String = raw.chars().filter(|c| c.is_ascii_digit()).collect();
    if digits.len() == 8 {
        format!("{}-{}-{}", &digits[0..4], &digits[4..6], &digits[6..8])
    } else {
        raw.trim().to_string()
    }
}

fn env_dir(name: &str) -> String {
    std::env::var(name).unwrap_or_default()
}

fn is_fully_qualified(path: &str) -> bool {
    let bytes = path.as_bytes();
    if bytes.len() >= 3 && bytes[0].is_ascii_alphabetic() && bytes[1] == b':' && bytes[2] == b'\\' {
        return true;
    }
    path.starts_with("\\\\")
}

/// `InventoryMerger.NormalizePath`: expanded absolute path, trailing separators
/// removed, and empty for shared/system roots where the rows are not products.
fn normalize_path(value: &str) -> String {
    let expanded = expand_env(value.trim().trim_matches('"')).replace('/', "\\");
    if !is_fully_qualified(&expanded) {
        return String::new();
    }
    let mut path = expanded;
    while path.len() > 3 && path.ends_with('\\') {
        path.pop();
    }
    let lower = path.to_lowercase();
    let shared = [
        env_dir("ProgramFiles"),
        env_dir("ProgramFiles(x86)"),
        env_dir("SystemRoot"),
        env_dir("ProgramData"),
        env_dir("APPDATA"),
        env_dir("LOCALAPPDATA"),
    ];
    for root in shared {
        let root = root.trim_end_matches('\\').to_lowercase();
        if !root.is_empty() && lower == root {
            return String::new();
        }
    }
    let drive_root = format!("{}:\\", &lower[..1.min(lower.len())]);
    if lower == drive_root {
        return String::new();
    }
    if lower.ends_with("\\steamapps\\common") {
        return String::new();
    }
    path
}

/// Stricter variant used only to resolve the registered install directory:
/// WPF accepts an `InstallLocation` that points at a shared folder, it just
/// does not use it as a merge key. For display we keep the registered path.
fn normalize_registered_location(raw: &str) -> String {
    let v = expand_env(raw.trim().trim_matches('"'));
    let trimmed = v.trim_end_matches(['\\', '/']);
    if trimmed.len() == 2 && trimmed.ends_with(':') {
        format!("{}\\", trimmed)
    } else if is_fully_qualified(&v) {
        v
    } else {
        trimmed.to_string()
    }
}

/// `InstallationPathResolver.NormalizeProduct`: drops version suffixes and
/// bitness markers, then keeps letters/digits only.
pub(crate) fn normalize_product(name: &str) -> String {
    let lower = name.to_lowercase();
    let chars: Vec<char> = lower.chars().collect();
    let mut stripped = String::new();
    let mut i = 0usize;
    while i < chars.len() {
        let c = chars[i];
        if c == '(' {
            // Drop "(x64)" / "(x86)" / "(64-bit)" / "(32-bit)".
            let mut j = i + 1;
            let mut inner = String::new();
            while j < chars.len() && chars[j] != ')' {
                inner.push(chars[j]);
                j += 1;
            }
            let inner_trim = inner.trim();
            if matches!(
                inner_trim,
                "x64" | "x86" | "64-bit" | "32-bit" | "64 bit" | "32 bit"
            ) {
                i = (j + 1).min(chars.len());
                continue;
            }
        }
        // A token such as "v1.2", "1.2.3", "version 2.0.1-beta".
        if c.is_ascii_digit() {
            let boundary = i == 0
                || !chars[i - 1].is_ascii_alphanumeric()
                || (chars[i - 1] == 'v' && (i < 2 || !chars[i - 2].is_ascii_alphanumeric()));
            if boundary {
                // Look ahead for a dot-number sequence.
                let mut j = i;
                let mut has_dot = false;
                let mut digits_in_part = 0usize;
                while j < chars.len() {
                    let ch = chars[j];
                    if ch.is_ascii_digit() {
                        digits_in_part += 1;
                        j += 1;
                    } else if ch == '.' && j + 1 < chars.len() && chars[j + 1].is_ascii_digit() {
                        has_dot = true;
                        j += 1;
                    } else {
                        break;
                    }
                }
                if has_dot && digits_in_part >= 2 {
                    // Consume the trailing suffix like "-x64" / " beta".
                    while j < chars.len()
                        && (chars[j] == '-' || chars[j] == '.' || chars[j].is_ascii_alphanumeric())
                    {
                        j += 1;
                    }
                    // Also swallow a preceding "version " / "v" word.
                    let trimmed_len = stripped.trim_end().len();
                    let before = stripped[..trimmed_len].to_lowercase();
                    if before.ends_with("version") {
                        let cut = trimmed_len - "version".len();
                        stripped.truncate(cut);
                    } else if before.ends_with('v') {
                        stripped.truncate(trimmed_len - 1);
                    }
                    i = j;
                    continue;
                }
            }
        }
        stripped.push(c);
        i += 1;
    }
    stripped.chars().filter(|c| c.is_alphanumeric()).collect()
}

fn display_name_without_versions(name: &str) -> String {
    name.to_string()
}

/// `InstallationPathResolver.Resolve`.
fn resolve_location(name: &str, registered: &str, icon: &str, command: &str, app_paths: &HashMap<String, String>) -> String {
    if !normalize_path(registered).is_empty() {
        return normalize_registered_location(registered);
    }
    let product = normalize_product(name);
    if product.len() < 3 {
        return String::new();
    }
    let mut candidates: Vec<String> = Vec::new();
    if let Some(app) = app_paths.get(&product) {
        candidates.push(app.clone());
    }
    candidates.push(icon.to_string());
    candidates.push(command.to_string());
    for value in candidates {
        let executable = executable_from_command(&value);
        if executable.is_empty() || !is_fully_qualified(&executable) {
            continue;
        }
        let exe_path = Path::new(&executable);
        if !exe_path.is_file() {
            continue;
        }
        if let Some(parent) = exe_path.parent() {
            let parent_str = parent.to_string_lossy().to_string();
            let parent_name = parent
                .file_name()
                .and_then(|n| n.to_str())
                .map(normalize_product)
                .unwrap_or_default();
            if parent_name == product && !normalize_path(&parent_str).is_empty() {
                return parent_str;
            }
        }
    }
    String::new()
}

// ---------------------------------------------------------------------------
// Game classification
// ---------------------------------------------------------------------------
//
// Classification is evidence based: real games (Store/Xbox titles included)
// must not be mistaken for programs, and launchers, tools, editors, runtimes
// and creator apps must not be mistaken for games.

const NON_GAME_PRODUCT_TERMS: &[&str] = &[
    "launcher",
    "client",
    "uninstaller",
    "installer",
    "updater",
    "redistributable",
    "runtime",
    "framework",
    "library",
    "sdk",
    "driver",
    "overlay",
    "benchmark",
    "profiler",
    "debugger",
    "compiler",
    "toolkit",
    "tool",
    "devkit",
    "development kit",
    "mod manager",
    "mod organizer",
    "modding",
    "mod kit",
    "mod tool",
    "server",
    "anti-cheat",
    "anticheat",
    "vanguard",
    "studio",
    "editor",
    "creator",
    "engine",
    "game bar",
    "gamebar",
    "gameloop",
    "game loop",
    "gamemaker",
    "game maker",
    "gameready",
    "game ready",
    "gameinput",
    "game input",
    "game center",
    "gaming services",
    "gaming app",
    "game overlay",
    "gaming overlay",
    "xbox insider",
    "xbox accessories",
    "xbox game bar",
    "xbox console companion",
    "controller",
    "companion",
    "social club",
    "steam",
    "steamvr",
    "steamtools",
    "origin",
    "uplay",
    "ea app",
    "ea desktop",
    "battle.net",
    "gog galaxy",
    "ubisoft connect",
    "riot client",
    "epic games launcher",
    "rockstar games launcher",
    "cheat engine",
    "auto clicker",
    "google play games",
    "game pass",
    "wallpaper engine",
];

/// Game publishers and studios. A product from one of these publishers is a
/// game unless its own product name is a launcher, tool, SDK, editor, etc.
const GAME_PUBLISHER_TERMS: &[&str] = &[
    "roblox",
    "mojang",
    "microsoft studios",
    "xbox game studios",
    "xbox game publishing",
    "playground games",
    "turn 10",
    "343 industries",
    "halo studios",
    "rare",
    "the coalition",
    "obsidian entertainment",
    "inxile",
    "undead labs",
    "double fine",
    "ninja theory",
    "compulsion games",
    "world's edge",
    "bethesda",
    "zenimax",
    "id software",
    "arkane",
    "machinegames",
    "tango gameworks",
    "blizzard",
    "activision",
    "electronic arts",
    "ea games",
    "ea sports",
    "motive studio",
    "dice",
    "bioware",
    "maxis",
    "popcap",
    "ubisoft",
    "rockstar",
    "riot games",
    "valve",
    "epic games",
    "bandai namco",
    "square enix",
    "2k",
    "take-two",
    "warner bros",
    "sega",
    "capcom",
    "cd projekt",
    "krafton",
    "psyonix",
    "respawn",
    "digital extremes",
    "grinding gear games",
    "paradox",
    "larian",
    "fromsoftware",
    "koei tecmo",
    "atlus",
    "devolver",
    "team17",
    "focus entertainment",
    "thq nordic",
    "deep silver",
    "505 games",
    "frontier developments",
    "creative assembly",
    "firaxis",
    "supergiant games",
    "klei entertainment",
    "re-logic",
    "chucklefish",
    "innersloth",
    "mediatonic",
    "nexon",
    "ncsoft",
    "pearl abyss",
    "daybreak game",
    "hi-rez",
    "wargaming",
    "gaijin",
    "gameloft",
    "rovio",
    "supercell",
    "playrix",
    "zynga",
    "hoyoverse",
    "mihoyo",
    "wayforward",
    "behaviour interactive",
    "11 bit studios",
    "techland",
    "people can fly",
    "gsc game world",
    "bohemia interactive",
    "rebellion",
    "criterion",
    "king",
    "king.com",
    "outfit7",
    "scopely",
    "niantic",
    "ppy",
];

/// Game titles, franchises and casual game names. Matching is word based, so
/// `prey` does not match `display` and `hades` does not match `shades`.
const GAME_TITLE_TERMS: &[&str] = &[
    "roblox",
    "minecraft",
    "osu",
    "fortnite",
    "valorant",
    "league of legends",
    "teamfight tactics",
    "dota",
    "counter-strike",
    "overwatch",
    "diablo",
    "starcraft",
    "warcraft",
    "hearthstone",
    "world of warcraft",
    "heroes of the storm",
    "apex legends",
    "titanfall",
    "battlefield",
    "need for speed",
    "the sims",
    "mass effect",
    "dragon age",
    "plants vs. zombies",
    "bejeweled",
    "fifa",
    "madden",
    "ea sports",
    "star wars",
    "it takes two",
    "unravel",
    "a way out",
    "skate",
    "dead space",
    "command & conquer",
    "assassin's creed",
    "far cry",
    "rainbow six",
    "splinter cell",
    "ghost recon",
    "watch dogs",
    "for honor",
    "prince of persia",
    "rayman",
    "just dance",
    "trackmania",
    "the division",
    "the crew",
    "riders republic",
    "steep",
    "skull and bones",
    "brawlhalla",
    "anno",
    "settlers",
    "might and magic",
    "might & magic",
    "mario + rabbids",
    "valiant hearts",
    "child of light",
    "beyond good and evil",
    "xdefiant",
    "star wars outlaws",
    "sea of thieves",
    "forza",
    "halo",
    "gears",
    "age of empires",
    "age of mythology",
    "flight simulator",
    "state of decay",
    "grounded",
    "psychonauts",
    "hellblade",
    "ori and the",
    "starfield",
    "hi-fi rush",
    "redfall",
    "avowed",
    "south of midnight",
    "perfect dark",
    "killer instinct",
    "crackdown",
    "sunset overdrive",
    "quantum break",
    "the elder scrolls",
    "elder scrolls",
    "skyrim",
    "fallout",
    "doom",
    "wolfenstein",
    "quake",
    "dishonored",
    "prey",
    "deathloop",
    "ghostwire",
    "the evil within",
    "witcher",
    "cyberpunk",
    "thronebreaker",
    "gwent",
    "grand theft auto",
    "red dead",
    "max payne",
    "mafia",
    "saints row",
    "sleeping dogs",
    "just cause",
    "borderlands",
    "bioshock",
    "metro exodus",
    "stalker",
    "crysis",
    "destiny 2",
    "path of exile",
    "warframe",
    "guild wars",
    "elder scrolls online",
    "final fantasy",
    "black desert",
    "lost ark",
    "new world",
    "throne and liberty",
    "runescape",
    "albion online",
    "eve online",
    "world of tanks",
    "world of warships",
    "world of warplanes",
    "war thunder",
    "crossout",
    "enlisted",
    "warface",
    "escape from tarkov",
    "hunt showdown",
    "dead by daylight",
    "outlast",
    "phasmophobia",
    "lethal company",
    "helldivers",
    "deep rock galactic",
    "left 4 dead",
    "back 4 blood",
    "killing floor",
    "payday",
    "resident evil",
    "monster hunter",
    "street fighter",
    "devil may cry",
    "mega man",
    "ace attorney",
    "dragon's dogma",
    "tekken",
    "soulcalibur",
    "pac-man",
    "little nightmares",
    "nioh",
    "ninja gaiden",
    "dead or alive",
    "sword art online",
    "naruto",
    "dragon ball",
    "one piece",
    "dragon quest",
    "kingdom hearts",
    "nier",
    "octopath",
    "persona 3",
    "persona 4",
    "persona 5",
    "sonic",
    "yakuza",
    "like a dragon",
    "total war",
    "football manager",
    "two point",
    "alien isolation",
    "company of heroes",
    "tomb raider",
    "hitman",
    "solitaire",
    "mahjong",
    "minesweeper",
    "sudoku",
    "jigsaw",
    "wordament",
    "bingo",
    "crossword",
    "chess",
    "checkers",
    "backgammon",
    "monopoly",
    "scrabble",
    "trivia",
    "candy crush",
    "among us",
    "fall guys",
    "call of duty",
    "crash bandicoot",
    "spyro",
    "tony hawk",
    "mortal kombat",
    "injustice",
    "batman",
    "lego",
    "hogwarts",
    "harry potter",
    "middle-earth",
    "shadow of mordor",
    "shadow of war",
    "dying light",
    "dead island",
    "mad max",
    "genshin",
    "honkai",
    "zenless",
    "wuthering waves",
    "tower of fantasy",
    "punishing gray",
    "arknights",
    "azur lane",
    "granblue",
    "blue archive",
    "infinity nikki",
    "love and deepspace",
    "life makeover",
    "stardew valley",
    "hollow knight",
    "hades",
    "dead cells",
    "slay the spire",
    "balatro",
    "cuphead",
    "celeste",
    "terraria",
    "starbound",
    "subnautica",
    "outer wilds",
    "vampire survivors",
    "risk of rain",
    "valheim",
    "7 days to die",
    "project zomboid",
    "rimworld",
    "factorio",
    "satisfactory",
    "kerbal",
    "prison architect",
    "cities skylines",
    "surviving mars",
    "stellaris",
    "crusader kings",
    "europa universalis",
    "hearts of iron",
    "battle brothers",
    "slime rancher",
    "rocket league",
    "jujutsu kaisen",
    "demon slayer",
    "my hero academia",
    "attack on titan",
    "asphalt",
    "angry birds",
    "talking tom",
    "subway surfers",
    "clash of clans",
    "clash royale",
    "brawl stars",
    "hay day",
    "gardenscapes",
    "homescapes",
    "fishdom",
    "township",
    "monopoly go",
    "words with friends",
    "fruit ninja",
    "jetpack joyride",
    "geometry dash",
    "temple run",
    "hill climb racing",
    "8 ball pool",
    "bubble shooter",
    "zuma",
    "peggle",
    "flappy",
    "super meat boy",
    "binding of isaac",
    "enter the gungeon",
    "darkest dungeon",
    "microsoft flight",
    "microsoft solitaire",
    "microsoft mahjong",
    "microsoft minesweeper",
    "microsoft sudoku",
    "microsoft jigsaw",
    "microsoft bingo",
    "microsoft ultimate word",
];

/// A Store package is never a game when its identity or display name points
/// at a creator tool, editor, helper, service or companion app. Unlike regular
/// programs, `launcher` is not listed here because Store game launchers such
/// as the Minecraft Launcher belong to their game.
const STORE_GAME_ANTI_TERMS: &[&str] = &[
    "studio",
    "creator",
    "editor",
    "sdk",
    "runtime",
    "redistributable",
    "driver",
    "helper",
    "server",
    "uninstaller",
    "installer",
    "toolkit",
    "benchmark",
    "profiler",
    "debugger",
    "compiler",
    "mod manager",
    "mod organizer",
    "anti-cheat",
    "anticheat",
    "game bar",
    "gamebar",
    "overlay",
    "companion",
    "controller",
    "accessories",
    "insider",
    "gaming services",
    "gaming app",
    "xbox app",
    "xbox game bar",
    "xbox insider",
    "xbox console companion",
    "gaming overlay",
    "game overlay",
    "gamemaker",
    "game maker",
    "pc manager",
    "media player",
];

/// Splits a name, publisher or package identity into lowercase words.
/// CamelCase, letter/digit transitions and punctuation are separators so
/// `RobloxGDK`, `Horizon5`, `Battle.net` and `osu!` all yield usable words.
fn normalized_words(value: &str) -> Vec<String> {
    let chars: Vec<char> = value.chars().collect();
    let mut words: Vec<String> = Vec::new();
    let mut current = String::new();
    for (index, &ch) in chars.iter().enumerate() {
        if !ch.is_alphanumeric() {
            if !current.is_empty() {
                words.push(std::mem::take(&mut current));
            }
            continue;
        }
        if !current.is_empty() {
            let previous = chars[index - 1];
            let next = chars.get(index + 1).copied();
            let camel = ch.is_uppercase()
                && (previous.is_lowercase()
                    || previous.is_ascii_digit()
                    || (previous.is_uppercase() && next.map_or(false, |n| n.is_lowercase())));
            let digit_boundary = (ch.is_ascii_digit() && previous.is_ascii_alphabetic())
                || (ch.is_alphabetic() && previous.is_ascii_digit());
            if camel || digit_boundary {
                words.push(std::mem::take(&mut current));
            }
        }
        current.extend(ch.to_lowercase());
    }
    if !current.is_empty() {
        words.push(current);
    }
    words
}

/// Matches a keyword when its words appear consecutively. Joined spellings
/// match too (`sea of thieves` matches `SeaofThieves`), while unrelated
/// substrings never match (`prey` never matches `display`).
fn words_contain_keyword(words: &[String], keyword: &str) -> bool {
    let key = normalized_words(keyword);
    if key.is_empty() || words.is_empty() {
        return false;
    }
    let compact: String = key.concat();
    for start in 0..words.len() {
        let mut joined = String::new();
        for word in &words[start..] {
            joined.push_str(word);
            if joined.len() > compact.len() {
                break;
            }
            if joined == compact {
                return true;
            }
        }
    }
    false
}

fn has_keyword(words: &[String], keywords: &[&str]) -> bool {
    keywords
        .iter()
        .any(|keyword| words_contain_keyword(words, keyword))
}

fn is_game_name(name: &str, publisher: &str) -> bool {
    let name_words = normalized_words(name);
    if name_words.is_empty() {
        return false;
    }
    // Products such as launchers, editors, SDKs and runtimes stay programs even
    // when a game publisher makes them.
    if has_keyword(&name_words, NON_GAME_PRODUCT_TERMS) {
        return false;
    }
    let publisher_words = normalized_words(publisher);
    if has_keyword(&publisher_words, GAME_PUBLISHER_TERMS) {
        return true;
    }
    if has_keyword(&name_words, GAME_TITLE_TERMS) {
        return true;
    }
    has_keyword(&name_words, &["game", "games"])
}

fn contains_ascii_case_insensitive(haystack: &str, needle: &str) -> bool {
    let hay = haystack.as_bytes();
    let pin = needle.as_bytes();
    !pin.is_empty() && hay.len() >= pin.len() && hay.windows(pin.len()).any(|w| w.eq_ignore_ascii_case(pin))
}

/// GDK/Xbox packages ship a MicrosoftGame.config XML file with a `<Game>`
/// root. Its presence is a strong, non-name-based game signal.
fn store_has_gdk_game_config(root: &str) -> bool {
    for name in ["MicrosoftGame.config", "MicrosoftGame.Config"] {
        let path = Path::new(root).join(name);
        let Ok(metadata) = fs::metadata(&path) else {
            continue;
        };
        if !metadata.is_file() || metadata.len() > 256 * 1024 {
            continue;
        }
        let Ok(raw) = fs::read(&path) else {
            continue;
        };
        let text = String::from_utf8_lossy(&raw);
        if text.contains("<Game") {
            return true;
        }
    }
    false
}

fn is_store_game(identity: &str, name: &str, publisher: &str, manifest: &str, root: &str) -> bool {
    let identity_words = normalized_words(identity);
    let name_words = normalized_words(name);
    if has_keyword(&identity_words, STORE_GAME_ANTI_TERMS)
        || has_keyword(&name_words, STORE_GAME_ANTI_TERMS)
    {
        return false;
    }
    let publisher_words = normalized_words(publisher);
    if has_keyword(&publisher_words, GAME_PUBLISHER_TERMS) {
        return true;
    }
    if has_keyword(&identity_words, GAME_TITLE_TERMS) || has_keyword(&name_words, GAME_TITLE_TERMS) {
        return true;
    }
    if has_keyword(&name_words, &["game", "games"]) {
        return true;
    }
    // Xbox Live protocol declarations (ms-xbl-*) are only used by games.
    if contains_ascii_case_insensitive(manifest, "ms-xbl-") {
        return true;
    }
    store_has_gdk_game_config(root)
}

// ---------------------------------------------------------------------------
// Windows registry inventory
// ---------------------------------------------------------------------------

const UNINSTALL_SUBKEY: &str = r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

fn read_app_paths(base: &RegKey, flags: u32) -> HashMap<String, String> {
    let mut map = HashMap::new();
    let Ok(paths) = base.open_subkey_with_flags(
        r"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths",
        KEY_READ | flags,
    ) else {
        return map;
    };
    for name in paths.enum_keys().flatten() {
        let Ok(key) = paths.open_subkey_with_flags(&name, KEY_READ | flags) else {
            continue;
        };
        let target = clean_icon(&reg_string(&key, ""));
        if !target.is_empty() && Path::new(&target).is_file() {
            let product = normalize_product(
                Path::new(&name)
                    .file_stem()
                    .and_then(|s| s.to_str())
                    .unwrap_or(&name),
            );
            if !product.is_empty() {
                map.insert(product, target);
            }
        }
    }
    map
}

/// True only for an `msiexec` install/package command. Arbitrary vendor
/// executables registered as ModifyPath launch repair/settings UI and must
/// never be treated as an uninstall command.
fn is_msi_install_command(raw: &str) -> bool {
    let trimmed = raw.trim();
    if trimmed.is_empty() || trimmed.contains(['\r', '\n', '\0']) {
        return false;
    }
    let expanded = expand_env(trimmed);
    let Some(parts) = winapi::split_command_line(&expanded) else {
        return false;
    };
    let Some(first) = parts.first() else {
        return false;
    };
    let name = Path::new(first.trim_matches('"'))
        .file_name()
        .map(|n| n.to_string_lossy().to_ascii_lowercase())
        .unwrap_or_default();
    if name != "msiexec.exe" && name != "msiexec" {
        return false;
    }
    parts.iter().skip(1).any(|argument| {
        let lower = argument.to_ascii_lowercase();
        lower == "/i" || lower == "/package" || lower.starts_with("/i") || lower.starts_with("/package")
    })
}

fn scan_registry_view(
    hkey: winreg::HKEY,
    hive_name: &str,
    flags: u32,
    out: &mut Vec<Program>,
) {
    let root = RegKey::predef(hkey);
    let Ok(uninstall) = root.open_subkey_with_flags(UNINSTALL_SUBKEY, KEY_READ | flags) else {
        return;
    };
    let app_paths = read_app_paths(&root, flags);
    let mut names: Vec<String> = uninstall.enum_keys().flatten().collect();
    names.sort();
    for key_name in names {
        let Ok(key) = uninstall.open_subkey_with_flags(&key_name, KEY_READ | flags) else {
            continue;
        };
        let name = reg_string(&key, "DisplayName");
        if name.trim().is_empty() || reg_u32(&key, "SystemComponent") == Some(1) {
            continue;
        }
        let size_kb = reg_size_kb(&key, "EstimatedSize");
        let uninstall_string = reg_string(&key, "UninstallString");
        let quiet_string = reg_string(&key, "QuietUninstallString");
        let modify_string = reg_string(&key, "ModifyPath");
        let windows_installer = reg_u32(&key, "WindowsInstaller") == Some(1);
        // Mirror WPF UninstallCommandService.ResolveRegistered: the raw
        // UninstallString is authoritative, QuietUninstallString is the first
        // fallback, and ModifyPath is usable only when it is an MSI install
        // command that can be converted to an exact /X removal. A Windows
        // Installer product GUID supplies the official MSI route when no
        // usable command was registered.
        let effective_command = if !uninstall_string.trim().is_empty() {
            uninstall_string.clone()
        } else if !quiet_string.trim().is_empty() {
            quiet_string.clone()
        } else if is_msi_install_command(&modify_string) {
            modify_string.clone()
        } else if windows_installer {
            crate::uninstall::normalized_guid(&key_name)
                .map(|guid| format!("msiexec.exe /X {}", guid))
                .unwrap_or_default()
        } else {
            String::new()
        };
        let command_raw = if effective_command.trim().is_empty() {
            uninstall_string.clone()
        } else {
            effective_command.clone()
        };
        let publisher = reg_string(&key, "Publisher");
        let version = reg_string(&key, "DisplayVersion");
        let icon_raw = reg_string(&key, "DisplayIcon");
        let icon_path = clean_icon(&icon_raw);
        let mut icons: Vec<String> = Vec::new();
        if !icon_raw.is_empty() {
            icons.push(icon_raw.clone());
        }
        let product = normalize_product(&name);
        if let Some(app_icon) = app_paths.get(&product) {
            icons.push(app_icon.clone());
        }
        let exe = executable_from_command(&uninstall_string);
        if !exe.is_empty() && is_fully_qualified(&exe) && Path::new(&exe).is_file() {
            icons.push(exe.clone());
        }
        let registered_location = reg_string(&key, "InstallLocation");
        let mut location = resolve_location(&name, &registered_location, &icon_path, &uninstall_string, &app_paths);
        if location.is_empty() {
            for candidate in &icons {
                location = resolve_location(&name, "", candidate, &command_raw, &app_paths);
                if !location.is_empty() {
                    break;
                }
            }
        }
        // Primary icon: DisplayIcon when it points at an existing file, then
        // the App Paths target, then the uninstaller executable.
        let mut primary_icon = String::new();
        for candidate in &icons {
            let cleaned = clean_icon(candidate);
            if !cleaned.is_empty() && Path::new(&cleaned).exists() {
                primary_icon = cleaned;
                break;
            }
        }
        if primary_icon.is_empty() {
            primary_icon = icon_path.clone();
        }

        let lower_cmd = uninstall_string.to_lowercase();
        let lower_key = key_name.to_lowercase();
        let mut identifier = {
            // Steam App <id> or steam://uninstall/<id>
            let mut found = String::new();
            let hay = format!("{} {}", lower_key, lower_cmd);
            for marker in ["steam app ", "steam://uninstall/"] {
                if let Some(pos) = hay.find(marker) {
                    let digits: String = hay[pos + marker.len()..]
                        .chars()
                        .take_while(|c| c.is_ascii_digit())
                        .collect();
                    if !digits.is_empty() {
                        found = format!("steam:{}", digits);
                        break;
                    }
                }
            }
            found
        };
        if identifier.is_empty() {
            let identity_location = if location.is_empty() {
                normalize_registered_location(&registered_location)
            } else {
                location.clone()
            };
            identifier = crate::launchers::identifier_for_registration(
                &name,
                &key_name,
                &publisher,
                &identity_location,
                &effective_command,
            );
        }

        let registry_key = format!("{}\\{}\\{}", hive_name, UNINSTALL_SUBKEY, key_name);
        let mut program = Program::empty(&name);
        program.id = format!(
            "{:016x}",
            fnv1a(&format!(
                "reg|{}|{}|{}|{}|{}",
                hive_name,
                UNINSTALL_SUBKEY,
                key_name,
                name,
                version
            ))
        );
        program.publisher = publisher.clone();
        program.version = version;
        program.location = if location.is_empty() {
            normalize_registered_location(&registered_location)
        } else {
            location
        };
        program.icon_path = primary_icon;
        program.size_kb = size_kb;
        program.size_bytes = size_kb.map(|kb| kb.saturating_mul(1024));
        program.source = "Windows".into();
        program.identifier = identifier;
        program.install_date = parse_install_date(&reg_string(&key, "InstallDate"));
        let url = {
            let u = reg_string(&key, "URLInfoAbout");
            if u.is_empty() {
                reg_string(&key, "URLUpdateInfo")
            } else {
                u
            }
        };
        program.url = url;
        program.registry_key = registry_key;
        program.registry_subkey = key_name.clone();
        program.is_game = is_game_name(&name, &publisher);
        program.uninstall = effective_command;
        program.quiet_uninstall = quiet_string;
        program.icon_candidates = icons;
        program.publisher = display_name_without_versions(&program.publisher);
        out.push(program);
    }
}

fn scan_registry_programs() -> Vec<Program> {
    let mut raw: Vec<Program> = Vec::new();
    scan_registry_view(HKEY_LOCAL_MACHINE, "HKLM", KEY_WOW64_64KEY, &mut raw);
    scan_registry_view(HKEY_LOCAL_MACHINE, "HKLM", KEY_WOW64_32KEY, &mut raw);
    scan_registry_view(HKEY_CURRENT_USER, "HKCU", KEY_WOW64_64KEY, &mut raw);
    scan_registry_view(HKEY_CURRENT_USER, "HKCU", KEY_WOW64_32KEY, &mut raw);

    // Deduplicate rows that the same ARP key exposes through both views: the
    // identity is hive + key path + values, never the registry view.
    let mut seen: HashSet<String> = HashSet::new();
    let mut out: Vec<Program> = Vec::new();
    for program in raw {
        let key = format!(
            "{}|{}|{}|{}|{}",
            program.registry_key.to_lowercase(),
            program.name.trim().to_lowercase(),
            program.version.trim().to_lowercase(),
            program.uninstall.trim().to_lowercase(),
            program.location.trim().to_lowercase()
        );
        if !seen.insert(key) {
            continue;
        }
        out.push(program);
    }
    out
}

// ---------------------------------------------------------------------------
// Microsoft Store packages (AppModel manifest scan, like WPF StorePackageService)
// ---------------------------------------------------------------------------

const STORE_REPOSITORY: &str =
    r"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

const EXCLUDED_IDENTITIES: &[&str] = &[
    "Microsoft.WindowsStore",
    "Microsoft.StorePurchaseApp",
    "Microsoft.GamingServices",
    "Microsoft.GamingApp",
    "Microsoft.XboxGamingOverlay",
    "Microsoft.XboxGameOverlay",
    "Microsoft.Xbox.TCUI",
    "Microsoft.XboxIdentityProvider",
    "Microsoft.XboxSpeechToTextOverlay",
    "Microsoft.XboxApp",
    "Microsoft.DesktopAppInstaller",
    "Microsoft.SecHealthUI",
];

const EXCLUDED_IDENTITY_PREFIXES: &[&str] = &[
    "MicrosoftCorporationII.WinAppRuntime",
    "Microsoft.WindowsAppRuntime",
    "MicrosoftCorporationII.QuickAssist",
    "Microsoft.UI.Xaml",
    "Microsoft.VCLibs",
    "Microsoft.NET.Native",
    "MicrosoftWindows.",
];

fn is_safe_full_name(value: &str) -> bool {
    !value.is_empty()
        && value.len() <= 256
        && value
            .chars()
            .all(|c| c.is_ascii_alphanumeric() || c == '.' || c == '_' || c == '-')
}

/// True while the exact per-user Store package registration exists in the
/// AppModel repository. Mirrors WPF `StorePackageService.IsPackageRegistered`:
/// invalid identities and unreadable keys count as registered, so removal is
/// never verified from a malformed name or a failed read.
pub fn store_package_registered(full_name: &str) -> bool {
    let full_name = full_name.trim();
    if !is_safe_full_name(full_name) {
        return true;
    }
    let hkcu = RegKey::predef(HKEY_CURRENT_USER);
    let path = format!(r"{}\{}", STORE_REPOSITORY, full_name);
    match hkcu.open_subkey_with_flags(&path, KEY_READ) {
        Ok(_) => true,
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => false,
        Err(_) => true,
    }
}

fn is_safe_identity(value: &str) -> bool {
    !value.is_empty()
        && value.len() <= 200
        && value
            .chars()
            .all(|c| c.is_ascii_alphanumeric() || c == '.' || c == '-')
}

fn store_identity_excluded(identity: &str) -> bool {
    EXCLUDED_IDENTITIES
        .iter()
        .any(|item| item.eq_ignore_ascii_case(identity))
        || EXCLUDED_IDENTITY_PREFIXES.iter().any(|prefix| {
            identity.len() >= prefix.len() && identity[..prefix.len()].eq_ignore_ascii_case(prefix)
        })
}

fn family_from_full_name(full_name: &str) -> String {
    if !is_safe_full_name(full_name) {
        return String::new();
    }
    let Some(first) = full_name.find('_') else {
        return String::new();
    };
    let Some(last) = full_name.rfind('_') else {
        return String::new();
    };
    if first == 0 || last <= first || last == full_name.len() - 1 {
        return String::new();
    }
    let family = format!("{}_{}", &full_name[..first], &full_name[last + 1..]);
    let valid = family.split_once('_').map(|(name, publisher)| {
        !name.is_empty()
            && name
                .chars()
                .all(|c| c.is_ascii_alphanumeric() || c == '.' || c == '-')
            && !publisher.is_empty()
            && publisher.len() <= 40
            && publisher.chars().all(|c| c.is_ascii_alphanumeric())
    });
    if valid == Some(true) {
        family
    } else {
        String::new()
    }
}

/// Opens an XML element by local name (namespace prefixes ignored) and returns
/// the inner text between the opening and closing tags.
fn xml_element<'a>(text: &'a str, local: &str) -> Option<&'a str> {
    let mut search_from = 0usize;
    while let Some(rel) = text[search_from..].find('<') {
        let start = search_from + rel;
        let bytes = text.as_bytes();
        let mut i = start + 1;
        if i < bytes.len() && (bytes[i] == b'/' || bytes[i] == b'!' || bytes[i] == b'?') {
            search_from = start + 1;
            continue;
        }
        let name_start = i;
        while i < bytes.len() && !bytes[i].is_ascii_whitespace() && bytes[i] != b'>' && bytes[i] != b'/' {
            i += 1;
        }
        let qname = &text[name_start..i];
        let local_name = qname.rsplit(':').next().unwrap_or(qname);
        if local_name != local {
            search_from = start + 1;
            continue;
        }
        let open_end = match text[start..].find('>') {
            Some(end) => start + end,
            None => return None,
        };
        if open_end > start && bytes[open_end - 1] == b'/' {
            return Some("");
        }
        // Find the matching closing tag with the same qualified name.
        let close_plain = format!("</{}>", qname);
        if let Some(rel_close) = text[open_end + 1..].find(&close_plain) {
            let end = open_end + 1 + rel_close;
            return Some(&text[open_end + 1..end]);
        }
        // Closing tag may repeat the name with a different prefix spelling.
        let mut scan = open_end + 1;
        while let Some(rel_close) = text[scan..].find("</") {
            let close_start = scan + rel_close;
            let after = close_start + 2;
            let Some(gt) = text[after..].find('>') else { break };
            let cname = &text[after..after + gt];
            if cname.rsplit(':').next().unwrap_or(cname) == local {
                return Some(&text[open_end + 1..close_start]);
            }
            scan = after + gt + 1;
        }
        return None;
    }
    None
}

fn xml_attr(tag: &str, attr: &str) -> String {
    // Search for `attr="..."` or `attr='...'` preceded by whitespace.
    let bytes = tag.as_bytes();
    let mut from = 0usize;
    while let Some(rel) = tag[from..].find(attr) {
        let pos = from + rel;
        let before_ok = pos == 0 || bytes[pos - 1].is_ascii_whitespace();
        let after = pos + attr.len();
        if before_ok && after < bytes.len() && (bytes[after] == b'=' || bytes[after].is_ascii_whitespace()) {
            let mut i = after;
            while i < bytes.len() && bytes[i].is_ascii_whitespace() {
                i += 1;
            }
            if i < bytes.len() && bytes[i] == b'=' {
                i += 1;
                while i < bytes.len() && bytes[i].is_ascii_whitespace() {
                    i += 1;
                }
                if i < bytes.len() && (bytes[i] == b'"' || bytes[i] == b'\'') {
                    let quote = bytes[i] as char;
                    let value_start = i + 1;
                    if let Some(end_rel) = tag[value_start..].find(quote) {
                        return tag[value_start..value_start + end_rel].trim().to_string();
                    }
                }
            }
        }
        from = pos + attr.len();
    }
    String::new()
}

fn first_xml_tag(text: &str, local: &str) -> Option<String> {
    let mut search_from = 0usize;
    while let Some(rel) = text[search_from..].find('<') {
        let start = search_from + rel;
        let bytes = text.as_bytes();
        let mut i = start + 1;
        if i < bytes.len() && (bytes[i] == b'/' || bytes[i] == b'!' || bytes[i] == b'?') {
            search_from = start + 1;
            continue;
        }
        let name_start = i;
        while i < bytes.len() && !bytes[i].is_ascii_whitespace() && bytes[i] != b'>' && bytes[i] != b'/' {
            i += 1;
        }
        let qname = &text[name_start..i];
        if qname.rsplit(':').next().unwrap_or(qname) == local {
            if let Some(end_rel) = text[start..].find('>') {
                return Some(text[start..start + end_rel + 1].to_string());
            }
            return None;
        }
        search_from = start + 1;
    }
    None
}

fn clean_text(value: &str, maximum: usize) -> String {
    let mut out = String::new();
    let mut pending_space = false;
    for ch in value.trim().chars() {
        if ch.is_whitespace() || ch.is_control() {
            pending_space = !out.is_empty();
            continue;
        }
        if pending_space && !out.is_empty() {
            out.push(' ');
        }
        pending_space = false;
        out.push(ch);
        if out.chars().count() >= maximum {
            break;
        }
    }
    out.trim().to_string()
}

fn resolve_store_display_name(manifest_name: &str, registry_name: &str) -> String {
    let usable = |v: &str| {
        let t = v.trim();
        !t.is_empty() && !t.to_lowercase().starts_with("ms-resource:")
    };
    if usable(manifest_name) {
        return manifest_name.trim().to_string();
    }
    if usable(registry_name) {
        return registry_name.trim().to_string();
    }
    String::new()
}

fn read_store_package(full_name: &str, root: &str, registry_name: &str) -> Option<Program> {
    if !is_safe_full_name(full_name) || !is_fully_qualified(root) {
        return None;
    }
    let root_trimmed = root.trim_end_matches(['\\', '/']);
    if !Path::new(root_trimmed).is_dir() {
        return None;
    }
    let manifest_path = Path::new(root_trimmed).join("AppxManifest.xml");
    let raw = fs::read(&manifest_path).ok()?;
    if raw.len() > 2 * 1024 * 1024 {
        return None;
    }
    let text = String::from_utf8_lossy(&raw).to_string();
    let identity_tag = first_xml_tag(&text, "Identity")?;
    let identity_name = xml_attr(&identity_tag, "Name");
    let version = xml_attr(&identity_tag, "Version");
    if identity_name.is_empty() || version.is_empty() || !is_safe_identity(&identity_name) {
        return None;
    }
    let prefix = format!("{}_{}_", identity_name, version).to_lowercase();
    if !full_name.to_lowercase().starts_with(&prefix) {
        return None;
    }
    if store_identity_excluded(&identity_name) {
        return None;
    }
    let properties = xml_element(&text, "Properties")?;
    let prop = |local: &str| -> String {
        xml_element(properties, local)
            .map(|v| v.trim().to_string())
            .unwrap_or_default()
    };
    if prop("Framework").eq_ignore_ascii_case("true")
        || prop("ResourcePackage").eq_ignore_ascii_case("true")
    {
        return None;
    }
    // At least one application must be listed in the app list.
    let mut listed = false;
    let mut logo_fallback = String::new();
    let mut search = 0usize;
    while let Some(rel) = text[search..].find('<') {
        let start = search + rel;
        let bytes = text.as_bytes();
        let mut i = start + 1;
        if i < bytes.len() && (bytes[i] == b'/' || bytes[i] == b'!' || bytes[i] == b'?') {
            search = start + 1;
            continue;
        }
        let name_start = i;
        while i < bytes.len() && !bytes[i].is_ascii_whitespace() && bytes[i] != b'>' && bytes[i] != b'/' {
            i += 1;
        }
        let qname = &text[name_start..i];
        let Some(tag_end_rel) = text[start..].find('>') else { break };
        let tag = &text[start..start + tag_end_rel + 1];
        if qname.rsplit(':').next().unwrap_or(qname) == "VisualElements" {
            let entry = xml_attr(tag, "AppListEntry");
            if !entry.eq_ignore_ascii_case("none") {
                listed = true;
            }
            if logo_fallback.is_empty() {
                for key in ["Square44x44Logo", "Square150x150Logo", "Logo"] {
                    let value = xml_attr(tag, key);
                    if !value.is_empty() {
                        logo_fallback = value;
                        break;
                    }
                }
            }
        }
        search = start + tag_end_rel + 1;
    }
    if !listed {
        return None;
    }
    let display_name = resolve_store_display_name(&prop("DisplayName"), registry_name);
    let name = clean_text(&display_name, 200);
    if name.is_empty() {
        return None;
    }
    let publisher = clean_text(&prop("PublisherDisplayName"), 160);
    let family = family_from_full_name(full_name);
    if family.is_empty() {
        return None;
    }
    let mut icon_path = String::new();
    for logo in [prop("Logo"), logo_fallback] {
        if logo.is_empty() || !icon_path.is_empty() {
            continue;
        }
        let candidate = Path::new(root_trimmed).join(logo.replace('/', "\\").replace('\\', "\\"));
        if candidate.is_file() {
            icon_path = candidate.to_string_lossy().to_string();
        }
    }

    let is_game = is_store_game(&identity_name, &name, &publisher, &text, root_trimmed);
    let mut program = Program::empty(&name);
    program.id = format!("{:016x}", fnv1a(&format!("store|{}", full_name.to_lowercase())));
    program.publisher = publisher;
    program.version = version;
    program.location = root_trimmed.to_string();
    program.icon_path = icon_path;
    program.source = "Microsoft Store".into();
    program.identifier = format!("msstore:{}", family);
    program.is_store = true;
    program.package_full_name = full_name.to_string();
    program.package_family = family;
    program.registry_subkey = identity_name;
    program.is_game = is_game;
    Some(program)
}

fn compare_versions(left: &str, right: &str) -> std::cmp::Ordering {
    let parse = |v: &str| -> Vec<i64> {
        v.trim()
            .split('.')
            .map(|p| p.parse::<i64>().unwrap_or(0))
            .collect()
    };
    let a = parse(left);
    let b = parse(right);
    for index in 0..a.len().max(b.len()) {
        let x = a.get(index).copied().unwrap_or(0);
        let y = b.get(index).copied().unwrap_or(0);
        if x != y {
            return x.cmp(&y);
        }
    }
    left.cmp(right)
}

fn scan_store_programs() -> Vec<Program> {
    let hkcu = RegKey::predef(HKEY_CURRENT_USER);
    let Ok(repository) = hkcu.open_subkey_with_flags(STORE_REPOSITORY, KEY_READ) else {
        return Vec::new();
    };
    let program_files = env_dir("ProgramFiles");
    if program_files.is_empty() {
        return Vec::new();
    }
    let windows_apps = format!("{}\\WindowsApps", program_files.trim_end_matches('\\'))
        .to_lowercase();
    let mut packages: Vec<Program> = Vec::new();
    let mut names: Vec<String> = repository.enum_keys().flatten().collect();
    names.sort();
    for full_name in names {
        if !is_safe_full_name(&full_name) {
            continue;
        }
        let Ok(key) = repository.open_subkey_with_flags(&full_name, KEY_READ) else {
            continue;
        };
        let root = reg_string(&key, "PackageRootFolder");
        if root.is_empty() || !is_fully_qualified(&root) {
            continue;
        }
        let mut normalized = root.replace('/', "\\");
        while normalized.len() > 3 && normalized.ends_with('\\') {
            normalized.pop();
        }
        if !normalized.to_lowercase().starts_with(&format!("{}\\", windows_apps)) {
            continue;
        }
        let registry_name = reg_string(&key, "DisplayName");
        if let Some(program) = read_store_package(&full_name, &normalized, &registry_name) {
            packages.push(program);
        }
    }

    // Group genuine side-by-side registrations of the same product.
    let mut groups: Vec<Vec<Program>> = Vec::new();
    for package in packages {
        let name = package.name.trim().to_lowercase();
        let publisher = package.publisher.trim().to_lowercase();
        let mut placed = false;
        if !name.is_empty() && !publisher.is_empty() {
            for group in groups.iter_mut() {
                if group[0].name.trim().to_lowercase() == name
                    && group[0].publisher.trim().to_lowercase() == publisher
                {
                    if !group
                        .iter()
                        .any(|p| p.package_full_name.eq_ignore_ascii_case(&package.package_full_name))
                    {
                        group.push(package.clone());
                    }
                    placed = true;
                    break;
                }
            }
        }
        if !placed {
            groups.push(vec![package]);
        }
    }
    let mut out: Vec<Program> = Vec::new();
    for mut group in groups {
        group.sort_by(|a, b| {
            compare_versions(&b.version, &a.version)
                .then_with(|| a.package_full_name.to_lowercase().cmp(&b.package_full_name.to_lowercase()))
        });
        let mut representative = group.remove(0);
        // Store the other exact registrations for reference in the identifier list.
        representative.extra_packages = group
            .iter()
            .map(|p| p.package_full_name.clone())
            .collect();
        out.push(representative);
    }
    out
}

// ---------------------------------------------------------------------------
// Steam & Epic launchers
// ---------------------------------------------------------------------------

fn parse_vdf_tokens(line: &str) -> Vec<String> {
    let mut tokens = Vec::new();
    let mut chars = line.chars().peekable();
    while let Some(c) = chars.next() {
        if c == '"' {
            let mut token = String::new();
            while let Some(ch) = chars.next() {
                if ch == '\\' {
                    if let Some(next) = chars.next() {
                        token.push(next);
                    }
                } else if ch == '"' {
                    break;
                } else {
                    token.push(ch);
                }
            }
            tokens.push(token);
        }
    }
    tokens
}

fn find_steam_dir() -> Option<PathBuf> {
    let hkcu = RegKey::predef(HKEY_CURRENT_USER);
    if let Ok(key) = hkcu.open_subkey_with_flags(r"Software\Valve\Steam", KEY_READ) {
        if let Ok(path) = key.get_value::<String, _>("SteamPath") {
            if !path.trim().is_empty() {
                return Some(PathBuf::from(path.replace('/', "\\")));
            }
        }
    }
    let hklm = RegKey::predef(HKEY_LOCAL_MACHINE);
    for path in [r"SOFTWARE\WOW6432Node\Valve\Steam", r"SOFTWARE\Valve\Steam"] {
        if let Ok(key) = hklm.open_subkey_with_flags(path, KEY_READ) {
            if let Ok(install) = key.get_value::<String, _>("InstallPath") {
                if !install.trim().is_empty() {
                    return Some(PathBuf::from(install));
                }
            }
        }
    }
    let fallback = PathBuf::from(r"C:\Program Files (x86)\Steam");
    if fallback.exists() {
        return Some(fallback);
    }
    None
}

/// Steam root plus every library folder declared in libraryfolders.vdf.
pub(crate) fn steam_library_dirs() -> Vec<PathBuf> {
    let Some(steam) = find_steam_dir() else {
        return Vec::new();
    };
    let mut libraries: Vec<PathBuf> = vec![steam.clone()];
    let vdf = steam.join("steamapps").join("libraryfolders.vdf");
    if let Ok(content) = fs::read_to_string(&vdf) {
        for line in content.lines() {
            let tokens = parse_vdf_tokens(line);
            if tokens.len() >= 2 && tokens[0].eq_ignore_ascii_case("path") {
                let path = PathBuf::from(tokens[1].replace("\\\\", "\\"));
                if path.exists()
                    && !libraries.iter().any(|l| {
                        l.to_string_lossy().eq_ignore_ascii_case(&path.to_string_lossy())
                    })
                {
                    libraries.push(path);
                }
            }
        }
    }
    libraries
}

fn scan_steam_games() -> Vec<Program> {
    let mut out = Vec::new();
    for lib in steam_library_dirs() {
        let apps = lib.join("steamapps");
        let Ok(entries) = fs::read_dir(&apps) else {
            continue;
        };
        for entry in entries.flatten() {
            let fname = entry.file_name().to_string_lossy().to_string();
            let lower = fname.to_lowercase();
            if !lower.starts_with("appmanifest_") || !lower.ends_with(".acf") {
                continue;
            }
            let Ok(content) = fs::read_to_string(entry.path()) else {
                continue;
            };
            let mut map: HashMap<String, String> = HashMap::new();
            for line in content.lines() {
                let tokens = parse_vdf_tokens(line);
                if tokens.len() >= 2 {
                    map.insert(tokens[0].to_lowercase(), tokens[1].clone());
                }
            }
            let appid = map.get("appid").cloned().unwrap_or_default();
            let name = map.get("name").cloned().unwrap_or_default();
            if appid.is_empty() || name.is_empty() {
                continue;
            }
            let installdir = map.get("installdir").cloned().unwrap_or_default();
            let location = apps.join("common").join(&installdir);
            if !location.exists() {
                continue;
            }
            let size_bytes = map.get("sizeondisk").and_then(|v| v.parse::<u64>().ok());
            let mut program = Program::empty(&name);
            program.id = format!("{:016x}", fnv1a(&format!("steam|{}", appid)));
            program.publisher = "Steam".into();
            program.location = normalize_path(&location.to_string_lossy())
                .to_string();
            if program.location.is_empty() {
                program.location = location.to_string_lossy().to_string();
            }
            program.size_bytes = size_bytes;
            program.size_kb = size_bytes.map(|b| b / 1024);
            program.source = "Steam".into();
            program.identifier = format!("steam:{}", appid);
            program.app_id = appid.clone();
            program.uninstall = format!("steam://uninstall/{}", appid);
            program.is_game = true;
            program.is_launcher_game = true;
            // Steam's cached tile/logo artwork (mirrors the WPF inventory).
            program.icon_candidates = crate::icons::steam_icon_candidates(&appid);
            program.registry_subkey = appid;
            out.push(program);
        }
    }
    out
}

fn encode_uri_component(value: &str) -> String {
    let mut out = String::new();
    for byte in value.as_bytes() {
        let ch = *byte as char;
        if ch.is_ascii_alphanumeric() || matches!(ch, '-' | '_' | '.' | '~') {
            out.push(ch);
        } else {
            out.push_str(&format!("%{:02X}", byte));
        }
    }
    out
}

/// Epic's launcher protocol expects the manifest's full identity
/// (`namespace:catalogItemId:appName`) for modern (EGL v2) installs; keep a
/// single-name fallback for older manifests that only carry an AppName.
pub(crate) fn epic_uninstall_uri(
    app_name: &str,
    display_name: &str,
    namespace: &str,
    catalog_item: &str,
) -> String {
    let app = app_name.trim();
    let namespace = namespace.trim();
    let catalog_item = catalog_item.trim();
    if !app.is_empty() && !namespace.is_empty() && !catalog_item.is_empty() {
        return format!(
            "com.epicgames.launcher://apps/{}:{}:{}?action=uninstall",
            encode_uri_component(namespace),
            encode_uri_component(catalog_item),
            encode_uri_component(app)
        );
    }
    let fallback = if app.is_empty() { display_name.trim() } else { app };
    format!(
        "com.epicgames.launcher://apps/{}?action=uninstall",
        encode_uri_component(fallback)
    )
}

fn scan_epic_games() -> Vec<Program> {
    crate::launchers::scan_epic_games()
}

// ---------------------------------------------------------------------------
// Merge (InventoryMerger)
// ---------------------------------------------------------------------------

fn is_product_id_like(version: &str, identifier: &str) -> bool {
    let value = version.trim();
    if value.is_empty() {
        return false;
    }
    if value.len() >= 10 && value.chars().all(|c| c.is_ascii_digit()) {
        return true;
    }
    let id = identifier.trim();
    let id_value = id.split_once(':').map(|(_, v)| v).unwrap_or("");
    id_value.len() >= 6 && value.eq_ignore_ascii_case(id_value)
}

fn valid_identifier(id: &str) -> &str {
    let trimmed = id.trim();
    if trimmed.ends_with(':') {
        ""
    } else {
        trimmed
    }
}

fn known_version(program: &Program) -> String {
    if is_product_id_like(&program.version, &program.identifier) {
        String::new()
    } else {
        program.version.trim().to_string()
    }
}

fn versions_compatible(a: &Program, b: &Program) -> bool {
    let x = known_version(a);
    let y = known_version(b);
    x.is_empty() || y.is_empty() || x.eq_ignore_ascii_case(&y)
}

fn directory_exists(path: &str) -> bool {
    !path.is_empty() && Path::new(path).is_dir()
}

fn groups_match(group: &[Program], record: &Program) -> bool {
    let name = normalize_product(&record.name);
    let same_name = group.iter().any(|x| normalize_product(&x.name) == name);
    let path = normalize_path(&record.location);
    let id = valid_identifier(&record.identifier);
    if record.source == "Windows" {
        // Exact registration: same hive/path/name/version/command.
        if !record.registry_key.is_empty() {
            if group.iter().any(|x| {
                x.source == "Windows"
                    && x.registry_key.eq_ignore_ascii_case(&record.registry_key)
                    && x.name.eq_ignore_ascii_case(&record.name)
                    && x.version.eq_ignore_ascii_case(&record.version)
                    && x.uninstall.trim().eq_ignore_ascii_case(record.uninstall.trim())
            }) {
                return true;
            }
            // A different registry key is a separate registration unless the
            // name and the live folder identify the same installation.
        }
        let exact_registration = normalize_path(&record.location).is_empty()
            && group.iter().any(|x| {
                normalize_path(&x.location).is_empty()
                    && !record.uninstall.trim().is_empty()
                    && x.name.eq_ignore_ascii_case(&record.name)
                    && x.publisher.eq_ignore_ascii_case(&record.publisher)
                    && x.version.eq_ignore_ascii_case(&record.version)
                    && x.uninstall.trim().eq_ignore_ascii_case(record.uninstall.trim())
            });
        if exact_registration {
            return true;
        }
    }
    let same_path = same_name
        && !path.is_empty()
        && group.iter().any(|x| {
            normalize_path(&x.location).eq_ignore_ascii_case(&path) && versions_compatible(x, record)
        });
    if same_path {
        return true;
    }
    let same_launcher_path = !path.is_empty()
        && same_name
        && record.source != "Windows"
        && group.iter().any(|x| {
            x.source != "Windows"
                && x.source.eq_ignore_ascii_case(&record.source)
                && normalize_path(&x.location).eq_ignore_ascii_case(&path)
        });
    if same_launcher_path {
        return true;
    }
    if !id.is_empty() {
        let same_id = group
            .iter()
            .any(|x| valid_identifier(&x.identifier).eq_ignore_ascii_case(id));
        if same_id {
            let known_paths: Vec<String> = group
                .iter()
                .map(|x| normalize_path(&x.location))
                .filter(|p| !p.is_empty())
                .collect();
            let stale_path =
                (!path.is_empty() && !directory_exists(&path)) || known_paths.iter().all(|p| !directory_exists(p));
            if path.is_empty()
                || known_paths.is_empty()
                || known_paths.iter().any(|p| p.eq_ignore_ascii_case(&path))
                || stale_path
            {
                return true;
            }
        }
    }
    // A Store package registration (msstore:family) never matches a plain
    // registry row by name alone.
    false
}

fn combine_group(records: &[Program]) -> Program {
    let windows = records.iter().find(|x| x.source == "Windows");
    let launcher = records.iter().find(|x| x.source != "Windows");
    let first = windows.unwrap_or(&records[0]);
    let pick = |field: fn(&Program) -> &str| -> String {
        records
            .iter()
            .map(field)
            .find(|v| !v.trim().is_empty())
            .unwrap_or("")
            .to_string()
    };
    // Version: prefer a real Windows version.
    let mut version = String::new();
    for record in records.iter().filter(|x| x.source == "Windows") {
        if record.version.trim().is_empty()
            || is_product_id_like(&record.version, &record.identifier)
        {
            continue;
        }
        version = record.version.trim().to_string();
        break;
    }
    if version.is_empty() {
        for record in records {
            if record.version.trim().is_empty()
                || is_product_id_like(&record.version, &record.identifier)
            {
                continue;
            }
            version = record.version.trim().to_string();
            break;
        }
    }
    // Location: the first one that exists, otherwise the first reported one.
    let raw_location = records
        .iter()
        .find(|x| directory_exists(&x.location))
        .or_else(|| records.iter().find(|x| !x.location.trim().is_empty()))
        .map(|x| x.location.clone())
        .unwrap_or_default();
    let normalized = normalize_path(&raw_location);
    let location = if normalized.is_empty() {
        raw_location
    } else {
        normalized
    };
    // Size: merged launcher rows use the launcher-reported size; Windows rows
    // keep the registry EstimatedSize.
    let size_kb: Option<u64> = if launcher.is_none() {
        records
            .iter()
            .filter_map(|x| x.size_kb)
            .find(|kb| *kb > 0)
    } else {
        records
            .iter()
            .filter(|x| x.source != "Windows")
            .filter_map(|x| x.size_kb)
            .filter(|kb| *kb > 0)
            .max()
    };
    // Uninstall: prefer the launcher command, then the registry command.
    let uninstall = records
        .iter()
        .filter(|x| x.source != "Windows")
        .map(|x| x.uninstall.clone())
        .find(|v| !v.trim().is_empty())
        .or_else(|| {
            records
                .iter()
                .map(|x| x.uninstall.clone())
                .find(|v| !v.trim().is_empty())
        })
        .unwrap_or_default();
    let quiet = pick(|x| &x.quiet_uninstall);
    let icon_path = records
        .iter()
        .filter(|x| x.source != "Windows")
        .map(|x| x.icon_path.clone())
        .find(|v| !v.is_empty())
        .or_else(|| pick_nonempty(records, |x| &x.icon_path))
        .unwrap_or_default();
    let launcher_source = launcher.map(|x| x.source.clone());
    let mut program = Program::empty(&first.name);
    program.id = first.id.clone();
    program.publisher = pick(|x| &x.publisher);
    program.version = version;
    program.location = location;
    program.icon_path = icon_path;
    program.size_kb = size_kb;
    program.size_bytes = size_kb.map(|kb| kb.saturating_mul(1024));
    program.uninstall = uninstall;
    program.quiet_uninstall = quiet;
    program.source = launcher_source.unwrap_or_else(|| first.source.clone());
    program.identifier = records
        .iter()
        .filter(|x| x.source != "Windows")
        .map(|x| valid_identifier(&x.identifier).to_string())
        .find(|v| !v.is_empty())
        .or_else(|| {
            records
                .iter()
                .map(|x| valid_identifier(&x.identifier).to_string())
                .find(|v| !v.is_empty())
        })
        .unwrap_or_default();
    program.install_date = pick(|x| &x.install_date);
    program.url = pick(|x| &x.url);
    program.registry_key = pick(|x| &x.registry_key);
    program.registry_subkey = pick(|x| &x.registry_subkey);
    program.is_store = records.iter().any(|x| x.is_store);
    program.is_launcher_game = records.iter().any(|x| x.is_launcher_game);
    program.is_game = records.iter().any(|x| x.is_game)
        || is_game_name(&program.name, &program.publisher);
    program.package_full_name = pick(|x| &x.package_full_name);
    program.package_family = pick(|x| &x.package_family);
    program.app_id = pick(|x| &x.app_id);
    for record in records {
        for candidate in &record.icon_candidates {
            if !candidate.is_empty() && !program.icon_candidates.iter().any(|c| c.eq_ignore_ascii_case(candidate)) {
                program.icon_candidates.push(candidate.clone());
            }
        }
        for extra in &record.extra_packages {
            if !program.extra_packages.iter().any(|c| c.eq_ignore_ascii_case(extra)) {
                program.extra_packages.push(extra.clone());
            }
        }
    }
    if program.id.is_empty() {
        program.id = format!("{:016x}", fnv1a(&format!("{}|{}", program.name, program.location)));
    }
    program
}

fn pick_nonempty<'a>(records: &'a [Program], field: fn(&'a Program) -> &'a String) -> Option<String> {
    records
        .iter()
        .map(field)
        .find(|v| !v.trim().is_empty())
        .cloned()
}

fn merge_inventory(records: Vec<Program>) -> Vec<Program> {
    let mut groups: Vec<Vec<Program>> = Vec::new();
    for record in records {
        if record.name.trim().is_empty() {
            continue;
        }
        let path = normalize_path(&record.location);
        let matches: Vec<usize> = groups
            .iter()
            .enumerate()
            .filter(|(_, group)| groups_match(group, &record))
            .map(|(index, _)| index)
            .collect();
        if matches.is_empty() {
            groups.push(vec![record]);
            continue;
        }
        if matches.len() == 1 {
            groups[matches[0]].push(record);
            continue;
        }
        // Several groups match: only an exact live path identifies one.
        let exact: Vec<usize> = if path.is_empty() {
            Vec::new()
        } else {
            matches
                .iter()
                .copied()
                .filter(|&index| {
                    groups[index]
                        .iter()
                        .any(|x| normalize_path(&x.location).eq_ignore_ascii_case(&path))
                })
                .collect()
        };
        if exact.len() == 1 {
            groups[exact[0]].push(record);
        } else {
            groups.push(vec![record]);
        }
    }
    let mut out: Vec<Program> = groups
        .iter()
        .map(|group| combine_group(group))
        .filter(|program| {
            // Polar's own registrations and pure system database rows are not products.
            let lower = program.name.to_lowercase();
            if lower.contains("polar uninstaller") || lower == "polar-uninstaller-tauri" {
                return false;
            }
            let pure_system_database = program.source == "Windows"
                && !program.registry_key.is_empty()
                && program.uninstall.trim().is_empty()
                && program.quiet_uninstall.trim().is_empty()
                && program.publisher.trim().is_empty()
                && program.version.trim().is_empty()
                && program.location.trim().is_empty();
            !pure_system_database
        })
        .collect();
    out.sort_by(|a, b| {
        a.name
            .to_lowercase()
            .cmp(&b.name.to_lowercase())
            .then_with(|| a.publisher.to_lowercase().cmp(&b.publisher.to_lowercase()))
    });
    out
}

// ---------------------------------------------------------------------------
// Entry points
// ---------------------------------------------------------------------------

pub fn scan_inventory_inner(state: &AppState, force: bool) -> Vec<Program> {
    if !force {
        if let Ok(guard) = state.inventory.lock() {
            if let Some(cache) = guard.as_ref() {
                if cache.at.elapsed() < Duration::from_secs(45) {
                    return cache.programs.clone();
                }
            }
        }
    }
    // The Windows registry, Store packages and launchers can be read in parallel.
    let (windows, store, steam, epic, launchers) = std::thread::scope(|scope| {
        let windows = scope.spawn(scan_registry_programs);
        let store = scope.spawn(scan_store_programs);
        let steam = scope.spawn(scan_steam_games);
        let epic = scope.spawn(scan_epic_games);
        let launchers = scope.spawn(crate::launchers::scan_launcher_games);
        (
            windows.join().unwrap_or_default(),
            store.join().unwrap_or_default(),
            steam.join().unwrap_or_default(),
            epic.join().unwrap_or_default(),
            launchers.join().unwrap_or_default(),
        )
    });
    let mut records: Vec<Program> = windows;
    records.extend(store);
    records.extend(steam);
    records.extend(epic);
    records.extend(launchers);
    let merged = merge_inventory(records);
    if let Ok(mut guard) = state.inventory.lock() {
        *guard = Some(CachedInventory {
            at: Instant::now(),
            programs: merged.clone(),
        });
    }
    merged
}

pub fn find_program(state: &AppState, id: &str) -> Option<Program> {
    {
        if let Ok(guard) = state.inventory.lock() {
            if let Some(cache) = guard.as_ref() {
                if let Some(p) = cache.programs.iter().find(|p| p.id == id) {
                    return Some(p.clone());
                }
            }
        }
    }
    scan_inventory_inner(state, true)
        .into_iter()
        .find(|p| p.id == id)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn launcher_rows_merge_with_their_windows_registration_and_keep_native_command() {
        let location = std::env::temp_dir().join(format!(
            "Polar Inventory Merge Fixture {}",
            std::process::id()
        ));
        std::fs::create_dir_all(&location).unwrap();
        let location_text = location.to_string_lossy().to_string();
        let command = r#""C:\Games\Polar Merge\unins000.exe" /SILENT"#;

        let mut registration = Program::empty("Polar Merge Fixture");
        registration.source = "Windows".into();
        registration.publisher = "Ubisoft".into();
        registration.location = location_text.clone();
        registration.registry_key =
            r"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\Uplay Install 12345".into();
        registration.identifier = "ubisoft:12345".into();
        registration.uninstall = command.into();
        registration.is_game = true;

        let mut launcher = Program::empty("Polar Merge Fixture");
        launcher.source = "Ubisoft".into();
        launcher.publisher = "Ubisoft".into();
        launcher.location = location_text.clone();
        launcher.identifier = "ubisoft:12345".into();
        launcher.is_game = true;
        launcher.is_launcher_game = true;

        for records in [
            vec![registration.clone(), launcher.clone()],
            vec![launcher.clone(), registration.clone()],
        ] {
            let merged = merge_inventory(records);
            assert_eq!(merged.len(), 1);
            let row = &merged[0];
            assert_eq!(row.source, "Ubisoft");
            assert_eq!(row.identifier, "ubisoft:12345");
            assert_eq!(row.uninstall, command);
            assert_eq!(row.location, location_text);
            assert!(row.is_launcher_game);
            assert!(row.registry_key.ends_with("Uplay Install 12345"));
        }

        // Another product from the same launcher stays a separate row.
        let mut other = launcher;
        other.name = "Polar Other Fixture".into();
        other.identifier = "ubisoft:67890".into();
        other.location = r"C:\Games\Polar Other Fixture".into();
        let merged = merge_inventory(vec![registration, other]);
        assert_eq!(merged.len(), 2, "different launcher products must not merge");
        let _ = std::fs::remove_dir_all(&location);
    }

    fn store_fixture(
        root: &Path,
        folder: &str,
        identity: &str,
        version: &str,
        display_name: &str,
        publisher: &str,
        extension: &str,
        gdk_game: bool,
    ) -> PathBuf {
        let dir = root.join(folder);
        std::fs::create_dir_all(dir.join("Assets")).unwrap();
        std::fs::write(dir.join("Assets").join("logo.png"), b"fixture-icon").unwrap();
        let manifest = format!(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\
             <Package xmlns=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10\" \
             xmlns:uap=\"http://schemas.microsoft.com/appx/manifest/uap/windows10\">\
             <Identity Name=\"{identity}\" Version=\"{version}\" Publisher=\"CN=PolarFixture\" />\
             <Properties>\
             <DisplayName>{display_name}</DisplayName>\
             <PublisherDisplayName>{publisher}</PublisherDisplayName>\
             <Logo>Assets\\logo.png</Logo>\
             </Properties>\
             <Applications>\
             <Application Id=\"App\" Executable=\"app.exe\" EntryPoint=\"Windows.FullTrustApplication\">\
             <uap:VisualElements DisplayName=\"{display_name}\" Square150x150Logo=\"Assets\\logo.png\" \
             Square44x44Logo=\"Assets\\logo.png\" Description=\"fixture\" BackgroundColor=\"transparent\" />\
             {extension}\
             </Application>\
             </Applications>\
             </Package>"
        );
        std::fs::write(dir.join("AppxManifest.xml"), manifest).unwrap();
        if gdk_game {
            std::fs::write(
                dir.join("MicrosoftGame.config"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><Game configVersion=\"1\"><Identity Name=\"fixture\" /></Game>",
            )
            .unwrap();
        }
        dir
    }

    #[test]
    fn store_games_are_classified_and_regular_store_apps_are_not() {
        let root = std::env::temp_dir().join(format!(
            "Polar Store Game Classification {}",
            std::process::id()
        ));
        let _ = std::fs::remove_dir_all(&root);

        let xbl = "<Extensions><uap:Extension Category=\"windows.protocol\"><uap:Protocol Name=\"ms-xbl-12345678\" /></uap:Extension></Extensions>";
        let cases: [(&str, &str, &str, &str, &str, &str, bool, bool); 9] = [
            (
                "roblox",
                "ROBLOXCORPORATION.ROBLOX",
                "2.699.877.0",
                "Roblox",
                "Roblox Corporation",
                "",
                false,
                true,
            ),
            (
                "roblox-studio",
                "ROBLOXCORPORATION.ROBLOXSTUDIO",
                "1.0.0.0",
                "Roblox Studio",
                "Roblox Corporation",
                "",
                false,
                false,
            ),
            (
                "minecraft-uwp",
                "Microsoft.MinecraftUWP",
                "1.26.7101.0",
                "Minecraft for Windows",
                "Microsoft Studios",
                xbl,
                true,
                true,
            ),
            (
                "minecraft-launcher",
                "Microsoft.4297127D64EC6",
                "2.6.2.0",
                "Minecraft Launcher",
                "Microsoft Studios",
                "",
                true,
                true,
            ),
            (
                "osu",
                "ppy.osu",
                "2026.1117.0",
                "osu!",
                "ppy Pty Ltd",
                "",
                false,
                true,
            ),
            (
                "gdk-unknown",
                "Contoso.PolarQuest",
                "1.0.0.0",
                "Polar Arcade",
                "Contoso Inc",
                "",
                true,
                true,
            ),
            (
                "xbl-unknown",
                "Contoso.PolarRacer",
                "1.0.0.0",
                "Polar Racer",
                "Contoso Inc",
                xbl,
                false,
                true,
            ),
            (
                "regular-notes",
                "Contoso.Notes",
                "1.2.3.0",
                "Contoso Notes",
                "Contoso Inc",
                "",
                false,
                false,
            ),
            (
                "game-bar-like",
                "Contoso.GameBar",
                "1.0.0.0",
                "Game Bar",
                "Contoso Inc",
                "",
                false,
                false,
            ),
        ];

        for (folder, identity, version, name, publisher, extension, gdk, expected) in cases {
            let dir = store_fixture(
                &root, folder, identity, version, name, publisher, extension, gdk,
            );
            let full_name = format!("{identity}_{version}_x64__abcdefghijklm");
            let program = read_store_package(
                &full_name,
                dir.to_string_lossy().as_ref(),
                name,
            )
            .unwrap_or_else(|| panic!("{folder}: package manifest did not parse"));
            assert_eq!(
                program.is_game, expected,
                "{folder}: {} should {} be classified as a game",
                program.name,
                if expected { "" } else { "not" }
            );
        }

        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn registry_game_classification_separates_games_from_launchers_and_tools() {
        for (name, publisher) in [
            ("Roblox Player for qmc", "Roblox Corporation"),
            ("osu!", "ppy Pty Ltd"),
            ("Rocket League", "Psyonix LLC"),
            ("River City Girls 2", "WayForward"),
            ("Slime Rancher", "Monomi Park"),
            ("Hades", "Supergiant Games"),
            ("The Elder Scrolls V: Skyrim", "Bethesda Softworks"),
            ("Counter-Strike 2", "Valve"),
            ("League of Legends", "Riot Games"),
            ("Forza Horizon 5", "Xbox Game Studios"),
            ("Minecraft for Windows", "Mojang Studios"),
        ] {
            assert!(
                is_game_name(name, publisher),
                "{name} ({publisher}) should be classified as a game"
            );
        }

        for (name, publisher) in [
            ("Roblox Studio for qmc", "Roblox Corporation"),
            ("Steam", "Valve Corporation"),
            ("Epic Games Launcher", "Epic Games, Inc."),
            ("Rockstar Games Launcher", "Rockstar Games"),
            ("EA app", "Electronic Arts"),
            ("Ubisoft Connect", "Ubisoft"),
            ("Battle.net", "Blizzard Entertainment"),
            ("Riot Client", "Riot Games, Inc"),
            ("Riot Vanguard", "Riot Games, Inc"),
            ("Wargaming Game Center", "Wargaming.net"),
            ("Deadlock Mod Manager", "stormix"),
            ("CurseForge", "Overwolf"),
            ("GameLoop", "Tencent"),
            ("Google Play Games", "Google LLC"),
            ("OpenCode Infinite (Rune)", "OpenCode"),
            ("Unreal Engine", "Epic Games, Inc."),
            ("Display Driver Uninstaller", "Wagnardsoft"),
            ("Wallpaper Engine", "Wallpaper Engine Team"),
            ("Microsoft GameInput", "Microsoft Corporation"),
            ("PW GameReady", "Polar Wolves"),
        ] {
            assert!(
                !is_game_name(name, publisher),
                "{name} ({publisher}) should not be classified as a game"
            );
        }

        // Word matching must not fall back to raw substring matching.
        assert!(!words_contain_keyword(&normalized_words("Display"), "prey"));
        assert!(words_contain_keyword(&normalized_words("Prey"), "prey"));
        assert!(words_contain_keyword(
            &normalized_words("SeaofThieves"),
            "sea of thieves"
        ));
        assert!(words_contain_keyword(
            &normalized_words("ROBLOXCorporation.RobloxGDK"),
            "roblox"
        ));
        assert!(!words_contain_keyword(
            &normalized_words("Personality"),
            "persona 5"
        ));
    }
}
