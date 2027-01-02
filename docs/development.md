# Development guide

This guide covers building, packaging and releasing YACMan. For application usage, see the [user guide](user-guide.md); for architecture and design notes, see [design](design.md).

## PowerShell host

YACMan supplies a custom `PSHost`/`PSHostRawUserInterface` for PowerShell remoting. Normal PowerShell output formatting, warnings, errors and `Clear-Host` are forwarded over PSRP into TerminalView, with VT output enabled. Verbose, debug, information and progress callbacks are rendered through the host. Native interactive console applications, PSReadLine integration and full-screen cursor applications still require additional host work; PSRP itself does not provide a terminal byte stream.

## Build and publish

Build on Windows with Visual Studio or Visual Studio Build Tools, MSBuild, the .NET desktop build tools, and the .NET 11 SDK or a compatible later SDK. The registered Windows RDP type library is needed to generate the interop wrappers. `dotnet build` cannot resolve COM references; use Visual Studio or the full .NET Framework version of MSBuild instead. From a Visual Studio Developer PowerShell:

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

### Run tests

The test projects use xUnit v3 and Microsoft Testing Platform. The repository's `global.json` selects the MTP runner for `dotnet test` with the .NET 10 SDK or later. Run an individual project with `dotnet test --project <path-to-test-project>`; Visual Studio Test Explorer can also discover and run the tests. The VSTest adapter remains available for compatibility with older test runners.

### Build the MSI installer

After publishing, build the MSI separately:

```powershell
.\scripts\build-msi.ps1
```

The WiX project appears in the solution but is excluded from normal solution builds. The MSI build requires the published executable and does not publish it. It restores the pinned WiX 6 SDK using NuGet and writes `artifacts\installers\msi\win-x64\YACMan-<version>-win-x64.msi`. The MSI version is taken from the executable's `FileVersion` and matches the public release version. Windows Installer requires three version components within 255.255.65535, with a zero fourth file-version component. Increase the version for every release. WiX 6 binary releases are subject to the [Open Source Maintenance Fee terms](https://docs.firegiant.com/wix/osmf/); review them before use.

For installation options, see the [user guide](user-guide.md#install-or-run-yacman). Same-version builds do not upgrade one another; uninstall the existing installation before testing a rebuilt MSI with the same three-part version. Otherwise Windows Installer may treat the builds as separate products. Do not reuse a release version for a different build.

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

Update `Package.appxmanifest` to match the application's numeric `FileVersion`; the script checks this. MSIX package versions must also increase for Store submissions. The executable and package icons are generated together by `scripts\generate-icons.ps1`; review Store artwork requirements before submission.

Packaging currently emits NuGet compatibility warnings for PowerShell dependencies. The MSIX project is excluded from Any CPU solution builds and ordinary CI. The Store release workflow builds it after a GitHub release is published. For x64 solution builds, it runs after the other app and test projects have built to avoid concurrent writes to shared build outputs; this does not run the tests.

## CI and releases

Pull requests and pushes to `main` run the Windows CI workflow: it builds the solution with Visual Studio MSBuild, runs the core tests, and builds the portable executable and MSI. Both packages are available as workflow artifacts. To block merging when CI fails, configure a GitHub branch protection rule or ruleset for `main` and require the **Build, test and package** status check. Restrict who can push release tags and change workflows; workflow checks cannot prevent someone with sufficient repository permissions from bypassing the release process.

The release workflow scripts are in `scripts`.

To make a release:

1. Set `Version` in `src\YACMan.App\YACMan.App.csproj` to a new stable three-part version, such as `1.0.0`. Set `FileVersion` and `installers\msix\Package.appxmanifest` to the same version with `.0` appended, such as `1.0.0.0`. The major component must be nonzero for the Microsoft Store; the three-part version must not exceed the MSI limits of `255.255.65535`. Prerelease suffixes are not currently supported. Add `.github\release-notes\v<version>.md` before building: it is embedded for the offline What's New dialog, which excludes its `## Download` section. The build fails if the matching file is missing.
2. Push the changes to the default branch (or merge a pull request) and wait for CI. Tag the intended commit with the exact public version, for example `v1.0.0`, and push the tag. No tag is created automatically.
3. The release workflow requires the public and installer versions to match and be greater than every existing GitHub release, including drafts. It reads previous installer versions from their versioned MSI assets; a missing or ambiguous MSI blocks the run. Deleted releases and tags without releases are not checked, so never reuse published versions.
4. The workflow builds and tests, then creates a stable draft containing the executable and MSI, using `.github\release-notes\<tag>.md`. Review the notes for users, credit other contributors but omit the project owner from the contributor list, test the downloaded artifacts, and publish the draft manually.
5. Publishing the stable GitHub release triggers **Submit Microsoft Store release**. It builds the tagged version's Store package, uploads it, and submits it for certification without updating Store release notes. Check the workflow and Partner Center for the outcome; Microsoft certification happens asynchronously and may delay or reject Store availability. GitHub publishing is not rolled back if Store submission fails.

### Microsoft Store automation setup

The app must first be published and live in the Store. Microsoft's CLI documentation currently describes GitHub Actions updates for free products only. Follow [Microsoft's setup guide](https://learn.microsoft.com/windows/apps/publish/msstore-dev-cli/github-actions): associate a Microsoft Entra tenant with the Partner Center account, register an Entra application and add it to Partner Center with the Manager role. Add these GitHub Actions secrets:

- `AZURE_AD_TENANT_ID`, `AZURE_AD_APPLICATION_CLIENT_ID`, and `AZURE_AD_APPLICATION_SECRET`: the tenant and application credentials.
- `SELLER_ID`: the Partner Center seller ID.
- `STORE_PRODUCT_ID`: the app's Store product ID, not its package identity name.
- `STORE_ASSOCIATION_XML`: the complete contents of the ignored `installers\msix\Package.StoreAssociation.xml` generated by associating this packaging project with the Store app in Visual Studio. It may contain other app identities, so keep it in the secret rather than committing it. Update it if the association changes.

The workflow does not modify Store listing text. Protect the secrets and restrict workflow and release permissions; the Partner Center Manager role can modify Store submissions. Publishing a release with GitHub's built-in `GITHUB_TOKEN` does not trigger a new workflow, so publish the draft manually or use an appropriately scoped GitHub App or personal access token. The Store workflow is defined on the default branch and checks out the published tag; restrict tag modification and workflow changes.

If Store submission fails, inspect the Actions log and Partner Center before rerunning the failed workflow. Package upload recreates the Store draft and can overwrite an in-progress draft; do not retry blindly after an uncertain submission or after a newer version has been submitted. If certification fails after the workflow succeeds, resolve the issue in Partner Center and submit an appropriate new version. Do not publish overlapping releases while Store submissions are in progress.

For `main`, use an active branch ruleset that blocks force pushes and deletion. Use a separate tag ruleset for `v*` to restrict updates and deletion. These rules do not block normal direct pushes or tag creation unless additional restrictions are enabled. Check bypass actors and restrict who can change workflows or repository rules; rules can be bypassed by authorized actors.

If creating a draft or uploading an asset fails, inspect the release page before retrying: GitHub may have created an incomplete draft, which must be removed before the same tag can be retried. Never replace a published release with a different build under the same MSI version.

## Website preview

The static website pages are in `website`. Run `.\scripts\prepare-website.ps1` to copy the pages and shared icon and screenshots into `artifacts\website`, then serve that directory with a local HTTP server. Run the preparation script again after making changes. The download and changelog pages request published releases from GitHub and retain links to GitHub Releases if the API is unavailable.
