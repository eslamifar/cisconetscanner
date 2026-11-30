# Changelog

This file summarizes the important user-visible changes in Cisco Network Scanner releases.

## 1.0.2 - 2026-11-30

### Added

- In-app update downloads from the latest GitHub Release, including progress reporting and a cancel action.
- Automatic SHA-256 verification when GitHub provides a digest for the Setup asset.
- Automatic launch of the downloaded Setup after a successful and verified download.
- English translations for additional runtime discovery, search, scan, status, and credential messages.
- A repository localization policy requiring every UI text change to be synchronized across all language files.

### Changed

- English mode now applies left-to-right layout recursively to tabs, nested panels, grids, labels, and dialogs.
- Persian mode continues to apply right-to-left layout throughout the complete interface.
- Network scan workbook updates now retain unique offline devices instead of deleting them.
- A retained workbook row is removed only when reliable current evidence shows that a different MAC address owns the same physical switch port.
- Device status, confidence, detection, network scan values, and dynamic progress messages are localized more consistently.
- The About, search, discovered devices, network scan, and credential interfaces now follow the selected language more completely.
- The main window title now uses the localized product name and displays the installed version.
- The manual update check action has moved from the top toolbar to the About tab.

### Fixed

- Mixed Persian and English tab captions and grid headers after switching to English.
- Incorrect RTL layout remaining on nested controls in English mode.
- Partial update downloads being left behind after cancellation or failure.

## 1.0.1 - 2026-11-29

- Initial public Windows release with Cisco discovery, persistent MAC inventory, client port location, network scanning,
  Excel reporting, secure per-device credentials, Persian/English UI, Windows Setup, and GitHub update notification.
