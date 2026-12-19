# Usage and development

This guide covers YACMan's current features, known limitations, and build and release procedures. For an introduction, see the [README](../README.md).

## Current application

The application can create, open, save and close JSON connection files using the **File** menu. Right-click a file to add a group, edit its settings or manage file credential profiles. Right-click an empty group to add either a subgroup or a server; a group can contain subgroups or servers, but not both. Groups and servers also have edit and delete commands. File, group and server dialogs support whole-section RDP overrides and display the inherited source. Configure global credentials and RDP defaults using **Settings > Default connection settings**, and manage global profiles from **Settings**. Files, groups and servers can inherit credentials or override them with a profile, direct credentials, LAPS settings or no credentials. Editing a profile affects its consumers; deletion is blocked while referenced by global settings or an open file, and the warning lists the explicit reference locations. Global default and profile changes are saved immediately; file profile changes require saving the file. Closed or unavailable files are not checked when deleting a global profile. Passwords can be saved using a registered protector (DPAPI is currently registered) or left unsaved. LAPS passwords are retrieved with the Windows LAPS PowerShell module (the machine must be domain joined; the LAPS domain setting is optional and defaults to the machine's domain). SSH connections support password or private-key-file authentication and host-key approval; SSH agents and keyboard-interactive authentication are not yet supported.

For SSH key authentication, select **SSH private key file** in direct credentials or a credential profile, enter the SSH username and choose an existing key file. The key itself remains in that file and must already be authorized on the server. If it is encrypted, check **Private key has a passphrase** and choose whether to save the passphrase with a protector or ask when needed. Key file paths may need updating on another machine; DPAPI-saved passphrases may also need to be re-entered. SSH key credentials cannot be used for RDP, LAPS or PowerShell.

The credentials editor shows a read-only summary for inherited or selected profiles, without displaying passwords. DPAPI saves passwords encrypted for the current Windows user in the appropriate connection file or global settings. With **Ask when needed**, the password is not saved; it is requested on first use and cached in memory, encrypted with DPAPI, for the application session.

Use **File > Import RDCMan file** to preview a one-way import into a new JSON connection file. The source is never changed and existing destinations are not overwritten. Groups, servers, server comments, RDP connection settings and direct usernames/domains are imported; passwords are never imported and must be entered when needed. Referenced credential profiles become empty file-scoped placeholders and must be configured; other unsupported settings are reported for manual configuration. Servers directly under a file, or mixed with subgroups, are placed in an `Imported servers` group. RDCMan application-wide defaults are not available in the RDG file; YACMan defaults apply where settings are inherited. Review the preview before importing and check the resulting settings before connecting.

Choose a preset color when adding or editing a group: red, orange, yellow, green, blue, purple, teal, cyan, pink, brown, olive or indigo. The color is saved with the connection file and does not apply to servers. Tree icons distinguish RDP from SSH, and a badge marks an established session. Existing files without a group color use the default color. Tree text is dimmed when the tree does not have focus, except in high-contrast mode.

Unsaved files are marked with `*` and prompt for saving before close or exit. Exiting with active sessions requires confirmation. Previously open files are restored on startup; unavailable files are reported and retained. Per-user settings and session data are stored locally at `%LOCALAPPDATA%\YACMan\application.json`.

On a confirmed exit, connected server identities are remembered without changing connection files. At startup, choose which available servers to reconnect. Unavailable references are reported and retained. Servers added only in unsaved changes cannot be restored unless those changes are saved. Passwords are protected; live session data is not stored.

Global RDP settings show the application's effective defaults. Changes take effect when the dialog is accepted; Cancel discards them. If a global section has never been saved, its built-in default applies automatically. Existing file, group and server overrides continue to take precedence.

Right-click an RDP server in the tree and choose **Connect**, or double-click it to connect. Multiple servers can be connected at the same time. Select a connected server in the tree to view its session while the others remain connected, and right-click its server and choose **Disconnect** to end it. Disconnect active servers before deleting them or their group, or closing their connection file. The client resolves inherited connection, local resource and supported security settings and credentials. Unsaved passwords, unavailable protectors and decryption failures prompt for a password; entered passwords are cached only for the application session. LAPS credentials are retrieved when connecting; the lookup account is the current Windows account or a configured account, used for both lookup and decryption, and retrieved passwords are not cached. RDP gateway settings are passed to the Windows client but still need live verification. Web account sign-in and credential protection modes are not supported and stop the connection with an error. When no credentials are configured, authentication is handled by the Windows RDP client. End-to-end RDP integration still requires runtime verification.

For a connected RDP server, right-click it and choose **Reconnect** to disconnect and establish a new connection to the same server. This can sign back into a locked session using the configured credentials, subject to server policy and authentication requirements. Credentials and settings are resolved again; LAPS is queried again, and a password may be requested if needed. If no credentials are configured, the Windows RDP client handles authentication. Reconnect does not log off the remote session, and SSH sessions are unaffected.

RDP server entries offer **List sessions...** and **Log off RDP session...** through PowerShell remoting. Both resolve the inherited credentials and PowerShell settings from the server. List sessions runs `quser.exe` and displays its text in the generic output dialog. Logoff requires configured credentials, asks for confirmation, and finds exactly one active RDP session matching the configured login username before invoking `logoff.exe`. No session ID is entered. If no matching session or multiple matching sessions exist, the operation stops and reports the ambiguity. It has no output on success. The remoting endpoint must be configured and reachable, and the credential must be authorized for the operation.

RDP entries also offer **New PowerShell session...**. Multiple independent PowerShell remoting sessions can be opened beneath the server and share the terminal component. Each session resolves the server's inherited credentials and PowerShell settings, keeps its own remote runspace state, and supports line-oriented command input, the remote `prompt` function, output, errors, warnings, local echo, cursor movement, Home/End, command history, Ctrl+C, `cls` and `exit`. Disconnecting a PowerShell child does not affect RDP or the other PowerShell children. Sessions are not restored after exit. PowerShell remoting uses PSRP over WS-Management rather than an xterm or terminal byte stream. YACMan supplies a custom `PSHost`/`PSHostRawUserInterface`: normal PowerShell output formatting, warnings, errors and `Clear-Host` are forwarded over PSRP into TerminalView, with VT output enabled. Verbose, debug, information and progress callbacks are rendered through the host. Native interactive console applications, PSReadLine integration and full-screen cursor applications still require additional host work; PSRP itself does not provide a terminal byte stream. The server's remoting settings allow an entry override for HTTP/HTTPS, port and configuration name; defaults are HTTP, port 5985 and `Microsoft.PowerShell`. Set the port explicitly when changing transport (typically 5986 for HTTPS).

The built-in RDP defaults use port 3389, no gateway, local sound playback, no audio recording, Windows keys in full-screen mode only, and clipboard redirection enabled. Smart cards, ports, location, printers and drive redirection default to off. Server authentication warns if verification fails, CredSSP support is enabled, and web account and credential protection modes are off. These defaults are applied even to existing connections without saved sections; previously, local resources and server authentication were left to the client. Actual client defaults can vary by version and policy.

Local-resource settings configure sound, keyboard, clipboard, smart cards, WebAuthn, ports, location, printers and drives before connecting. Selected drives are comma-separated names such as `C:, D:`; unavailable drives stop the connection. All includes drives attached later; Selected and None do not. When WebAuthn is checked, the app requests the Windows WebAuthn virtual-channel plug-in; if the plug-in is unavailable, a warning is shown and the connection continues. If the client rejects the setting, the connection fails with an error. Unchecked leaves the client's default unchanged and does not guarantee redirection is disabled. Server policy and connection confirmation can restrict redirection; WebAuthn has not been verified end to end.

The initial remote desktop resolution matches the session area. After logon, the app requests a new resolution when the session area changes. Dynamic resolution depends on remote host support and policy; smart sizing remains enabled to scale the existing desktop if an update is not applied. Errors returned by the client are reported, but acceptance of a request does not guarantee that the server changed its resolution. The app enables per-monitor DPI awareness, but high-DPI and multi-monitor behavior has not yet been verified.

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

The single-file executable uses .NET's legacy all-content extraction mode so the hosted PowerShell SDK's module files are available on disk. MSBuild reports `NETSDK1244` for this mode. Contents are extracted under `%TEMP%\.net` on startup, or under `DOTNET_BUNDLE_EXTRACT_BASE_DIR` when configured; the extraction directory must not be writable by other users or services with different privileges. Settings and remembered session data remain under `%LOCALAPPDATA%\YACMan`, not next to the executable. LAPS additionally requires the Windows LAPS PowerShell module and a domain-joined machine. End-to-end RDP and LAPS connections still require verification.

### Build the MSI installer

After publishing, build the MSI separately:

```powershell
.\scripts\build-msi.ps1
```

The WiX project appears in the solution but is excluded from normal solution builds. The MSI build requires the published executable and does not publish it. It restores the pinned WiX 6 SDK using NuGet and writes `artifacts\installers\msi\win-x64\YACMan-<version>-win-x64.msi`. The MSI version is taken from the executable's file version, set in the app project; Windows Installer requires three version components within 255.255.65535, with a zero fourth file-version component. Increase the version for each release. WiX 6 binary releases are subject to the [Open Source Maintenance Fee terms](https://docs.firegiant.com/wix/osmf/); review them before use.

After accepting the MIT license, the interactive MSI lets you choose **Install only for me** (`%LOCALAPPDATA%\Programs\YACMan`) or **Install for all users** (`Program Files\YACMan`). The latter requires administrator approval. Unattended installs default to the current user. For an unattended all-users install, run this command from an **elevated** PowerShell, substituting the MSI version:

```powershell
msiexec.exe /i .\artifacts\installers\msi\win-x64\YACMan-0.1.0-win-x64.msi /qn /norestart ALLUSERS=1
```

The MSI creates a Start menu shortcut and leaves user settings and connection files untouched on uninstall. Keep upgrades in the same scope; uninstall the old installation first when switching scopes. Rebuilt packages with the same three-part version replace each other, so don't reuse a release version for a different build. WiX validation reports `ICE61` because same-version replacement is enabled. An elevated all-users installation, upgrade and uninstall still need end-to-end verification before distribution.

The spike selects the highest available supported ActiveX class (11, 10, or 9) and shows its number. Building with a type library that lacks newer classes omits their wrappers; a newer runtime class cannot be used without its generated wrapper, and the app warns if it must use an older one. Build distributable binaries with a type library that includes all supported classes. Selecting a newer class does not yet enable its version-specific features.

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

The MSIX has not yet been installed or tested end to end, and the Store packaging wizard has not been verified. In particular, verify application data behavior, RDP, LAPS, install, upgrade and uninstall in a packaged deployment. Packaging currently emits NuGet compatibility warnings for PowerShell dependencies; successful packaging does not establish runtime compatibility. The MSIX project is excluded from Any CPU solution builds, and MSIX packaging is not yet part of CI. For x64 solution builds, it runs after the other app and test projects have built to avoid concurrent writes to shared build outputs; this does not run the tests.

## CI and releases

Pull requests and pushes to `main` run the Windows CI workflow: it builds the solution with Visual Studio MSBuild, runs the core tests, and builds the portable executable and MSI. Both packages are available as workflow artifacts. To block merging when CI fails, configure a GitHub branch protection rule or ruleset for `main` and require the **Build, test and package** status check. Restrict who can push release tags and change workflows; workflow checks cannot prevent someone with sufficient repository permissions from bypassing the release process.

To make a release:

1. In a pull request, change `Version` in `src\YACMan.App\YACMan.App.csproj` to a new `major.minor.patch` version. Use three numeric components with no leading zeros, within the MSI limit of `255.255.65535`. A version bump is needed for a release, not for every PR.
2. Merge the PR after CI passes. Tag a commit on the default branch with the exact version, for example `v0.1.1`, and push the tag to GitHub. No tag is created automatically.
3. The release workflow checks that the tag matches the project version and is greater than every existing GitHub release version, including drafts and prereleases. The first release is allowed when there are no existing releases. Existing release tags must also use the `vMAJOR.MINOR.PATCH` format; prerelease suffixes are not supported. An API error or an existing draft for the same version blocks the run.
4. After the same build, tests and packaging checks pass, the workflow creates a draft GitHub release containing the tested executable and MSI with generated release notes. Review the notes and artifacts, perform any required manual verification, and publish the draft yourself. The checks do not replace end-to-end installer, RDP or LAPS testing.

If creating a draft or uploading an asset fails, inspect the release page before retrying: GitHub may have created an incomplete draft, which must be removed before the same tag can be retried. Never replace a published release with a different build under the same MSI version. The version guard compares GitHub releases, not deleted releases or tags without releases; protect release tags and do not delete published release history.
