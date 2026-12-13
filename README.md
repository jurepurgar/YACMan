# YACMan
YACMan - Yet Another Connection Manager. A lightweight RDP and SSH connection manager with LAPS support.

## Current application

The application can create, open, save and close JSON connection files using the **File** menu. Right-click a file to add a group or choose **Edit** to configure its credentials; right-click a group to add a server. Groups and servers also have edit and delete commands. Group and server dialogs support whole-section RDP overrides and display the inherited source. Configure global credentials from **Settings > Global credentials**. Files, groups and servers can inherit credentials or override them with a profile, direct credentials, LAPS settings or no credentials. Passwords can be saved using a registered protector (DPAPI is currently registered) or left unsaved. LAPS lookup and password prompting are not yet implemented. SSH settings, profile management and other global and file settings editors are also not yet implemented.

Unsaved files are marked with `*` and prompt for saving before close or exit. Previously open files are restored on startup; unavailable files are reported and retained. Per-user global data is stored in roaming application data at `%APPDATA%\YACMan\global.json`.

The session area remains an experimental single-session RDP host, independent of the selected tree item. Enter a server name or address and choose **Connect**; use **Disconnect** to end the session. Credentials are handled by the Windows RDP client. YACMan does not yet apply saved settings or credentials to RDP, nor prompt for unsaved passwords.

The app requests a remote desktop resolution matching the session area after the window is resized. Dynamic resolution depends on remote host support and policy; smart sizing remains enabled to scale the existing desktop if an update is not applied. The status reports errors returned by the client, but acceptance of a request does not guarantee that the server changed its resolution. High-DPI and multi-monitor behavior has not yet been verified.

Build on Windows with Visual Studio's MSBuild and the .NET 10 SDK or a compatible later SDK. From a Visual Studio Developer PowerShell:

```powershell
msbuild .\src\YACMan.App\YACMan.App.csproj -restore
```

The registered Windows RDP type library is needed to generate the interop wrappers. `dotnet build` cannot resolve COM references; use Visual Studio or the full .NET Framework version of MSBuild instead. The Windows Server 2019 client baseline and end-to-end remote connections still require verification.

The spike selects the highest available supported ActiveX class (11, 10, or 9) and shows its number. Building with a type library that lacks newer classes omits their wrappers; a newer runtime class cannot be used without its generated wrapper, and the app warns if it must use an older one. Build distributable binaries with a type library that includes all supported classes. Selecting a newer class does not yet enable its version-specific features.
