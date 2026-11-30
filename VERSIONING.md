# Versioning and releases

The application follows Semantic Versioning (`MAJOR.MINOR.PATCH`). The current version is defined once in
`Directory.Build.props` and is used by the executable, Inno Setup package, and release workflow.

- Increment `MAJOR` for incompatible behavior or data-format changes.
- Increment `MINOR` for backward-compatible features.
- Increment `PATCH` for backward-compatible fixes.
- Use a suffix such as `1.2.0-beta.1` only for prereleases. Stable Setup versions must remain numeric.

Release procedure:

1. Update `Version`, `AssemblyVersion`, `FileVersion`, and `InformationalVersion` in `Directory.Build.props`.
2. Commit and push the change.
3. Create and push a matching tag, for example `git tag v1.1.0` then `git push origin v1.1.0`.
4. GitHub Actions builds the self-contained application and Inno Setup installer, then creates a GitHub Release.
5. Installed applications compare their version with the latest public GitHub Release on startup.

To add a language, copy a JSON file in `src/CiscoTopology.WinForms/Languages`, choose a unique `code`, set
`displayName` and `rightToLeft`, and translate the entries in `strings`. The file is copied beside the application automatically.
