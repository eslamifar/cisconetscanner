# Repository release policy

- This repository contains only the Windows desktop application, its Setup project, shared application contracts,
  Windows-related infrastructure, branding assets, and release automation.
- Do not add Web, API, browser frontend, ASP.NET host, or unrelated server projects under `src`.
- Publish a release only when the user explicitly asks for publication.
- Keep only the latest public GitHub Release. After a newer release is verified, delete all older releases and their tags.
- Every published tag must exactly match the version in `Directory.Build.props` (`vMAJOR.MINOR.PATCH`).
- Build and verify the Windows application and Setup before publishing.
- Before every release build, download a fresh IEEE OUI registry from
  `https://standards-oui.ieee.org/oui/oui.csv`, verify that it is a non-empty valid CSV containing the expected OUI
  columns, include it in the Windows Setup package, and ensure installation seeds it as `ieee-oui.csv` in the
  application's registry cache at `%LocalAppData%\CiscoTopology\Registries`. Never publish a release whose Setup
  omits this file; the application's normal 30-day online refresh and offline fallback behavior must remain intact.
- English (`en`) is the default language for new installations. Preserve an existing user's saved language choice.
- Treat every user-facing text addition, change, or removal as a localization change. Never hard-code UI text.
- Keep the keys and intended meaning synchronized across every file under `src/CiscoTopology.WinForms/Languages` (currently `en.json` and `fa.json`), update all affected language files in the same change, and verify that both LTR and RTL layouts still render correctly.
- Before every build and release, validate every language JSON for syntax, required metadata, and duplicate string keys,
  and verify that both `en` and `fa` load successfully. A language file with duplicate keys must fail tests and block
  publication; never rely on a JSON parser silently accepting the last duplicate value.
- When adding a new language, apply the same synchronization rule to its translation file as well.
- Vertically center every control placed in a horizontal information, filter, action, or input row. For WinForms
  layouts, explicitly use `AnchorStyles.None` (or an equivalent centered table-cell alignment) and verify mixed
  controls such as labels, checkboxes, inputs, combo boxes, and buttons align on the same visual center line.
- For every release, update the documented current version in `README.md` and add a dedicated section to
  `CHANGELOG.md` that accurately summarizes the user-visible changes compared with the immediately previous version.
- Do not publish a tag or GitHub Release until the version in the Markdown documentation, `CHANGELOG.md`,
  `Directory.Build.props`, and the release tag all match.
