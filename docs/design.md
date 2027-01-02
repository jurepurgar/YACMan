# YACMan Design Document

YACMan ("Yet Another Connection Manager") is an open-source, lightweight connection manager for Windows administrators. It is inspired by the workflow of Microsoft's RDCMan: a tree of servers on the left and the selected session on the right. It deliberately stays small.

This document records decisions and open questions. Each decision states its reason so it can be revisited.

## 1. Goals

- A focused, RDCMan-like experience: open multiple connection files, group servers in a tree, connect, and switch between sessions quickly.
- Support several connection types behind one model: RDP, SSH and other types later.
- LAPS support (Windows LAPS and legacy LAPS) for retrieving local administrator passwords.
- Import existing RDCMan `.rdg` files.
- Provide server operations such as listing and logging off sessions through PowerShell remoting, with custom scripts planned later.
- Stay lean. Features are added only when they serve the core workflow.

## 2. Non-goals

- Cross-platform support. YACMan is Windows only.
- Being a general remote-support or monitoring suite.
- Re-implementing the RDP protocol. The Microsoft RDP client control is used.

## 3. Decisions

| # | Decision | Reason |
|---|----------|--------|
| D1 | Project name is **YACMan**. The CLI/binary and package names are lowercase `yacman`. | Distinct from Microsoft marks, covers more than RDP, and keeps a nod to RDCMan. |
| D2 | License is **MIT**. | Permissive, widely accepted, keeps the copyright notice with copies. |
| D3 | Language and runtime are **C# on .NET 11**. | Current runtime, good Windows and COM support. |
| D4 | UI toolkit is **WinForms**. | The RDP ActiveX control is hosted natively by `AxHost`, so there is no airspace, key-routing or DPI mismatch. It also matches the RDCMan look. |
| D5 | RDP uses the **Microsoft RDP ActiveX client (`mstscax.dll`, `MsRdpClient`)**. | It is the supported client with full feature coverage (clipboard, drive redirection, smart sizing, multi-monitor). It is a system component, so it is called, not redistributed. |
| D6 | Minimum supported OS is **Windows Server 2019 / Windows 10 1809**. The minimum RDP ActiveX class is **9**; support classes 9, 10 and 11, preferring the highest available. | Preserve compatibility while allowing newer client capabilities where available. |
| D7 | Target `net11.0-windows`, `win-x64` only. | Windows only, one architecture to test. |
| D8 | The connection model is **protocol-agnostic**. RDP and SSH are two connection types behind one abstraction. | New types must be addable without changing the tree, storage or UI shell. See section 5. |
| D9 | Use a standalone SkiaSharp terminal control with [XTerm.NET](https://github.com/tomlm/XTerm.NET) behind a replaceable engine interface. SSH uses SSH.NET. | The control is reusable independently of YACMan and its transport; a different engine can be adapted later. |
| D10 | No code is copied from RDCMan, mRemoteNG or other managers. Behaviour is implemented from public documentation and observation. | Avoids licence and copyright issues. |
| D11 | The `.rdg` format is read and written for interoperability only, from observed files and public docs. | Interoperability is allowed. The README may say "imports RDCMan `.rdg` files" as a factual reference. |
| D12 | The README carries the disclaimer "Not affiliated with or endorsed by Microsoft". | Avoids implying an affiliation. |
| D13 | Credentials are never persisted in plaintext. **DPAPI is the default** for saved passwords; a **memory-only** option is also supported. Credential abstractions allow future protection and storage providers. | Protect saved secrets while allowing users to avoid persistence and enabling additional providers later. |
| D14 | The RDP interop assemblies (`MSTSCLib`, `AxMSTSCLib`) are **generated at build time** from the system `mstscax.dll` (`COMReference` with `aximp`). Prebuilt interop assemblies or NuGet packages such as `AxMSTSCLib` are not used. | Nothing from Microsoft is redistributed, and the interop always matches the type library on the build machine. The NuGet package of that name is anonymous, unlicensed and unmaintained. mRemoteNG takes the same approach. |
| D15 | Server administration operations use **PowerShell remoting** with the credentials resolved from the selected server's profile. | Provide operations such as listing and logging off sessions without coupling them to the interactive RDP session. |

## 4. Architecture

The solution keeps the core free of UI types; the shell and RDP connection type use WinForms.

```
YACMan.slnx
  src/
    YACMan.Abstractions  Shared contracts for secret protection.
    YACMan.Core          Connection models, JSON storage, tree and secret store. No UI references.
    YACMan.Secrets.Dpapi Windows DPAPI secret protection provider.
    YACMan.Rdp           RDP connection type: AxHost wrapper over MsRdpClient.
    YACMan.Ssh           SSH.NET transport and shell session.
    YACMan.PowerShell    Shared WSMan remoting connection and command execution.
    YACMan.App           WinForms shell: tree, session view, dialogs.
    TerminalView         Independent WinForms terminal component and XTerm.NET adapter.
    tests/
      TerminalView.Tests Automated terminal tests.
      TerminalView.Demo  Standalone rendering and input demo.
      YACMan.Core.Tests
```

Rules:

- `Core` depends on shared abstractions, not concrete protectors, WinForms or connection-type projects.
- Protector implementations depend on abstractions; the app references the implementations it will compose.
- Protocol settings models and JSON storage live in Core, without a COM dependency.
- Each connection type has its own client project. The app composes the applicable types and providers.

## 5. Connection model

The central design requirement is that saving and handling connections works for any type.

### 5.1 Tree and inheritance

The app can open multiple independent connection files at once. Each file is a top-level tree node and contains groups. Its display name is stored in the file and can be edited independently of its path using the file node's Edit command; new files initially use the filename without its extension. The file node's context menu also offers Close File, which checks for active connections and unsaved changes. A group may contain child groups or connections, but not both; connections cannot be directly under a file. A group can contain connections of different types, such as RDP and SSH. Each connection is a leaf with a name, type, host and applicable settings.

Servers can be dragged to a group in the same or another open file, provided the target has no subgroups. Connected sessions remain active; moves must wait for pending connection or cleanup operations. The server inherits settings from its new location. A cross-file move is blocked if the server explicitly references a file-scoped credential or profile; change it to inherited or global credentials before moving. File-scoped SSH host trust remains with its original file. Both files become independently dirty: save the destination before saving the source to avoid losing the server.

Inheritable settings follow **global defaults -> file -> parent groups -> connection**. Global defaults apply across files but are not themselves a file node. Each inheritable settings section is inherited or overridden as a whole; individual values within a section are not independently inherited. The nearest applicable section override determines its effective values. Inheritance must distinguish an absent override from an explicit value such as `false`, an empty value, or a request to disable an inherited feature. The UI must be able to show both the effective values and their source without copying inherited values into every child. Inherited gateway settings are shown read-only, and switching inheritance on and off preserves the local draft.

Credentials and protocol-specific settings participate in this hierarchy. For example, a group can provide RDP and SSH defaults at the same time; a connection uses the settings for its own type. Settings for one protocol must not be discarded merely because a different connection type is selected.

Implementation status: Core provides typed connection models, settings and a shared in-memory secret store. The app restores connection files and their encrypted secret records, shows the file/group/connection tree and provides file menu operations. Tree context menus support editing file settings and adding, editing and deleting groups and servers. Global, file, group and server dialogs edit RDP and SSH sections independently, show inherited values and source, and preserve unrelated protocol settings. The shared credential editor supports global defaults and file, group and server inheritance, profiles, direct credentials and LAPS configuration. Global and file-scoped credential profiles can be managed in the UI. Selected RDP and SSH entries resolve inherited credentials and supported settings, prompting for unsaved or inaccessible passwords; end-to-end runtime verification remains necessary. RDP gateway Never, Always and Detect modes, separate username/password credentials and access-token cookie authentication are passed to the ActiveX client. Web account sign-in and credential protection modes are explicitly rejected until implemented. LAPS retrieval uses the Windows LAPS PowerShell module (`Get-LapsADPassword`) hosted in-process through the PowerShell SDK behind the `IExternalCredentialSource` abstraction; the LAPS domain is optional. Changes are tracked per file and require a save or discard decision on close or exit; global default edits are saved when accepted. Source navigation remains to be implemented. The DPAPI provider and its contract are in separate projects. Section implementations must be immutable and must not contain plaintext secrets; callers must retain and use the latest workspace snapshot.

### 5.2 Common and type-specific settings

- **Common connection identity** is strongly typed and shared by RDP, SSH and future types. Each connection has its own display name and server name or IP address; these are not group properties.
- **Inheritable settings** use strongly typed models for known settings sections, organized to support reuse by the corresponding properties-dialog tabs. Shared sections, such as credentials, apply across protocols where appropriate. Sections are inherited or overridden as a whole at global, file, group and connection levels.
- **Protocol-specific sections** live in Core, grouped by protocol, for example RDP connection, display and redirection settings, or SSH connection and terminal settings. Each protocol defines its defaults. The port belongs to the protocol's connection-settings section, not as a separate per-entry property. It inherits through the same hierarchy; a connection can override the section when a non-default port is needed.
- The global defaults, file, group and connection dialogs reuse settings controls with an explicit editing context. Global, file and group dialogs edit credentials and protocol sections; the connection dialog shows its applicable protocol settings. Absent global RDP and SSH sections use built-in protocol defaults. Connection-only identity fields are not shown as group settings. SSH connection settings currently cover the port, defaulting to 22.

Core preserves protocol identity and per-level override state. Settings are strongly typed in application code; the owning connection type interprets and validates its settings. JSON uses stable section identifiers rather than .NET assembly or class names and rejects unsupported sections rather than silently discarding them. File-version checks protect newer files; behavior when a known protocol is unavailable at runtime remains to be designed. Unprotected settings must not contain passwords.

### 5.3 RDP settings sections

The following typed sections are inherited independently as whole sections:

- **Connection:** start program, working directory, port (default 3389), and load-balancing configuration.
- **Gateway:** never use, always use, or detect; hostname; and use the connection credentials, a smart card, direct username/password or RD Gateway access token, or a separately selected username/password or token profile. Detect means use the gateway if a direct connection cannot be made; it does not discover a gateway hostname. Direct credentials use the shared credential editor and a secret scoped to global settings or the connection file. For profiles, the current type is resolved on each connection, so changing a profile between password and token applies to its gateway consumers. LAPS profiles cannot be used for a gateway. The password or token can be protected for storage or requested on first use and cached for the session; it is not stored in the gateway section. A token is encoded as null-terminated UTF-16, protected using current-user DPAPI and passed as a Base64 authentication cookie to the RDP control, as in [mRemoteNG/mRemoteNG#2462](https://github.com/mRemoteNG/mRemoteNG/pull/2462). Cancellation stops the connection. Gateway profile references follow the existing scope and deletion rules. If no hostname is configured, the client uses its default gateway profile; an explicit hostname selects explicit settings. Live gateway verification remains necessary.
- **Local resources:** sound playback, audio recording, Windows key combinations, clipboard, smart cards, WebAuthn, ports, location, printers, and no/all/selected drive redirection.
- **Security:** server authentication failure behavior, CredSSP, web account and credential protection mode (none, Restricted Admin or Remote Credential Guard). Certificate approvals shown by RDCMan are operating-system state, not inherited settings; their management remains to be designed.

The gateway choices are informed by [mRemoteNG's RDP documentation](https://github.com/mRemoteNG/mRemoteNG/blob/ccc9e64fa85c9752cc596cfe909e0a0ab62eed22/mRemoteNGDocumentation/protocols/rdp.rst) and its gateway implementation. Automated acquisition or refresh of access tokens is not implemented. The models do not establish that each feature is available on every supported Windows/RDP client version: capability checks, incompatible option handling and runtime verification remain necessary. RDCMan import preserves explicitly disabled gateways and supported explicit hostname, local bypass, shared credentials, smart-card or separate username/password settings; passwords are never imported. Incomplete or unsupported gateway configurations generate warnings and must be reviewed. Do not silently downgrade security or redirection settings when unavailable.

Built-in RDP defaults apply when no section is configured, and the same defaults are displayed in global and inherited settings. Port 3389 and no gateway are used. Local resources default to local sound, no audio recording, full-screen-only Windows keys, clipboard enabled, and smart cards, ports, location, printers and drives disabled. Security defaults to warning on server authentication failure, CredSSP enabled, no web account and no credential protection mode. This intentionally changes previously unconfigured connections, which left local resources and server authentication to the embedded client; explicit saved overrides remain effective. CredSSP enables NLA support but does not itself require NLA.

Local resource settings are applied to the embedded client before connection. Selected drives must be currently available and are matched case-insensitively by name, with an optional trailing backslash; All also permits dynamically attached drives. When WebAuthn is enabled, the application requests the Windows WebAuthn dynamic virtual-channel plug-in. If the plug-in is unavailable, warn and continue connecting; if the client rejects the setting, fail the connection and report the error. An unchecked setting leaves the client's default unchanged and does not guarantee WebAuthn redirection is disabled. Redirection is subject to client confirmation and server policy; WebAuthn has not been verified end to end.

### 5.4 Connection type abstraction

Each connection type is described to the shell through a small set of interfaces. These are illustrative, and the exact shapes will be settled in code:

- `IConnectionType`: an enum identity, a display name, default settings, and a factory that creates a session for a connection. Add a new enum value and update file-version handling when introducing a protocol.
- `IConnectionSettings`: the typed settings block, with serialization.
- `IConnectionSession`: the live session. It has connect and disconnect, a state with change events, and a handle to the view it shows (a WinForms `Control` supplied by the type's project).

The shell:

- lists registered types when creating a connection,
- asks the type for a settings editor,
- hosts the selected session's view, and potentially tiles in a later version, without tabs.

### 5.5 Storage

- Each connection document is stored as its own file; the app can have multiple documents open concurrently. Global defaults, profiles and protected global secrets are stored in the settings section of the application data under `%LOCALAPPDATA%\YACMan`.
- Settings > Options controls server ordering within each group: name (the default) or connected status followed by name. The Appearance tab allows separate custom colors for active and inactive connection icons, with RDP and SSH previews and a reset to default for each color; Windows high-contrast colors take precedence. It also offers opt-in modern visual styles that take effect on restart. Group order and the underlying connection files are unchanged; status ordering updates as sessions connect and disconnect. During an RDP reconnect, the server's tree status and position are retained until it succeeds or fails. These preferences are saved with the global application settings.
- The session section contains open-file paths, connected server IDs and the main window's normal bounds, maximized state and connection tree width. Application state is saved when global settings change and on confirmed shutdown. A canceled shutdown does not write a shutdown snapshot.
- The app automatically reopens the connection files that were open in the previous session. Files that cannot be reopened are reported and retained in the remembered list unless explicitly removed. At startup the user can choose which available servers to reconnect; unresolved references are reported and retained. If the saved window position is inaccessible, it is repositioned on the primary screen. A window closed while minimized restores its previous normal or maximized state.
- Connection files use the `.yacman` extension. Connection and application data use JSON serialization and include explicit override state, profiles, protected secret records and absolute paths of open files.
- Storage serializes connection groups, entries, profiles and settings models directly. File envelopes and protected secret records have separate representations; a settings-section converter preserves stable section identifiers. Model changes must not inadvertently alter the JSON contract.
- Connection and application files carry numeric versions and currently use version 2. Version 1 files remain readable and are written as version 2 when saved; missing MCP settings use their disabled and approval-required defaults. SSH host-key collections and group color are optional; absent host-key collections are empty and absent group color is neutral. Incompatible schema changes require a version increase and migration support so newer application versions can load older files and save them in the current format.
- Newer unsupported files are refused for both load and overwrite. Unknown sections, fields, duplicate properties, malformed data and files of the wrong kind are rejected rather than overwritten or silently discarded. Writes use a temporary file in the same directory and then replace the destination.
- Secrets are never stored in plaintext. File-scoped secrets are stored as protected records in their connection file; global secret records are stored with global data. Memory-only records contain no persisted ciphertext. Loaded records are registered with the common secret store without decrypting them.
- Workspace restoration reports per-file failures without preventing other files from opening. The application reports missing profile references, offers a repair dialog, preserves unavailable file paths, and saves the open-file list on shutdown.
- RDCMan import reads RDG schema versions 1 to 3, previews conversion notes, and creates a new connection file without modifying the source or overwriting an existing destination. It imports the hierarchy, server comments, RDP connection settings and direct usernames/domains. Passwords are not imported; named profile references become empty file-scoped profiles that must be configured. Unsupported settings are reported for manual review. Servers at file level or mixed with subgroups are placed in an `Imported servers` group. RDCMan application-wide defaults are unavailable; YACMan defaults apply where settings are inherited.

### 5.6 Profiles, credentials and LAPS

- Support named, shared credential profiles defined either **globally** or within a **connection file**. Global profiles are shared across files; file-scoped profiles belong to their file. A file, group or connection can select global profiles and profiles in its own file, but not profiles from another file. Global defaults can select only global profiles. Profile selection is inheritable and overridable at the global, file, group and connection levels. Profiles are referenced rather than copied; references must identify their scope so profiles with identical names are not confused.
- Provide profile management for global profiles and for each file's profiles, including add, edit and delete. Before deletion, check references in global defaults and all open files; block deletion and explain why when the profile is in use. Closed or unavailable files are not checked, so deleting a global profile can leave references in those files broken. Edits retain the profile ID and apply to all consumers when they next resolve it. Global changes are saved when accepted; file changes are saved with the connection file.
- When a file has a missing profile reference, open the file without crashing or blocking it, notify the user and offer a way to fix the reference. Preserve the unresolved reference until it is explicitly fixed; do not silently substitute another profile. Operations requiring the missing credentials must report the problem rather than proceeding with substituted credentials.
- The repair dialog lists explicit missing references by scope and ID, location and credential purpose, with the number of servers using each setting. One or more locations for the same missing reference can be replaced with a profile available to all selected locations, or explicitly changed to inheritance, no credentials, or connection credentials for the gateway as appropriate. Inheriting a gateway replaces the whole section. Apply requires confirmation; global defaults are saved immediately and changed connection files require saving. The dialog scans open files and does not infer a missing profile's name or automatically match profiles by name.
- A profile specifies how to obtain the server credential:
  - **Credentials:** use the configured username and password. The password may be saved with protection or kept only in memory.
  - **SSH private key:** use the configured username and an existing private-key file, with an optional protected or session-only passphrase.
  - **LAPS:** retrieve the local administrator password for the particular target server using Windows or legacy LAPS. The configuration must support the relevant domain and credentials for accessing LAPS data and decrypting encrypted passwords. The same identity is used for lookup and decryption; it is distinct from the retrieved server credential and may use a saved or memory-only password. The precise directory and authentication configuration remains to be designed.
- Resolve the selected or inherited profile for the target server whenever a connection or server operation needs credentials. A shared LAPS profile performs a lookup for each target server; it does not reuse one server's retrieved password for another. Report missing profile, lookup, decryption and authentication failures; do not silently substitute credentials.
- **DPAPI for saved passwords:** DPAPI is the default persistent protection for saved passwords, including saved LAPS lookup credentials. Use the Windows-only .NET [`ProtectedData`](https://learn.microsoft.com/en-us/dotnet/standard/security/how-to-use-data-protection) API (`CryptProtectData`/`CryptUnprotectData`): protect the password before saving, retain the resulting ciphertext, and unprotect it only when needed. This format is designed to be saved and decrypted later under the applicable Windows user/machine context; DPAPI derives the encryption key and the protected blob includes an integrity check.
- **Secret references and providers:** profiles and other consumers reference separately registered, typed secrets by ID and optional file scope. Direct credentials at global, file, group or connection level reference a secret in the corresponding global or file scope; descendants may inherit them. The editor registers a new record only after confirmation; replaced or deleted file-scoped direct records are removed after a successful file save, while a failed save or discard leaves the saved file unchanged. Global credential updates are persisted on confirmation. Each protected record retains its provider ID and ciphertext; memory-only records retain neither. Types identify the prompt (username/password, gateway token or gateway cookie); optional username and domain are metadata, not encrypted by the store. A provider interface encrypts and decrypts; a future vault that retrieves rather than decrypts secrets may need a separate abstraction. The RDP prompt distinguishes unsaved passwords, unknown providers and decryption failures. A prompted replacement is protected for the session only and never silently overwrites saved ciphertext.
- **Certificate protection:** a separate provider uses a versioned authenticated AES-256-GCM envelope with a fresh key per secret, wrapped with the selected RSA certificate's public key using OAEP-SHA-256. The effective global or file configuration selects the certificate for decryption; the envelope does not store a certificate identifier. Changing the global configuration saves re-protected global secrets and marks affected open inheriting files dirty after re-protecting their secrets in memory. Closed files and unsaved or discarded changes are not updated on disk; their prior configuration may be selected at file level to recover their secrets. Explicit configuration changes fail if affected secrets cannot be decrypted with either the previous or selected configuration. DPAPI and memory-only records are not converted.
- **Provider configuration:** protectors receive their own typed configuration records for protection and decryption. Settings persist a versioned structured configuration per provider; unrecognized providers and versions are retained without interpreting their data. Provider configuration must not contain plaintext secrets.
- **DPAPI scope and portability:** the saved-secret provider uses `CurrentUser`, normally restricting decryption to the same Windows account, usually on the same machine. Moving a configuration to another account or machine may require passwords to be re-entered; roaming profiles and backup arrangements can affect portability. The provider ID explicitly identifies this scheme.
- **Memory-only mode:** profile metadata and assignments may be saved, but the password is never intentionally persisted, even in encrypted form. After each application start, prompt the first time the relevant direct credential or LAPS lookup credential is needed. Cache the entered password for that application session and reuse it for subsequent connections and operations using the same profile and credential, including servers that inherit or share the profile. Prompt separately for a different profile or credential. If the prompt is cancelled, cancel the pending operation without caching a password. Clear and dispose cached values when no longer needed or on application exit; prompt again after the next start. This cache policy does not apply to passwords retrieved from LAPS.
- **In-memory protection:** any password YACMan retains in memory must be encrypted while not actively being used, regardless of whether it was entered, loaded from storage or retrieved from LAPS or a future provider. Retain saved DPAPI-protected passwords as encrypted bytes and decrypt only when needed; do not retain a plaintext copy after use. LAPS passwords are resolved when needed and are not persisted; if retained beyond an operation, they must also be protected in memory, without changing the LAPS cache policy. Do not use `SecureString` as the session-cache design.
- Prompted values are cached separately from persisted records using Windows [`CryptProtectMemory`](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectmemory) and `CryptUnprotectMemory`, with the `SAME_PROCESS` scope. Unlike `CryptProtectData`, this mechanism is specifically for temporary in-memory data: it works in place, requires a buffer length that is a multiple of 16 bytes, and its ciphertext must not be persisted because it cannot be decrypted after the process ends. The session store zeroes cached buffers on disposal. This protection is not a substitute for saved-secret protection: memory plaintext exists before protection and when unprotected for use, and same-process scope does not defend against malicious code in this process. Callers must dispose returned plaintext leases promptly and clear their own input buffers. The prompt callback may run off the UI thread and must marshal UI work; do not silently fall back to plaintext if protection fails.
- **Temporary plaintext:** passwords are exposed before protection and whenever decrypted for use. Minimize plaintext copies and their lifetime, avoid immutable strings where possible, clear owned mutable buffers promptly even on errors, and never log secrets. APIs or controls may create copies outside our control. Memory-only mode prevents intentional password persistence but does not protect against a compromised process, privileged attacker, or all operating-system and diagnostic copies; in-memory encryption is defense in depth, not a guarantee.
- Use abstractions that allow future options such as certificate-based protection and key-vault storage without changing consumers. A vault may retrieve a secret rather than simply encrypt or decrypt a locally stored value.
- LAPS support covers Windows LAPS (`msLAPS-Password`, `msLAPS-EncryptedPassword`) and legacy LAPS (`ms-Mcs-AdmPwd`), read via LDAP/AD.
- Encrypted Windows LAPS passwords need to be decrypted with care. Details are to be designed.
- LAPS is resolved when needed. The password is not persisted.

### 5.7 SSH host trust

- SSH.NET provides the SSH transport with password or private-key-file authentication. The selected key file is referenced, not copied; key credentials can be direct or shared through global or file-scoped profiles and inherited like other credentials. An optional key passphrase is either requested once per session or protected by the selected secret provider; an unencrypted key requires no prompt. File paths may need updating on other machines, and DPAPI-protected passphrases may need re-entering. Key credentials are SSH-only and cannot be used as passwords for RDP, LAPS or PowerShell.
- The server's host key is verified before authenticating; YACMan does not rely on SSH.NET's default host-key trust behavior. When a domain is provided, SSH uses `username@domain`; otherwise it uses the username unchanged. A fully qualified username can be entered directly with the domain field left blank. Host certificates, SSH agents and keyboard-interactive authentication are not supported.
- For an unknown host and port, display the key type and SHA-256 fingerprint and ask the user to verify it through a separate trusted channel. Offer to save trust in the connection file or in local application storage, or cancel. First-use approval alone cannot prevent interception.
- On later connections, compare the presented public key with the saved key. A connection-file key takes precedence over an application key for the same host and port; a mismatch must not fall back. A changed key fails the connection and requires explicit user approval to replace it. Report persistence failures instead of silently trusting the key.
- The rejected connection ends before the approval dialog; after saving an unknown or replacement key, the user connects again. Changed keys are replaced in their existing scope. File-scoped trust updates are persisted without saving unrelated pending connection edits.
- SSH servers can have independently selectable child SSH sessions alongside the main session. Each child resolves current inherited settings and credentials, verifies host trust, and owns its terminal and transport lifecycle. Disconnecting one session leaves the others connected; child sessions are not restored after exit.

### 5.8 Server operations

- Provide operations such as listing sessions and logging off a session through PowerShell remoting to the selected server, using credentials resolved from that server's profile. These operations are independent of an interactive RDP session.
- Also plan an interactive PowerShell remoting connection for administering Windows servers, using the reusable terminal component with a PowerShell-specific host adapter. It is not equivalent to an SSH PTY and its hosting and interaction semantics remain to be designed.
- The tree can show multiple independently selectable PowerShell sessions under an RDP server. Selecting the server itself always displays its RDP session. Each PowerShell child owns its terminal, remote runspace and lifecycle, and can be disconnected independently. Sessions are not restored after exit. RDP entries save PowerShell remoting settings for transport, port and configuration name; interactive sessions and server operations resolve the same settings and credentials.
- `YACMan.PowerShell` provides a shared WSMan runspace connection and serialized command execution. Interactive commands run through PowerShell's normal host formatting pipeline. YACMan supplies a custom `PSHost`, `PSHostUserInterface` and `PSHostRawUserInterface`; remote host writes and clear-buffer requests are forwarded over PSRP into TerminalView, `SupportsVirtualTerminal` is enabled, and terminal dimensions populate RawUI. Commands are submitted by Enter, state persists within the runspace, the remote `prompt` function supplies prompts, arrow/Home/End keys edit the line, Up/Down use local history, Ctrl+C cancels a running command, `cls` uses the PSHost clear path and `exit` closes the session. PSRP over WS-Management is not an xterm protocol and does not provide a native terminal byte stream. The host renders verbose, debug, warning, information and progress callbacks into the terminal. Full console applications and PSReadLine integration remain future work; PSHost improves host semantics but cannot turn PSRP into xterm. PSReadLine is not bundled as a public stable library and its editor integrations use private version-sensitive hooks, so integration must be optional and version-checked with the current line editor as fallback. It uses the configured endpoint and either the resolved credentials or the current Windows identity; certificate checks remain enabled. The SDK requires a `SecureString` credential for explicit authentication, held by the connection until disposal. Script definitions explicitly declare whether successful output is shown. Scripts with output open an output dialog; scripts without output report only failures.
- The app-owned list-sessions operation runs `quser.exe` through the pooled PowerShell command service and displays its raw text through the generic output dialog. Logoff requires a configured login username. It queries `quser` and requires exactly one active matching username before invoking `logoff.exe`. Zero or multiple matches fail safely without logging off. This follows RDCMan's legacy fail-closed matching model, but without WTS domain/client-name disambiguation, so same-username ambiguity is deliberately rejected. The script is output-less on success. Both operations use the server's inherited credentials and PowerShell remoting settings and report connection, authentication, authorization and command failures. Future user-defined scripts should use the same definition and executor. Interactive remoting and the operations still require real endpoint verification.
- Remoting requires a reachable, appropriately configured endpoint and sufficient permissions; report connection, authentication and authorization failures to the user. Confirm destructive actions such as logging off a session.
- In a later version, allow users to define custom scripts and run them from a server's context menu using the same server and profile. Script storage, parameterization, execution safeguards and error reporting are to be designed before implementation.

## 6. RDP

- Hosted through the `AxMSTSCLib` wrapper generated at build time (D14), which is an `AxHost` subclass.
- The interop is generated by a `COMReference` to the type library (`MSTSCLib`, GUID `8c11efa1-92c3-11d1-bc1e-00c04fa31489`) with `WrapperTool=aximp`. The build machine needs `mstscax.dll` and its registered type library, so builds run on Windows. The spike found that `dotnet build` fails with MSB4803 because its MSBuild cannot resolve COM references; Visual Studio's full MSBuild generates the wrappers. Generation reports warnings for some unrelated COM members whose arguments cannot be marshalled; the interfaces used by the spike still require baseline and runtime validation.
- The app also references the type library so the generated wrappers are included in its runtime dependency manifest; a transitive project reference alone copied the assemblies but did not make them loadable. Build and CI behavior should be rechecked when the interop approach is finalized.
- At runtime, probe supported class IDs in descending order (11, 10, 9) and instantiate the newest available class with a generated wrapper. Common operations use the class 9 interface. Unsupported or absent classes are skipped; unexpected activation errors are reported. A missing newer wrapper is reported rather than silently ignored. Add a class ID to the version catalog when a future class is explicitly supported.
- Wrapper availability depends on the type library on the build machine. To support classes through 11 in a distributed build, generate wrappers from a machine whose registered type library includes class 11, and verify the resulting application on the Server 2019 baseline. A build generated from an older library can run with class 9, but cannot select wrappers absent from that build. Newer interfaces and features require explicit capability checks and implementation; selecting class 11 alone does not enable them.
- The minimum supported ActiveX class is 9; server and client features may have additional requirements.
- The first version covers connect, disconnect and manual reconnect, credentials, resolution and smart sizing, resize on window or view change, clipboard and drive redirection, and reporting the disconnect reason.
- Manual reconnect disconnects and cleans up the existing RDP control before resolving current settings and credentials and establishing a new connection. It does not log off the remote session. Server policy and authentication requirements determine whether a locked session is unlocked without further input.
- For unexpected disconnects, retrieve the client's error description and extended reason during the disconnect event. Show these with the numeric reason in the server's error panel; retain the reason if the description is unavailable.
- An early spike verifies the RDP control and connection; session lifetime, DPI and reconnect need further verification.

## 7. UI

The standalone terminal is an initial rendering prototype, used for SSH sessions in the right-hand panel; PowerShell remoting is not yet connected. `TerminalControl` owns its injected `ITerminalEngine`, accepts UTF-8 output on the UI thread, emits input and terminal replies, and reports grid changes. The SSH host forwards input, terminal replies and dimensions to an `xterm-256color` shell, and marshals output to the UI thread. Drag to select text; Ctrl+Shift+C copies and Ctrl+Shift+V pastes. Right-click copies and clears a selection, or pastes when nothing is selected. Paste follows the terminal's bracketed-paste mode; multi-line text can execute commands in a shell. Selection is cleared when the terminal is resized or changes buffers. Font styles, images, full Unicode shaping and terminal compatibility require further work. The demo hosts a local `cmd.exe` session through Windows ConPTY, independently of the terminal component. Run it with `dotnet run --project src\tests\TerminalView.Demo\TerminalView.Demo.csproj`; run terminal component tests with `dotnet test --project src\tests\TerminalView.Tests\TerminalView.Tests.csproj`. ConPTY behavior on the supported Windows baseline remains to be verified.

- Left: tree with each open connection file as a top-level node, containing groups and connections. Right: the selected session, with a potential tile view for several live sessions later. There are no session tabs.
- Provide a properties dialog with multiple settings tabs for global defaults, files, groups and connections, as applicable. These are settings tabs, not session tabs. Include common, credential and relevant protocol-specific sections; exact tab grouping can evolve. Reuse section controls with an explicit editing context and typed section models, distinguishing group and connection editing as well as protocol types.
- For each inheritable settings section, show an explicit inherit/override control, the effective values and their source. A source control opens the source's properties for editing. When inheriting, inherited values are visibly read-only; when overriding, the user can edit the local values for the whole section.
- Provide profile management for global and file-scoped profiles. Identify each profile's scope in the selection and management UI.
- Standard WinForms controls, with a native look. A modern theme is not a goal.
- High-DPI with `PerMonitorV2`.

## 8. Open questions

1. **File encryption.** Whether an entire connection file can also be password-protected.
2. **Secret portability.** How to help users re-enter credentials when DPAPI data cannot be decrypted on another account or machine.
3. **Terminal compatibility.** Define the supported terminal features and verify SkiaSharp native dependencies, rendering and ConPTY on the supported Windows baseline.
4. **SSH jump hosts.** Design SSH jump host settings separately from the RDP gateway section.
5. **Plugin loading.** Whether connection types are compiled in, or can be loaded from separate assemblies.
6. **`.rdg` coverage.** Whether to expand import beyond the currently supported settings and add export.
7. **Tiles.** Interaction model for the tile view, given that each session is a native window.
8. **Packaging.** MSI, MSIX, a portable zip, winget.
9. **Verify D6** on a real WS2019 machine: the RDP client interface versions available.
10. **Interop generation (D14).** Validate full MSBuild's `COMReference` + `aximp` generation on the supported baseline and in CI; `dotnet build` does not support `ResolveComReference`. A fallback is to declare the needed COM interfaces by hand with `[ComImport]`, which avoids the build tool dependency and limits the code to the WS2019 interface set.
11. **Profile lifecycle.** How should same-name profiles be presented, and what happens when an in-use profile is edited?
12. **LAPS configuration.** Which domain, directory and authentication options are needed for the shared lookup and decryption identity?

## 9. Milestones (proposed)

1. **Spike:** WinForms host for `MsRdpClient` to verify an RDP connection.
2. **Core:** multi-file connection tree and model, layered settings and profile references, JSON storage, credential abstraction, unit tests. Application integration and complete credential handling remain.
3. **App shell:** multiple-file tree, tabbed properties and profile editors, selected session view, RDP end to end.
4. **`.rdg` import.**
5. **LAPS.**
6. **Server operations:** PowerShell remoting for listing and logging off sessions.
7. **SSH.**
8. **Tiles.**
9. **Custom server scripts.**
