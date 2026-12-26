# Copilot Instructions

- Never commit or push code.
- Always use curly braces for `if` statements and loops (`for`, `while`, etc.), including single-statement bodies.
- Use the `winforms-expert` skill for WinForms-related work.
- Use PowerShell for scripts.

## Release preparation

- Unless the user specifies otherwise, increment the minor version and reset the patch version to zero (for example, `1.1.0` to `1.2.0`).
- Update `Version` and `FileVersion` in `src\YACMan.App\YACMan.App.csproj`, and set the version in `installers\msix\Package.appxmanifest` to match `FileVersion`.
- Add `.github\release-notes\v<version>.md` with user-facing notes describing the changes since the previous release.
- In release notes, list Microsoft Store and the literal winget command line `winget install YACMan` first, using the Store link `https://apps.microsoft.com/detail/9MWCNW2H2JMF`; then point to GitHub Releases for the MSI and portable executable.
- The MSI version is derived from the executable's `FileVersion`. The website changelog reads published GitHub releases dynamically, so it does not need a separate static entry.
- Prepare releases locally by default. Do not tag or publish unless explicitly requested, and follow the rule above to never commit or push code.
