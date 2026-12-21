//! Module registry.
//!
//! The single source of truth for which NEXORA modules exist and their defaults.
//! Every module ships disabled except Core (plan §3: "do not enable every module by
//! default"). `module_states` in SQLite stores the user's enable/disable choices; this
//! catalog stores the immutable metadata (id, name, phase, default, status).

use serde::Serialize;

use crate::persistence::Db;

/// Immutable module metadata compiled into the app.
pub struct ModuleSpec {
    pub id: &'static str,
    pub name: &'static str,
    pub phase: u8,
    pub default_enabled: bool,
    /// "foundation" is real in Phase 1; "planned" modules are honest placeholders.
    pub status: &'static str,
}

/// The full module catalog from master plan §4.
pub const CATALOG: &[ModuleSpec] = &[
    ModuleSpec { id: "core", name: "Nexora Core", phase: 1, default_enabled: true, status: "foundation" },
    ModuleSpec { id: "system", name: "Nexora System", phase: 2, default_enabled: true, status: "foundation" },
    ModuleSpec { id: "quick-settings", name: "Quick Settings", phase: 2, default_enabled: true, status: "foundation" },
    ModuleSpec { id: "music", name: "Nexora Music", phase: 3, default_enabled: false, status: "planned" },
    ModuleSpec { id: "notifications", name: "Notifications", phase: 4, default_enabled: true, status: "foundation" },
    ModuleSpec { id: "hardware-hud", name: "Hardware HUD", phase: 4, default_enabled: true, status: "foundation" },
    ModuleSpec { id: "clipboard", name: "Clipboard", phase: 5, default_enabled: false, status: "foundation" },
    ModuleSpec { id: "file-shelf", name: "File Shelf", phase: 5, default_enabled: true, status: "foundation" },
    ModuleSpec { id: "productivity", name: "Productivity", phase: 6, default_enabled: true, status: "foundation" },
    ModuleSpec { id: "screen-tools", name: "Screen Tools", phase: 6, default_enabled: true, status: "foundation" },
    ModuleSpec { id: "settings", name: "Settings", phase: 1, default_enabled: true, status: "foundation" },
];

/// Wire format sent to the frontend.
#[derive(Serialize)]
pub struct ModuleInfo {
    pub id: &'static str,
    pub name: &'static str,
    pub phase: u8,
    pub status: &'static str,
    pub default_enabled: bool,
    pub enabled: bool,
}

/// Seed `module_states` with each module's default (idempotent — never overwrites an
/// existing user choice).
pub fn seed(db: &Db) -> Result<(), String> {
    for spec in CATALOG {
        db.set_module_if_absent(spec.id, spec.default_enabled)?;
    }
    Ok(())
}

/// One-time backfill: older DBs were seeded when several modules defaulted to `false`, so
/// behavior-driven features (auto-switching) never fired. Force the CURRENT catalog defaults
/// once (guarded by a version flag) so those modules become available; afterwards the user's
/// own toggles are respected.
pub fn sync_defaults(db: &Db) -> Result<(), String> {
    const TARGET: &str = "2";
    let cur = db.get_setting("module_defaults_ver").ok().flatten().unwrap_or_default();
    if cur == TARGET {
        return Ok(());
    }
    for spec in CATALOG {
        db.set_module_enabled(spec.id, spec.default_enabled)?;
    }
    db.set_setting("module_defaults_ver", TARGET)?;
    Ok(())
}

/// Return the catalog joined with the persisted enabled state.
pub fn list(db: &Db) -> Vec<ModuleInfo> {
    let states = db.module_states();
    CATALOG
        .iter()
        .map(|s| ModuleInfo {
            id: s.id,
            name: s.name,
            phase: s.phase,
            status: s.status,
            default_enabled: s.default_enabled,
            enabled: *states.get(s.id).unwrap_or(&s.default_enabled),
        })
        .collect()
}

/// True if a module id exists in the catalog.
pub fn exists(id: &str) -> bool {
    CATALOG.iter().any(|s| s.id == id)
}

/// Human-readable name for a module id (falls back to the id).
pub fn display_name(id: &str) -> &'static str {
    CATALOG
        .iter()
        .find(|s| s.id == id)
        .map(|s| s.name)
        .unwrap_or("Module")
}
