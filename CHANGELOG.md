# Changelog

## v2.1.0 — 2026-12-25

- Redesigned application icon and tray icon for Windows at 16–256 px.
- Installed copies now restore a missing Steam CEF debug marker automatically. Steam is never restarted without the user's confirmation.
- Added an activity hint when a Steam store page no longer exposes purchase options, making future Steam layout changes easier to diagnose.
- Added `Install.cmd` and `Uninstall.cmd` wrappers to the release archive.
- Cleaned up project documentation and metadata for the public open-source release.

## v2.0.0 — 2026-12-25

- First in-Steam release: injects the Workshop preview-gallery initializer and historical-lowest-price labels into Steam's built-in browser via its local CEF debugging endpoint.
- Background tray control panel with connection state, recent activity, startup toggle, reconnect logic and an explicit "restart Steam" action.
- Self-contained Windows x64 executable, per-user installer, login auto-start, shortcuts and uninstall registration.
