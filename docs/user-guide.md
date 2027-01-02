# User guide

This guide explains how to install and use YACMan. For an introduction, see the [README](../README.md); for building and releasing YACMan, see the [development guide](development.md).

## Install or run YACMan

YACMan is a Windows x64 application. It requires an x86-64-v2 compatible processor, including SSE4.2 and POPCNT support, as required by [.NET 11](https://learn.microsoft.com/dotnet/core/compatibility/jit/11/minimum-hardware-requirements). Choose one of these options:

- Install from the [Microsoft Store](https://apps.microsoft.com/detail/9MWCNW2H2JMF).
- Install with Windows Package Manager by running `winget install YACMan` in a terminal.
- Download the MSI installer or portable executable from [GitHub Releases](https://github.com/jurepurgar/YACMan/releases). Both include .NET; a separate .NET runtime installation is not needed.

After accepting the MIT license, the interactive MSI lets you choose **Install only for me** (`%LOCALAPPDATA%\Programs\YACMan`) or **Install for all users** (`Program Files\YACMan`). The latter requires administrator approval. Unattended installs default to the current user. For an unattended all-users install, run this command from an **elevated** PowerShell, replacing the example with the path to your downloaded MSI:

```powershell
msiexec.exe /i .\YACMan-1.0.1-win-x64.msi /qn /norestart ALLUSERS=1
```

The MSI creates a Start menu shortcut and registers YACMan as an **Open with** choice for `.yacman` connection files. Choose YACMan as the default in Windows to open these files from File Explorer. The installer leaves user settings and connection files untouched on uninstall. Keep upgrades in the same scope; uninstall the old installation first when switching scopes.

The portable executable extracts files under `%TEMP%\.net` on startup, or under `DOTNET_BUNDLE_EXTRACT_BASE_DIR` when configured. The extraction directory must not be writable by other users or services with different privileges. Settings and remembered session data remain under `%LOCALAPPDATA%\YACMan`, not next to the executable.

YACMan reads version 1 application and connection files and saves them in the version 2 format. Older YACMan releases cannot open files after they are saved in version 2; keep a backup if you may need to return to an older release.

Use **Help > Online documentation** to open this guide, or **Help > About YACMan** to see the application version and license.

In **Settings > Options > Appearance**, choose icon colors or opt in to modern visual styles. Visual style changes take effect after restarting YACMan; the classic appearance is the default. Enable **Show session tabs** to display a strip for switching between open sessions; it is off by default. Session tabs use the same icons and colors as the connection tree, which remains available for navigation.

After an upgrade, YACMan shows the installed version's release notes once, even without an internet connection. Open them anytime with **Help > What's New**. To stop showing them automatically, select **Don't show this again** in the dialog, or **Don't show What's New after updates** in **Settings > Options > General**. This does not disable update checks.

YACMan checks GitHub for a newer stable release at startup and offers to open its release page. Use **Help > Check for updates** to check manually. GitHub receives the request when a check is performed; no update is downloaded or installed automatically. Microsoft Store installations do not check GitHub for updates; use Microsoft Store to update them instead. A manual check reports network or other errors, while an automatic check leaves the application usable if the check fails.

## Connect MCP clients

MCP is experimental. Start YACMan with `--enable-mcp` to make the MCP server available for that launch. For example, in PowerShell, replace the path with the location of your executable:

```powershell
& "C:\path\to\YACMan.exe" --enable-mcp
```

Then enable the server in **Settings > Options > MCP** and add the shown endpoint to your MCP client as an HTTP server. If the client asks for an OAuth client ID, enter `yacman`. There is no client secret. The switch is required on every launch; without it, the server cannot start even if it was previously enabled. Its saved settings are retained for the next launch with the switch.

When the client connects, it opens a browser page showing a verification code, and YACMan asks you to allow the connection. Allow it only if you started the connection and the codes match; **Deny** is the default. Access lasts for eight hours and also ends when the server stops or YACMan exits, after which the client must be approved again. Restart YACMan to disconnect all approved clients.

The client must use an `http://127.0.0.1` redirect address with a port of 1024 or higher. The connection uses unencrypted HTTP on the loopback interface only; clients that require HTTPS for OAuth cannot connect. Allowing a client grants it the tools and servers made available to MCP, subject to the tool approval mode below.

## MCP tool approval

In **Settings > Options > MCP**, global tool permissions initially enable only read-only tools. Tools that edit or copy files or run commands are disabled until you explicitly enable each one and accept its warning. Copying from a server can replace a local file, so it is not enabled by default. Review every agent-generated command before allowing it to run; select an approval mode that requires command approval to do so. Tool selections are saved on OK and discarded on Cancel.

An action tool must be enabled globally and allowed by the server's effective file, group or server MCP access settings. Those settings inherit or override the whole section; an override can change a parent's choices but cannot bypass a global restriction. A globally disabled tool's local selection is locked and retained; if checked, it takes effect again when the tool is re-enabled globally, subject to visibility and approval. Connection-tree discovery is always enabled, although it remains subject to the selected approval mode and MCP visibility settings. Hover over a tool in the settings lists to see what it does.

In **Settings > Options > MCP**, choose a global tool approval mode. **Approve every call** is the default. **Approve changes** skips YACMan approval only for tools marked read-only. **Approve commands and scripts** currently requires approval only for `run_command`, not file editing, copying or other tools. **No approval** does not request YACMan approval for tool calls. The MCP client may request its own approval. Changes to this selection are saved on OK and discarded on Cancel.

The available tools are `read_connection_tree`, `list_event_logs`, `read_event_log`, `list_files`, `read_file`, `edit_file`, `copy_file_from_server`, `copy_file_to_server`, and `run_command`. Every remote action targets one server per call. Registry access and script listing/execution are planned for later. AI-guided approval may be considered in the future.

Read-only tools can disclose sensitive information. File editing and copying can change existing local or remote files without a prompt in less restrictive modes. File, group and server visibility and tool allowlists remain in effect regardless of the approval mode.

Enable `edit_file` separately in a file, group or server's MCP allowlist to allow an agent to replace one exact, unique text match. Files and edited results are limited to 1 MiB; UTF-8 and BOM-marked UTF-16/UTF-32 are supported. SSH edits write in place to retain existing metadata, so an interrupted edit can leave a partially changed file. Concurrent changes are checked before writing but may still race with an edit. `read_file` retains its line-range inputs and returns complete lines and their original line endings, subject to a response-size limit.

Enable `copy_file_from_server` or `copy_file_to_server` separately in a file, group or server's MCP allowlist to allow copying in that direction. Local paths refer to the computer running YACMan, not necessarily the MCP client. Copies replace existing destinations and have a five-minute timeout. SSH uploads require the SFTP POSIX rename extension. A failed or cancelled upload may leave a temporary remote file; if the connection fails during replacement, the destination's final state may be uncertain.

Enable `run_command` in a file, group or server's MCP allowlist to let agents execute commands on that server. RDP entries use PowerShell remoting; SSH entries use the server's SSH shell. Commands can change remote data and run with the server's configured credentials. Each call targets one server and has a two-minute timeout. SSH results include stdout, stderr and the server-reported exit status or signal; PowerShell results include formatted output, error records and the last native process exit code when available. That code does not establish whether an entire script succeeded. Output is limited, and a timeout, cancellation or output-limit error does not guarantee that the remote command stopped or that changes were rolled back.

## Organize connections

The application can create, open, save and close `.yacman` connection files using the **File** menu. Right-click a file to add a group, edit its settings or manage file credential profiles. Right-click an empty group to add either a subgroup or a server; a group can contain subgroups or servers, but not both. Groups and servers also have edit and delete commands. File, group and server dialogs support whole-section RDP overrides and display the inherited source.

Right-click a group to connect its servers, reconnect its connected RDP sessions, disconnect its connected RDP, SSH and PowerShell sessions, or log off its connected RDP sessions. These commands include servers in subgroups and temporary Quick Connect entries. Group reconnect affects only RDP sessions connected when the command starts; it resolves configured credentials and settings again and leaves SSH and PowerShell sessions untouched. Connecting a group with more than eight servers asks for confirmation. Group logoff asks for confirmation, runs up to ten server operations at a time, and reports failures after they finish. It uses the PowerShell remoting requirements described below and does not log off SSH or PowerShell sessions. Reconnect, disconnect and logoff are available when the group has a connected session of the appropriate type.

Right-click a group without subgroups and choose **Quick Connect** to connect using only a protocol (RDP, SSH or PowerShell) and computer name. The temporary tree entry has no settings overrides, so its settings and credentials resolve exactly like a normal entry in that group. It is never saved or restored and is removed when disconnected or when YACMan closes; failed temporary entries can be removed from their context menu.

When adding or editing a server, the host follows changes to the display name as long as both fields match. A different host is left unchanged; making the fields match again resumes following the display name.

Choose a preset color when adding or editing a group: red, orange, yellow, green, blue, purple, teal, cyan, pink, brown, olive or indigo. The color is saved with the connection file and does not apply to servers. Tree icons distinguish RDP from SSH and change color as soon as a session starts connecting; the color does not mean the connection has succeeded. In high-contrast mode, icons use system colors instead. Existing files without a group color use the default color. Tree text is dimmed when the tree does not have focus, except in high-contrast mode.

Unsaved files are marked with `*` and prompt for saving before close or exit. Exiting with active sessions requires confirmation. Previously open files are restored on startup; unavailable files are reported and retained. Per-user settings and session data are stored locally under `%LOCALAPPDATA%\YACMan`.

On a confirmed exit, connected server identities are remembered without changing connection files. At startup, choose which available servers to reconnect. Unavailable references are reported and retained. Servers added only in unsaved changes cannot be restored unless those changes are saved. Passwords are protected; live session data is not stored.

### Import RDCMan connections

Use **File > Import RDCMan file** to preview a one-way import into a new `.yacman` connection file. The source is never changed and existing destinations are not overwritten. Groups, servers, server comments, RDP connection settings and direct usernames/domains are imported; passwords are never imported and must be entered when needed. Referenced credential profiles become empty file-scoped placeholders and must be configured; other unsupported settings are reported for manual configuration. Servers directly under a file, or mixed with subgroups, are placed in an `Imported servers` group. RDCMan application-wide defaults are not available in the RDG file; YACMan defaults apply where settings are inherited. Review the preview before importing and check the resulting settings before connecting.

## Credentials

Configure global credentials and RDP defaults using **Settings > Default connection settings**, and manage global profiles from **Settings**. Files, groups and servers can inherit credentials or override them with a profile, direct credentials, LAPS settings or no credentials. Editing a profile affects its consumers; deletion is blocked while referenced by global settings or an open file, and the warning lists the explicit reference locations. Global default and profile changes are saved immediately; file profile changes require saving the file. Closed or unavailable files are not checked when deleting a global profile. Each secret can be saved with DPAPI or a certificate, or left unsaved. LAPS passwords are retrieved with the Windows LAPS PowerShell module (the machine must be domain joined; the LAPS domain setting is optional and defaults to the machine's domain).

Use the server's **Connect as...**, **New SSH session as...**, or **New PowerShell session as...** command to select an accessible file or global profile, or enter a username, domain and password for that connection. SSH also accepts SSH key profiles. Custom credentials are not saved and do not change the server's configured credentials. RDP gateway settings still apply; a gateway configured to use connection credentials uses the selected credentials. A later reconnect or restored connection uses the configured credentials.

If a profile is missing, YACMan retains its reference and offers to repair it. Choose **Settings > Repair missing profiles** at any time to review explicit locations in open files and global settings. Select one or more locations for the same missing reference, then replace it with an accessible profile or choose an appropriate inheritance or credential option. The list identifies the missing profile by scope and ID because its original name is not stored in the reference. Inheriting gateway settings inherits the entire gateway section; inheriting credentials can select different credentials. Confirm the affected locations before applying, then save each changed connection file. Global settings changes are saved immediately. Operations that need an unresolved profile stop instead of substituting credentials.

The credentials editor shows a read-only summary for inherited or selected profiles, without displaying passwords. Use **Edit profile** to change a profile selected in the dropdown, including a selected RD Gateway profile. For an inherited profile, use the source link to open its parent settings first. Profile edits apply independently of the surrounding settings dialog: global profile changes are saved immediately, while file profile changes remain unsaved until the connection file is saved. Saved passwords use DPAPI data protection and can be stored in the relevant settings or connection file for later decryption by the applicable Windows user. With **Ask when needed**, the password is not saved; it is requested on first use and cached for the application session using DPAPI's process-scoped in-memory protection. This session cache is separate from the saved-password format and cannot be reused after the application exits.

In **Default connection settings**, open **Secret protection** and select the **Certificate** provider tab to choose a certificate. In a connection file's settings, use the same tab to inherit or override the global certificate. Select a current-user personal-store RSA certificate with its private key. YACMan tests encryption and decryption when you select it; this may require private-key authorization and does not guarantee future access. Provider tabs configure providers; they do not choose a secret's protection method. Each password, token or SSH passphrase must separately be set to save with the certificate; selecting a certificate does not change DPAPI or unsaved secrets. To use certificate-protected secrets on another machine, the matching certificate and accessible private key must be installed in that user's personal certificate store. Back up the private key securely: without it, saved secrets cannot be decrypted.

When the global certificate changes, global secrets are saved with the new protection, and secrets in affected open inheriting files are re-protected in memory. Those files are marked unsaved; save them to keep the updated protection. Closed files and files whose changes are discarded or lost are not updated: their secrets may be inaccessible under the new global certificate. To recover them, select their previous certificate in the file's secret protection settings and save the file; the old certificate and private key must still be available. Backups also require their original certificate. If re-protection fails, the affected change is reported; prompted values remain session-only and never overwrite inaccessible saved secrets.

## SSH connections

SSH connections support password or private-key-file authentication and host-key approval; SSH agents and keyboard-interactive authentication are not yet supported. Verify the host-key fingerprint before accepting an unfamiliar or changed key.

Right-click an SSH server and choose **New SSH session...** to open an additional independent terminal beneath it. Select the server for its main session or a child to switch terminals. Each child resolves the server's current settings and credentials and verifies its host key independently. Disconnecting one session does not close the others; child sessions are not restored after exit. Disconnect children before deleting the server or closing its file.

For SSH key authentication, select **SSH private key file** in direct credentials or a credential profile, enter the SSH username and choose an existing key file. The key itself remains in that file and must already be authorized on the server. If it is encrypted, check **Private key has a passphrase** and choose whether to save the passphrase with a protector or ask when needed. Key file paths may need updating on another machine; DPAPI-saved passphrases may also need to be re-entered. SSH key credentials cannot be used for RDP, LAPS or PowerShell.

## RDP connections

Right-click an RDP server in the tree and choose **Connect**, or double-click it to connect. Multiple servers can be connected at the same time. Select a connected server in the tree to view its session while the others remain connected, and right-click its server and choose **Disconnect** to end it. Disconnect active servers before deleting them or their group, or closing their connection file. The client resolves inherited connection, local resource and supported security settings and credentials. Unsaved passwords, unavailable protectors and decryption failures prompt for a password; entered passwords are cached only for the application session. LAPS credentials are retrieved when connecting; the lookup account is the current Windows account or a configured account, used for both lookup and decryption, and retrieved passwords are not cached. RDP gateway settings are passed to the Windows client. Web account sign-in and credential protection modes are not supported and stop the connection with an error. When no credentials are configured, authentication is handled by the Windows RDP client.

For a connected RDP server, double-click it or right-click it and choose **Reconnect** to disconnect and establish a new connection to the same server. This can sign back into a locked session using the configured credentials, subject to server policy and authentication requirements. Credentials and settings are resolved again; LAPS is queried again, and a password may be requested if needed. If no credentials are configured, the Windows RDP client handles authentication. Reconnect does not log off the remote session, and SSH sessions are unaffected.

### RDP settings

Global RDP settings show the application's effective defaults. Changes take effect when the dialog is accepted; Cancel discards them. If a global section has never been saved, its built-in default applies automatically. Existing file, group and server overrides continue to take precedence.

The built-in RDP defaults use port 3389, no gateway, local sound playback, no audio recording, Windows keys in full-screen mode only, and clipboard redirection enabled. Smart cards, ports, location, printers and drive redirection default to off. Server authentication warns if verification fails, CredSSP support is enabled, and web account and credential protection modes are off. These defaults are applied even to existing connections without saved sections; previously, local resources and server authentication were left to the client. Actual client defaults can vary by version and policy.

Local-resource settings configure sound, keyboard, clipboard, smart cards, WebAuthn, ports, location, printers and drives before connecting. Selected drives are comma-separated names such as `C:, D:`; unavailable drives stop the connection. All includes drives attached later; Selected and None do not. When WebAuthn is checked, the app requests the Windows WebAuthn virtual-channel plug-in; if the plug-in is unavailable, a warning is shown and the connection continues. If the client rejects the setting, the connection fails with an error. Unchecked leaves the client's default unchanged and does not guarantee redirection is disabled. Server policy and connection confirmation can restrict redirection.

The initial remote desktop resolution matches the session area. After logon, the app requests a new resolution when the session area changes. Dynamic resolution depends on remote host support and policy; smart sizing remains enabled to scale the existing desktop if an update is not applied. Errors returned by the client are reported, but acceptance of a request does not guarantee that the server changed its resolution. The app enables per-monitor DPI awareness.

## PowerShell remoting

RDP server entries offer **List sessions...** and **Log off RDP session...** through PowerShell remoting. Both resolve the inherited credentials and PowerShell settings from the server. List sessions runs `quser.exe` and displays its text in the generic output dialog. Logoff requires configured credentials, asks for confirmation, and finds exactly one active RDP session matching the configured login username before invoking `logoff.exe`. No session ID is entered. If no matching session or multiple matching sessions exist, the operation stops and reports the ambiguity. It has no output on success. The remoting endpoint must be configured and reachable, and the credential must be authorized for the operation.

RDP entries also offer **New PowerShell session...**. Multiple independent PowerShell remoting sessions can be opened beneath the server and share the terminal component. Each session resolves the server's inherited credentials and PowerShell settings, keeps its own remote runspace state, and supports line-oriented command input, the remote `prompt` function, output, errors, warnings, local echo, cursor movement, Home/End, command history, Ctrl+C, `cls` and `exit`. Disconnecting a PowerShell child does not affect RDP or the other PowerShell children. Sessions are not restored after exit. PowerShell remoting uses PSRP over WS-Management rather than a terminal byte stream. Normal PowerShell output, warnings, errors and `Clear-Host` are supported, as are verbose, debug, information and progress messages. Native interactive console applications, PSReadLine integration and full-screen cursor applications are not yet supported. Configure HTTP/HTTPS, port and configuration name in global defaults or override them at the connection file, group or RDP server level; defaults are HTTP, port 5985 and `Microsoft.PowerShell`. Set the port explicitly when changing transport (typically 5986 for HTTPS).
