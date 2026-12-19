# Development guide

This guide covers building, packaging and releasing YACMan. For application usage, see the [user guide](user-guide.md); for architecture and design notes, see [design](design.md).

## PowerShell host

YACMan supplies a custom `PSHost`/`PSHostRawUserInterface` for PowerShell remoting. Normal PowerShell output formatting, warnings, errors and `Clear-Host` are forwarded over PSRP into TerminalView, with VT output enabled. Verbose, debug, information and progress callbacks are rendered through the host. Native interactive console applications, PSReadLine integration and full-screen cursor applications still require additional host work; PSRP itself does not provide a terminal byte stream.

## Build and publish

Build on Windows with Visual Studio or Visual Studio Build Tools, MSBuild, the .NET desktop build tools, and the .NET 10 SDK or a compatible later SDK. The registered Windows RDP type library is needed to generate the interop wrappers. `dotnet build` cannot resolve COM references; use Visual Studio or the full .NET Framework version of MSBuild instead. From a Visual Studio Developer PowerShell:

```powershell
msbuild .\src\YACMan.App\YACMan.App.csproj -restore
```

To publish a portable Windows x64 executable, run this from PowerShell at the repository root:

```powershell
.\scripts\publish.ps1
```

The script locates Visual Studio MSBuild, restores dependencies and publishes a Release build to `artifacts\publish\win-x64\YACMan.exe`. It discards the optional SkiaSharp native debugging symbols and replaces the existing executable only after publishing succeeds and produces the expected single-file output. The executable includes .NET; users do not need to install the .NET runtime. It is not Native AOT, trimmed or ReadyToRun.

The single-file executable uses .NET's legacy all-content extraction mode so the hosted PowerShell SDK's module files are available on disk. MSBuild reports `NETSDK1244` for this mode. Contents are extracted under `%TEMP%\.net` on startup, or under `DOTNET_BUNDLE_EXTRACT_BASE_DIR` when configured; the extraction directory must not be writable by other users or services with different privileges. Settings and remembered session data remain under `%LOCALAPPDATA%\YACMan`, not next to the executable. LAPS additionally requires the Windows LAPS PowerShell module and a domain-joined machine.

The spike selects the highest available supported ActiveX class (11, 10, or 9) and shows its number. Building with a type library that lacks newer classes omits their wrappers; a newer runtime class cannot be used without its generated wrapper, and the app warns if it must use an older one. Build distributable binaries with a type library that includes all supported classes. Selecting a newer class does not yet enable its version-specific features.

### Build the MSI installer

After publishing, build the MSI separately:

```powershell
.\scripts\build-msi.ps1
```

The WiX project appears in the solution but is excluded from normal solution builds. The MSI build requires the published executable and does not publish it. It restores the pinned WiX 6 SDK using NuGet and writes `artifacts\installers\msi\win-x64\YACMan-<version>-win-x64.msi`. The MSI version is taken from the executable's file version, set in the app project; Windows Installer requires three version components within 255.255.65535, with a zero fourth file-version component. Increase the version for each release. WiX 6 binary releases are subject to the [Open Source Maintenance Fee terms](https://docs.firegiant.com/wix/osmf/); review them before use.

For installation options, see the [user guide](user-guide.md#install-or-run-yacman). Rebuilt packages with the same three-part version replace each other, so don't reuse a release version for a different build. WiX validation reports `ICE61` because same-version replacement is enabled.

### Build the MSIX package

The Windows Application Packaging Project in `installers\msix` builds a separate self-contained x64 package. Install Visual Studio's **MSIX Packaging Tools** component and run:

```powershell
.\scripts\build-msix.ps1
```

The script writes `artifacts\installers\msix\win-x64\YACMan-<version>-win-x64-unsigned.msix`. This is a package for later signing, not an installer that Windows will normally accept as-is; it is not included in the existing GitHub releases. MSIX can be distributed outside the Microsoft Store, but ordinary sideloading requires a signature from a certificate trusted by each target device. A self-signed development certificate must be manually trusted on each test device, and its subject must match the package publisher. No signing certificate is included here. Windows 11 also supports a separate unsigned testing mode that requires a special publisher OID and elevated PowerShell for executable packages; the current manifest is not configured for that mode. See [Microsoft's unsigned package guidance](https://learn.microsoft.com/windows/msix/package/unsigned-package).

To build the Store upload package without the Visual Studio wizard, run:

```powershell
.\scripts\build-msix.ps1 -Store
```

This builds the referenced application and writes `artifacts\installers\msix\win-x64\YACMan-<version>-win-x64.msixupload` for upload to Partner Center. The script requires a Store association and checks its identity against the manifest; confirm those details also match the reserved app in Partner Center. It replaces a previous local artifact with the same version, so increment the version for each published release. The upload package is for Store submission, not direct installation; Microsoft signs the package distributed through the Store.

Update `Package.appxmanifest` to match the application version as `major.minor.patch.0`; the script checks this. The executable and package icons are generated together by `scripts\generate-icons.ps1`; review Store artwork requirements before submission.

Packaging currently emits NuGet compatibility warnings for PowerShell dependencies. The MSIX project is excluded from Any CPU solution builds, and MSIX packaging is not yet part of CI. For x64 solution builds, it runs after the other app and test projects have built to avoid concurrent writes to shared build outputs; this does not run the tests.

## CI and releases

Pull requests and pushes to `main` run the Windows CI workflow: it builds the solution with Visual Studio MSBuild, runs the core tests, and builds the portable executable and MSI. Both packages are available as workflow artifacts. To block merging when CI fails, configure a GitHub branch protection rule or ruleset for `main` and require the **Build, test and package** status check. Restrict who can push release tags and change workflows; workflow checks cannot prevent someone with sufficient repository permissions from bypassing the release process.

To make a release:

1. In a pull request, change `Version` in `src\YACMan.App\YACMan.App.csproj` to a new `major.minor.patch` version. Use three numeric components with no leading zeros, within the MSI limit of `255.255.65535`. A version bump is needed for a release, not for every PR.
2. Merge the PR after CI passes. Tag a commit on the default branch with the exact version, for example `v0.1.1`, and push the tag to GitHub. No tag is created automatically.
3. The release workflow checks that the tag matches the project version and is greater than every existing GitHub release version, including drafts and prereleases. The first release is allowed when there are no existing releases. Existing release tags must also use the `vMAJOR.MINOR.PATCH` format; prerelease suffixes are not supported. An API error or an existing draft for the same version blocks the run.
4. After the same build, tests and packaging checks pass, the workflow creates a draft GitHub release containing the executable and MSI with generated release notes. Review the notes and artifacts, then publish the draft yourself.

If creating a draft or uploading an asset fails, inspect the release page before retrying: GitHub may have created an incomplete draft, which must be removed before the same tag can be retried. Never replace a published release with a different build under the same MSI version. The version guard compares GitHub releases, not deleted releases or tags without releases; protect release tags and do not delete published release history.
