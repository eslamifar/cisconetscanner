# Repository release policy

- This repository contains only the Windows desktop application, its Setup project, shared application contracts,
  Windows-related infrastructure, branding assets, and release automation.
- Do not add Web, API, browser frontend, ASP.NET host, or unrelated server projects under `src`.
- Publish a release only when the user explicitly asks for publication.
- Keep only the latest public GitHub Release. After a newer release is verified, delete all older releases and their tags.
- Every published tag must exactly match the version in `Directory.Build.props` (`vMAJOR.MINOR.PATCH`).
- Build and verify the Windows application and Setup before publishing.
- English (`en`) is the default language for new installations. Preserve an existing user's saved language choice.
- Treat every user-facing text addition, change, or removal as a localization change. Never hard-code UI text.
- Keep the keys and intended meaning synchronized across every file under `src/CiscoTopology.WinForms/Languages` (currently `en.json` and `fa.json`), update all affected language files in the same change, and verify that both LTR and RTL layouts still render correctly.
- When adding a new language, apply the same synchronization rule to its translation file as well.
- For every release, update the documented current version in `README.md` and add a dedicated section to
  `CHANGELOG.md` that accurately summarizes the user-visible changes compared with the immediately previous version.
- Do not publish a tag or GitHub Release until the version in the Markdown documentation, `CHANGELOG.md`,
  `Directory.Build.props`, and the release tag all match.
