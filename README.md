# Cisco Network Scanner

<p align="center">
  <img src="assets/branding/README-logo.png" alt="Cisco Network Scanner logo" width="180" height="180">
</p>

Cisco Network Scanner is a Windows desktop application for discovering Cisco switches, validating SSH access,
building a persistent MAC address inventory, and locating a client device on the most likely physical switch port.

Current stable version: **1.0.9**

## Features

- Discovers neighboring Cisco devices through CDP and validates SSH/Enable access.
- Supports different credentials per device and stores successful credentials securely with Windows DPAPI.
- Builds a persistent inventory of MAC addresses from all accessible switches and ports.
- Provides guarded switch-port management for configuration, diagnostics, security review, PoE, cable testing,
  controlled restarts, rollback, and direct CLI commands.
- Configures and diagnoses Cisco errdisable recovery using limits reported by each device.
- Scans all TCP ports on a located client, identifies registered services, reads available service details, and
  resolves the network-interface manufacturer from its MAC address.
- Draws a CDP-based Cisco topology map with the most-connected switch centered and local/remote port labels.
- Resolves EtherChannel members in topology links and supports manually repositioning devices for clearer maps.
- Accepts a computer name, IPv4 address, or MAC address as the search target.
- Resolves computer names through DNS and converts IP addresses to MAC addresses before searching switches.
- Resolves current IP-to-MAC observations before locating a client; cached data never confirms a current port.
- Uses the same attachment decision in Search and Network Scan; conflicting or incomplete observations are not presented as confirmed.
- Refreshes matching port rows in both views after a verified port change without starting another full scan.
- Uses MAC tables, ARP, Device Tracking, DHCP Snooping, authentication sessions, CDP, and LLDP evidence.
- Distinguishes likely endpoint ports from inter-switch paths and reports confidence and evidence.
- Scans one or more IPv4 CIDR ranges and inspects connected switch ports for endpoints outside those ranges.
- Falls back to SNMP sysName and HTTP device information when reverse DNS cannot identify a scanned endpoint.
- Supports scheduled automatic network scans while the application remains open.
- Filters network-scan results by free text and by a specific Cisco device.
- Audits access ports whose PortFast or errdisable-recovery protection is not enabled.
- Provides a scan dashboard, saved audit rules, change tracking, and guarded bulk remediation with preview,
  per-switch confirmation, rollback, and optional configuration saving.
- Supports an optional local passcode, explicit application locking, and secure minimize-to-tray operation.
- Saves running configuration on one selected Cisco device or all discovered devices with per-device progress.
- Exports a persistent Excel workbook with a History sheet that records device changes.
- Includes switch-port summaries, descriptions, operational details, and their changes in Excel reports.
- Displays the model, IOS version, and serial number reported by accessible Cisco devices.
- Keeps diagnostic logs that can be copied without exposing saved credentials.
- Captures application failures in local rotating logs and can optionally queue privacy-protected error reports.
- Includes Persian and English interfaces with automatic RTL/LTR layout.
- Loads languages from JSON files, allowing additional languages without recompiling the application.
- Checks the latest public GitHub Release at startup, downloads the Setup in-app with progress and cancellation,
  verifies the published SHA-256 digest when available, and starts the installer after a successful download.

## Requirements

- Windows 10 or Windows 11 x64.
- Network access to the target Cisco devices over SSH.
- Cisco CLI privileges required for discovery and inspection commands.

The installer is self-contained and does not require a separate .NET installation. It includes a freshly validated
IEEE OUI registry; on first use the application seeds it as
`%LOCALAPPDATA%\CiscoTopology\Registries\ieee-oui.csv` while retaining its normal 30-day online refresh and offline
fallback behavior.

## Installation

Download Setup from the [GitHub Releases page](https://github.com/eslamifar/cisconetscanner/releases/latest),
run it as administrator, and launch **Cisco Network Scanner** from the Start menu or desktop shortcut.

## Build

```powershell
dotnet build src/CiscoTopology.WinForms/CiscoTopology.WinForms.csproj -c Release
dotnet build setup/CiscoNetworkScanner.Setup.csproj -c Release
```

Building Setup requires [Inno Setup 6](https://jrsoftware.org/isdl.php) and network access to the official IEEE OUI
registry. The Setup build downloads and validates a fresh registry before packaging it. The result is written to
`artifacts/CiscoNetworkScanner-<version>-win-x64-setup.exe`.

## Languages

Translation files are stored in `src/CiscoTopology.WinForms/Languages`. To add a language, copy an existing JSON
file, set a unique `code`, specify `displayName` and `rightToLeft`, and translate the entries in `strings`.
Translation files are automatically included in published builds and Setup.

## Versioning and releases

The version is defined in `Directory.Build.props` and follows Semantic Versioning: `MAJOR` for incompatible changes,
`MINOR` for backward-compatible features, and `PATCH` for compatible fixes. See [VERSIONING.md](VERSIONING.md).
Pushing a matching tag such as `v1.0.0` builds and publishes the installer as a GitHub Release.
Publication is performed only on explicit request, and release automation retains only the latest public release.
See [CHANGELOG.md](CHANGELOG.md) for the important changes in each published version.

## Data storage

Settings, encrypted credentials, MAC inventory, diagnostics, and reports are stored under
`%LOCALAPPDATA%\CiscoTopology`. The Excel report is stored at
`%LOCALAPPDATA%\CiscoTopology\Reports\cisco-network.xlsx`.

## Project

Source code, releases, and issue tracking:
[github.com/eslamifar/cisconetscanner](https://github.com/eslamifar/cisconetscanner)
