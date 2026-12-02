# Changelog

This file summarizes the important user-visible changes in Cisco Network Scanner releases.

## 1.0.4 - 2026-12-02

### Added

- A guarded port-management window for reviewing and changing administrative state, descriptions, access/trunk
  mode, access/voice/native/allowed VLANs, PoE, PortFast, and BPDU Guard settings.
- Port restart, PoE restart, rollback, startup-configuration save, change preview, and post-change verification.
- Port diagnostics for interface details, connected devices, cable TDR, error counters, port logs, and security state.
- A direct CLI console for explicitly running commands against the selected switch port.
- Protection that blocks disruptive operations on management-sensitive ports and warns before changes to uplink,
  trunk, or EtherChannel ports.
- Secure configuration and connection testing for the optional remote error-reporting service.
- Switch-port summary records for ports where no client device was identified during a network scan.

### Changed

- Topology discovery now resolves both ends of CDP links more reliably and associates physical members with their
  EtherChannel interface.
- The topology map uses a clearer inner/outer layout, reduces overlapping port labels, and allows devices to be
  repositioned manually.
- MAC inventory, network-scan results, and Excel reports now include port descriptions and operational details.
- The Excel History sheet records changes to port descriptions and details.
- Stored network-scan data can be cleared from the application.
- Search progress, evidence, reference-MAC information, port details, and disconnected states are localized more
  consistently in Persian and English.

### Fixed

- Remote-port detection for additional Cisco CDP output formats.
- Missing reverse-side port information and incomplete Port-channel labels in topology links.
- Untranslated client-search progress and evidence text after changing the interface language.

## 1.0.3 - 2026-12-01

### Added

- A topology view under Discovered devices that draws CDP links between Cisco devices, centers the most-connected
  switch, and labels both ends of each link with the reported local and remote ports.
- Support for scanning multiple comma-, semicolon-, or line-separated CIDR networks in one operation.
- Live switch-port inspection during network scans so connected endpoint MAC addresses outside the requested CIDRs
  can still be recorded; IP information is included when ARP, Device Tracking, or DHCP Snooping provides a binding.
- A Cisco-device selector alongside the free-text network-scan table filter.
- Configurable automatic network-scan refresh intervals in minutes, hours, or days while the program is running.
- An Excel `History` sheet that records added, updated, removed, and reassigned device information.
- Model, IOS version, and serial-number details for successfully accessed Cisco devices.
- Rotating local application logs, global exception capture, a direct link to the log folder, and optional
  privacy-protected remote error-report queuing.

### Changed

- The Network scan CIDR input now occupies a full-width row and accepts multiple network ranges.
- Every network scan refreshes live MAC tables and connected-port state before correlating endpoints.
- The persistent MAC inventory keeps the previous snapshot when a complete live refresh cannot be obtained.
- Network-scan results now combine live switch observations with retained inventory data and include MAC-only
  connected endpoints when no reliable IP binding is available.
- The Discovered devices page is divided into Information and Topology views.
- Discovery details now use `show version` to report available hardware and software identity information.
- Newly added controls, progress messages, values, and validation errors are synchronized in Persian and English.

### Fixed

- Stale scan rows remaining visible when a new network scan starts.
- Mixed-language confidence, port-path, and unknown values in English mode.
- Application failures during language changes or background operations being difficult to diagnose.
- Table filtering not being combinable with a specific Cisco-device scope.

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
