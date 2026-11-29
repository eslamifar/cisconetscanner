# Repository release policy

- This repository contains only the Windows desktop application, its Setup project, shared application contracts,
  Windows-related infrastructure, branding assets, and release automation.
- Do not add Web, API, browser frontend, ASP.NET host, or unrelated server projects under `src`.
- Publish a release only when the user explicitly asks for publication.
- Keep only the latest public GitHub Release. After a newer release is verified, delete all older releases and their tags.
- Every published tag must exactly match the version in `Directory.Build.props` (`vMAJOR.MINOR.PATCH`).
- Build and verify the Windows application and Setup before publishing.
