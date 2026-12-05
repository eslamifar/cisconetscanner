# Changelog

This file summarizes the important user-visible changes in Cisco Network Scanner releases.

## 1.0.9 - 2026-12-05

### Added

- Single-instance operation: launching the application again now activates the existing window, or requests the
  passcode before restoring it from the system tray.
- A dedicated Quit command in the main toolbar, separated from the Lock and Send to tray commands.
- Setup-aware actions for upgrading, repairing or reinstalling the same version, and downgrading with an explicit
  warning and confirmation.

### Changed

- The Network Scan workspace now allocates 40 percent of its height to the tabbed controls and 60 percent to the
  results table, while retaining a practical minimum height for the upper section.
- Scan filters and saved-rule actions are arranged across three evenly spaced, vertically centered rows with clearer
  Persian labels for port types, logical operators, saved rules, and missing descriptions.
- Flow-layout direction handling is synchronized for English LTR and Persian RTL layouts.

### Fixed

- The passcode dialog appearing near the upper-left corner instead of centered on the active display.
- Restoring the application from the tray or activating it from a second launch not reliably bringing its window to
  the foreground.

## 1.0.8 - 2026-12-05

### Added

- Automated localization validation that rejects malformed language files, duplicate translation keys, missing
  metadata, or missing English and Persian definitions before a release can be built.

### Changed

- Language-loading failures are now recorded in the application log instead of being silently ignored.

### Fixed

- English disappearing from the language selector in 1.0.7 because duplicate keys prevented the English and
  Persian JSON definitions from loading and forced the application into its Persian fallback.

## 1.0.7 - 2026-12-05

### Added

- A network-scan dashboard with endpoint, Cisco-device, access-port, finding, and change summaries that link back
  to the relevant filtered results.
- Saved audit rules for port type, missing PortFast, missing errdisable recovery, missing descriptions, and
  infrastructure-neighbor conditions, including rename and delete management.
- Guarded bulk remediation for selected ports with risk assessment, command preview, per-switch confirmation,
  optional configuration saving, and rollback of the affected switch when an operation fails.
- Scan-to-scan change tracking for newly discovered, removed, and modified endpoints.
- An optional local application passcode, startup and on-demand locking, and minimize-to-system-tray operation with
  protected restore and explicit exit actions.
- Automated tests covering Cisco output parsing, audit-rule matching, passcode hashing, remediation planning, and
  port-risk assessment.
- A fresh validated IEEE OUI registry in every installer, seeded as `ieee-oui.csv` in the application's local
  registry cache for immediate offline manufacturer lookup.

### Changed

- Network-scan filters now support port type and multiple audit conditions, with vertically centered information,
  filter, input, and action rows for consistent WinForms alignment.
- Full device traversal is now an explicit saved preference and is disabled by default for new configurations.
- Application lock, tray, scan insight, audit-rule, risk, and remediation text is synchronized across the English
  and Persian language files while retaining English as the default and preserving saved language choices.
- Release automation now downloads and validates the official IEEE OUI CSV and verifies that Setup packages it
  before a release can be published.

### Fixed

- CDP detail parsing when `Port ID` appears after another field on the same comma-separated line.
- Client MAC-address extraction from diagnostic output containing additional text around the address.
- Infrastructure CDP ports being omitted from localized scan evidence.
- Several horizontal WinForms rows where labels, checkboxes, inputs, combo boxes, and buttons were not aligned on
  the same visual center line.

## 1.0.6 - 2026-12-03

### Added

- A Ports view in port management that scans all TCP ports on the located client, reports open ports, identifies
  registered services from the IANA registry, and reads available HTTP titles, server headers, or service banners.
- MAC-vendor identification for the located client using the IEEE OUI registry, with locally cached registry data.
- SNMP sysName and HTTP device-name fallback discovery when reverse DNS does not identify a network-scan endpoint.
- Separate Network and Scan views for network scanning, including an audit that lists access ports where PortFast
  or the required errdisable-recovery causes are not enabled.
- Cancellation and progress reporting for full client TCP-port scans.

### Changed

- Network-scan port details now include the effective PortFast state and errdisable-recovery state for auditing and
  filtering.
- Port-management requests now carry the located client's IP and MAC addresses so diagnostics can target the actual
  connected endpoint.
- Access, Voice, and Native VLAN controls now use the VLANs defined on the selected switch while retaining any
  currently configured VLAN values.
- Port snapshots now include the switch's defined VLAN collection.
- Scan filters can be cleared together, including free text, Cisco-device selection, and the access-port audit.
- New scan, audit, port-service, manufacturer, progress, and cancellation messages are synchronized in Persian and
  English.

### Fixed

- Network endpoints remaining unnamed when DNS failed even though SNMP or the device's HTTP interface exposed a
  usable hostname.
- Access ports with missing PortFast or errdisable-recovery protection being difficult to identify across the
  complete scan result.
- VLAN configuration accepting values without presenting the VLANs actually defined on the selected switch.

## 1.0.5 - 2026-12-03

### Added

- A Write Memory action for saving the running configuration on the selected Cisco device or all discovered
  devices, with confirmation, per-device progress, success/failure status, and error logging.
- Cisco errdisable-recovery inspection and configuration for link-flap, UDLD, and storm-control causes, using the
  minimum recovery interval supported by each device.
- An Errdisable recovery diagnostic that combines recovery state, err-disabled interfaces, relevant logs, and
  device-version information.
- Direct access to port management by double-clicking a client-location result.
- A shared embedded application icon for connection, credential, client-search, port-management, update-download,
  error-reporting, and Write Memory progress windows.

### Changed

- Port-management changes now refresh matching client-search and network-scan rows immediately after verification.
- Port mode detection now prefers live operational switchport details and distinguishes Access, Trunk, Routed,
  Port-channel, and infrastructure-path interfaces more accurately.
- Port-management configuration is shown first, tracks only actual user edits, previews global errdisable commands,
  and includes errdisable state in apply, rollback, close, and save workflows.
- Restart, shutdown, no-shutdown, and PoE restart operations now show explicit operation-specific confirmations.
- Client-location evidence and the Very high confidence level are translated more consistently in Persian and
  English.
- Network-scan labels, Write Memory messages, progress states, recovery text, and confirmation messages are
  synchronized across the Persian and English language files.

### Fixed

- Incorrect Access/Trunk classification when an interface's live operational mode disagreed with its VLAN summary.
- Port-management close prompts appearing after a save even when the user had not made a new edit.
- Network-scan and client-search rows retaining stale port mode, VLAN, description, or switchport details after a
  verified port change.
- Missing application branding on secondary dialogs and utility windows.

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
