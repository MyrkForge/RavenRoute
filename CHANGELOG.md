# Changelog

## [1.0.4] - 2026-12-16
### Changed
- **Unified Config Filename & Migration:** Standardized the BepInEx plugin GUID to `myrkforge.RavenRoute` (`myrkforge.RavenRoute.cfg`) and added automatic first-run migration from the legacy `com.ravenroute.valheim.cfg` file (backing up the legacy file as `.migrated.bak`).
- **Default Logging:** Disabled verbose debug logging by default for normal gameplay.

## [1.0.3] - 2026-12-14
### Changed
- **In-Place Map Pin Updates:** Refactored map pin management onto the shared `ValheimModShared` in-place `Minimap.PinData` layer keyed by stable waypoint ID, updating positions, labels, and active/queued/grave icons in place without wiping and recreating pins on route edits or map toggles.
- **Non-Persistent Pin Boundaries:** Enforced `m_save = false` for queued route pins so temporary navigation markers are never saved into world map data or shared onto the cartography table.
- **Modular Shared Utilities:** Extracted reusable pin lifecycle and fallback icon helpers into `ValheimModShared` so future MyrkForge mods share the same low-churn pin behavior.

## [1.0.2] - 2026-12-02
- Disabled debugging by default.

## [1.0.1] - 2026-12-02
- Updated Dependency

## [1.0.0] - 2026-12-02
### Added
- First public release of RavenRoute.
- **HUD Indicator**: Animated wingtip guide strip, target title, and live meter readouts for current target.
- **Collapsible Large Map Drawer**: Name-only collapse toggle or expand to reveal live distance, change priority, or remove.
- **Full Gamepad Isolation**: Focus isolation for controllers prevents pin duplication or map shifting.
- **Procedural Viking Pins**: Distinct 64x64 non-animated custom raven pins on your map.
- **Session Auto-Save**: Persistent `.json` saves per character and world UID.
