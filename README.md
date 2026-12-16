# RavenRoute

An immersive, fully customizable waypoint queue and route mod for **Valheim**. RavenRoute adds a seamless, native-feeling system to queue up multiple destinations, graves, and points of interest, guide you dynamically through the world, and manage them with Mouse/Keyboard or Gamepad.

## Screenshots

| In-World Wingtip HUD | Large Map — Collapsed Drawer (Mouse & Keyboard) | Large Map — Collapsed Drawer (Gamepad) |
| :---: | :---: | :---: |
| ![In-World Wingtip HUD](https://raw.githubusercontent.com/MyrkForge/RavenRoute/main/assets/hud-wingtip.png) | ![Collapsed Route Drawer KMB](https://raw.githubusercontent.com/MyrkForge/RavenRoute/main/assets/map-drawer-collapsed-kbm.png) | ![Collapsed Route Drawer Gamepad](https://raw.githubusercontent.com/MyrkForge/RavenRoute/main/assets/map-drawer-collapsed-gamepad.png) |

| Large Map — Expanded (Mouse & Keyboard) | Large Map — Expanded (Gamepad) |
| :---: | :---: |
| ![Expanded Route Drawer KBM](https://raw.githubusercontent.com/MyrkForge/RavenRoute/main/assets/map-drawer-expanded-kbm.png) | ![Expanded Route Drawer Gamepad](https://raw.githubusercontent.com/MyrkForge/RavenRoute/main/assets/map-drawer-expanded-gamepad.png) |

## Features

- **In-World HUD (Wingtip HUD):** Shows directional cues, names, and distances for your active waypoint on a subtle, hand-drawn HUD. Handles grave markers and regular waypoints seamlessly.
- **Docked Large Map Drawer:** A collapsible list that fits the side margin of your Large Map. Show or hide, expand to organize, or collapse back to stay out of your way on any resolution.
- **Full Gamepad Focus Isolation:** Activate with `R3` (`JoyRStick`). Fully isolates gamepad controls so you can select, set active, reorder, or remove stops without affecting zoom, panning, or map pins. Press `B` to step back without closing your map.
- **Dynamic Map Pins:** Places custom Viking raven-head markers directly on your map, tinted Gold for the active target, White for queued stops, and Coral-Red for graves. Updated in place without map-toggle flicker, and kept non-persistent (`m_save = false`) so route pins never clutter your permanent map or cartography table.
- **FIFO Waypoint Cap:** Configurable cap on manual destinations (default `10`, plus unlimited tombstones/graves) so map rendering stays uncluttered and your route stays manageable.

## Controls

### Mouse & Keyboard
- **Add Waypoint:** `LeftShift + Mouse2` (on Large Map)
- **Map Drawer Toggle:** Click `»` (expand) or `«` (collapse)
- **Manage Queue:** Click `▲` / `▼` to reorder, `X` to remove, or `Clear` at the top right of the drawer without needing to focus.

### Gamepad (Large Map)
- **Add Waypoint:** `L3 + X` (`JoyLStick` + `JoyButtonX`)
- **Activate / Focus Drawer:** `R3` (`JoyRStick`)
- **Cycle Stops:** D-Pad `Up` / `Down`
- **Reorder Stops:** D-Pad `Left` / `Right`
- **Set Active (Jump-to-Stop):** Press `A`
- **Remove Stop:** Press `X`
- **Clear Route:** Press `Y`
- **Unfocus / Back:** Press `B` (collapses drawer back to the map without closing the map)

## Installation

1. Install **BepInEx Pack for Valheim** through your mod manager (or manually).
2. Place `RavenRoute.dll` into your `BepInEx/plugins/` folder.
3. Configure hotkeys and settings in-game or via your mod manager's config editor (`myrkforge.RavenRoute.cfg`).

## Changelog

## [1.0.4] - 2026-12-16
### Changed
- **Unified Config Filename & Migration:** Standardized the BepInEx plugin GUID to `myrkforge.RavenRoute` (`myrkforge.RavenRoute.cfg`) and added automatic first-run migration from the legacy `com.ravenroute.valheim.cfg` file (backing up the legacy file as `.migrated.bak`).
- **Default Logging:** Disabled verbose debug logging by default for normal gameplay.

### [1.0.3] - 2026-12-14
- **In-Place Map Pin Updates:** Updated map pins in place by stable waypoint ID instead of wiping and recreating all pins on route edits or map toggles.
- **Non-Persistent Pin Boundaries:** Kept queued route pins non-persistent (`m_save = false`) and excluded from cartography table sharing.
- **Modular Shared Utilities:** Extracted reusable pin lifecycle and fallback icon helpers into `ValheimModShared`.

### [1.0.2] - 2026-12-02
- Disabled debugging by default.

### [1.0.1] - 2026-12-02
- Updated dependency.

### [1.0.0] - 2026-12-02
- First public release of RavenRoute (Wingtip HUD, collapsible Large Map drawer, full gamepad focus isolation, custom 64x64 raven pins, and session auto-save).

## Source Code & Issue Tracker

- **Source Repository:** [github.com/MyrkForge/RavenRoute](https://github.com/MyrkForge/RavenRoute)
- **Bug Reports & Feature Requests:** [github.com/MyrkForge/RavenRoute/issues](https://github.com/MyrkForge/RavenRoute/issues) — Please include your `BepInEx/LogOutput.log` and steps to reproduce when reporting a bug.

## Credits & Attribution

- **Raven Map Pin Silhouette:** Adapted from an unattributed Braille/ASCII art pattern found on [EmojiCombos](https://emojicombos.com/raven-ascii-art) and procedurally rendered into map pin sprites in code. If you are the original creator and would like formal attribution updated or the silhouette replaced, please reach out via the [MyrkForge/RavenRoute issues page](https://github.com/MyrkForge/RavenRoute/issues).

## Development Disclosure

AI-assisted tooling was used during the development of RavenRoute for code drafting, refactoring, and documentation. All architecture, implementation decisions, and in-game testing were reviewed and verified by the author.

## Support & Donations

All MyrkForge mods are, and always will be, 100% free and open-source.

If my work has streamlined your Valheim experience, improved your UI, or saved you a long corpse run, please consider supporting future development and late-night coding sessions by buying me a coffee. Every bit is deeply appreciated!

- **[Ko-fi.com/MyrkForge](https://ko-fi.com/myrkforge)**
