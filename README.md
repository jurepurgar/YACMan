# YACMan
YACMan - Yet Another Connection Manager. A lightweight RDP and SSH connection manager with LAPS support.

## Current application

The application can create, open, save and close JSON connection files using the **File** menu. Right-click a file to add a group, edit its settings or manage file credential profiles; right-click a group to add a server. Groups and servers also have edit and delete commands. File, group and server dialogs support whole-section RDP overrides and display the inherited source. Configure global credentials and RDP defaults using **Settings > Default connection settings**, and manage global profiles from **Settings**. Files, groups and servers can inherit credentials or override them with a profile, direct credentials, LAPS settings or no credentials. Editing a profile affects its consumers; deletion is blocked while referenced by global settings or an open file. Global default and profile changes are saved immediately; file profile changes require saving the file. Closed or unavailable files are not checked when deleting a global profile. Passwords can be saved using a registered protector (DPAPI is currently registered) or left unsaved. LAPS lookup and SSH settings and connections are not yet implemented; the SSH tabs are placeholders.

The credentials editor shows a read-only summary for inherited or selected profiles, without displaying passwords. DPAPI saves passwords encrypted for the current Windows user in the appropriate connection file or global settings. With **Ask when needed**, the password is not saved; it is requested on first use and cached in memory, encrypted with DPAPI, for the application session.

Choose a preset color when adding or editing a group: red, orange, yellow, green, blue, purple, teal, cyan, pink, brown, olive or indigo. The color is saved with the connection file and does not apply to servers. Tree icons distinguish RDP from SSH, and a badge marks an established session. Existing files without a group color use the default color. Tree text is dimmed when the tree does not have focus, except in high-contrast mode.

Unsaved files are marked with `*` and prompt for saving before close or exit. Previously open files are restored on startup; unavailable files are reported and retained. Per-user global data is stored in roaming application data at `%APPDATA%\YACMan\global.json`.

Global RDP settings show the application's effective defaults. Changes take effect when the dialog is accepted; Cancel discards them. If a global section has never been saved, its built-in default applies automatically. Existing file, group and server overrides continue to take precedence.

Right-click an RDP server in the tree and choose **Connect**, or double-click it to connect. To end the single session, right-click its server and choose **Disconnect**. Disconnect before deleting the active server or its group, or closing its connection file. The client resolves inherited connection, local resource and supported security settings and credentials. Unsaved passwords, unavailable protectors and decryption failures prompt for a password; entered passwords are cached only for the application session. LAPS, gateway use, web account sign-in and credential protection modes are not supported and stop the connection with an error. When no credentials are configured, authentication is handled by the Windows RDP client. End-to-end RDP integration still requires runtime verification.

The built-in RDP defaults use port 3389, no gateway, local sound playback, no audio recording, Windows keys in full-screen mode only, and clipboard redirection enabled. Smart cards, ports, location, printers and drive redirection default to off. Server authentication warns if verification fails, CredSSP support is enabled, and web account and credential protection modes are off. These defaults are applied even to existing connections without saved sections; previously, local resources and server authentication were left to the client. Actual client defaults can vary by version and policy.

Local-resource settings configure sound, keyboard, clipboard, smart cards, WebAuthn, ports, location, printers and drives before connecting. Selected drives are comma-separated names such as `C:, D:`; unavailable drives stop the connection. All includes drives attached later; Selected and None do not. When WebAuthn is checked, the app requests the Windows WebAuthn virtual-channel plug-in; if the plug-in is unavailable, a warning is shown and the connection continues. If the client rejects the setting, the connection fails with an error. Unchecked leaves the client's default unchanged and does not guarantee redirection is disabled. Server policy and connection confirmation can restrict redirection; WebAuthn has not been verified end to end.

The initial remote desktop resolution matches the session area. After logon, the app requests a new resolution when the session area changes. Dynamic resolution depends on remote host support and policy; smart sizing remains enabled to scale the existing desktop if an update is not applied. Errors returned by the client are reported, but acceptance of a request does not guarantee that the server changed its resolution. The app enables per-monitor DPI awareness, but high-DPI and multi-monitor behavior has not yet been verified.

Build on Windows with Visual Studio's MSBuild and the .NET 10 SDK or a compatible later SDK. From a Visual Studio Developer PowerShell:

```powershell
msbuild .\src\YACMan.App\YACMan.App.csproj -restore
```

The registered Windows RDP type library is needed to generate the interop wrappers. `dotnet build` cannot resolve COM references; use Visual Studio or the full .NET Framework version of MSBuild instead. The Windows Server 2019 client baseline and end-to-end remote connections still require verification.

The spike selects the highest available supported ActiveX class (11, 10, or 9) and shows its number. Building with a type library that lacks newer classes omits their wrappers; a newer runtime class cannot be used without its generated wrapper, and the app warns if it must use an older one. Build distributable binaries with a type library that includes all supported classes. Selecting a newer class does not yet enable its version-specific features.
