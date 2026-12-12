# YACMan Design Document

YACMan ("Yet Another Connection Manager") is an open-source, lightweight connection manager for Windows administrators. It is inspired by the workflow of Microsoft's RDCMan: a tree of servers on the left, sessions in tabs or tiles on the right. It deliberately stays small.

This document records decisions and open questions. Each decision states its reason so it can be revisited.

## 1. Goals

- A focused, RDCMan-like experience: group servers in a tree, connect, switch between sessions quickly.
- Support several connection types behind one model: RDP and SSH now, other types later.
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
| D3 | Language and runtime are **C# on .NET 10**. | Current runtime, good Windows and COM support. |
| D4 | UI toolkit is **WinForms**. | The RDP ActiveX control is hosted natively by `AxHost`, so there is no airspace, key-routing or DPI mismatch. It also matches the RDCMan look. |
| D5 | RDP uses the **Microsoft RDP ActiveX client (`mstscax.dll`, `MsRdpClient`)**. | It is the supported client with full feature coverage (clipboard, drive redirection, smart sizing, multi-monitor). It is a system component, so it is called, not redistributed. |
| D6 | Minimum supported OS is **Windows Server 2019 / Windows 10 1809**. Only the RDP client interfaces available there are used. | Gives a single code path with no fallbacks for older clients. The exact interface versions are to be verified on a WS2019 machine. |
| D7 | Target `net10.0-windows`, `win-x64` only. | Windows only, one architecture to test. |
| D8 | The connection model is **protocol-agnostic**. RDP and SSH are two connection types behind one abstraction. | New types must be addable without changing the tree, storage or UI shell. See section 5. |
| D9 | SSH implementation is **deferred**. | The terminal control is the hardest part of SSH and is not needed to settle the model. Candidates: SSH.NET with WebView2 + xterm.js, or a native-drawn terminal. |
| D10 | No code is copied from RDCMan, mRemoteNG or other managers. Behaviour is implemented from public documentation and observation. | Avoids licence and copyright issues. |
| D11 | The `.rdg` format is read and written for interoperability only, from observed files and public docs. | Interoperability is allowed. The README may say "imports RDCMan `.rdg` files" as a factual reference. |
| D12 | The README carries the disclaimer "Not affiliated with or endorsed by Microsoft". | Avoids implying an affiliation. |
| D13 | Credentials are never persisted in plaintext. **DPAPI is the default** for saved passwords; a **memory-only** option is also supported. Credential abstractions allow future protection and storage providers. | Protect saved secrets while allowing users to avoid persistence and enabling additional providers later. |
| D14 | The RDP interop assemblies (`MSTSCLib`, `AxMSTSCLib`) are **generated at build time** from the system `mstscax.dll` (`COMReference` with `aximp`). Prebuilt interop assemblies or NuGet packages such as `AxMSTSCLib` are not used. | Nothing from Microsoft is redistributed, and the interop always matches the type library on the build machine. The NuGet package of that name is anonymous, unlicensed and unmaintained. mRemoteNG takes the same approach. |
| D15 | Server administration operations use **PowerShell remoting** with the credentials resolved from the selected server's profile. | Provide operations such as listing and logging off sessions without coupling them to the interactive RDP session. |

## 4. Architecture

The solution is split so that everything except the shell is free of UI types.

```
YACMan.sln
  src/
    YACMan.Core     Connection model, tree, storage, .rdg import, credential
                    and LAPS abstractions. No UI references.
    YACMan.Rdp      RDP connection type: AxHost wrapper over MsRdpClient and
                    the RDP-specific settings.
    YACMan.Ssh      SSH connection type (later).
    YACMan.App      WinForms shell: tree, tabs/tiles, dialogs.
  tests/
    YACMan.Core.Tests
```

Rules:

- `Core` does not reference WinForms or any connection-type project.
- Each connection type is its own project and plugs in through the interfaces in `Core`.
- `App` is the only place that knows about all of them.

## 5. Connection model

The central design requirement is that saving and handling connections works for any type.

### 5.1 Tree

A document holds a tree of nodes:

- **Group**: has a name, child nodes and *inheritable settings*.
- **Connection**: a leaf with a name, a connection type, type-specific settings and optional overrides of inheritable settings.

As in RDCMan, settings are inherited from the parent group unless the node overrides them.

### 5.2 Common and type-specific settings

Settings fall into two sets:

- **Common settings** apply to every type: display name, host, port, profile reference, gateway or jump host reference, tags and notes.
- **Type-specific settings** belong to one connection type, for example RDP display and redirection options, or SSH key and terminal options.

Type-specific settings are stored as an opaque, typed block. `Core` stores and round-trips it. Only the owning type interprets it.

### 5.3 Connection type abstraction

Each connection type is described to the shell through a small set of interfaces. These are illustrative, and the exact shapes will be settled in code:

- `IConnectionType`: a stable string id (`"rdp"`, `"ssh"`), a display name, default settings, and a factory that creates a session for a connection.
- `IConnectionSettings`: the typed settings block, with serialization.
- `IConnectionSession`: the live session. It has connect and disconnect, a state with change events, and a handle to the view it shows (a WinForms `Control` supplied by the type's project).

The shell:

- lists registered types when creating a connection,
- asks the type for a settings editor,
- hosts the session's view in a tab or tile.

### 5.4 Storage

- The document is stored as a single file. JSON is the leading candidate; Protocol Buffers is an alternative to evaluate if measurements show a need. The format is not yet decided.
- Each connection stores its type id, so unknown types survive a load and save intact. An unknown type shows as unavailable and its settings are preserved.
- The file carries a format version number to support migrations.
- Passwords are never stored in plaintext. Whether DPAPI-protected values live in the document or a separate store remains to be decided (see D13).

### 5.5 Profiles, credentials and LAPS

- Support multiple named, shared **global profiles**, each assignable to individual servers or groups. A server inherits its group's assigned profile unless it overrides it; nested groups follow the same inheritance rules. Profiles are referenced rather than copied. The storage scope of global profiles is to be decided.
- A profile specifies how to obtain the server credential:
  - **Credentials:** use the username and password configured for the profile. The password may be saved with protection or kept only in memory.
  - **LAPS:** retrieve the local administrator password for the particular target server using Windows or legacy LAPS. The profile includes credentials for accessing LAPS; these lookup credentials are distinct from the retrieved server credential and may use either saved or memory-only passwords. Details of the lookup configuration are to be designed.
- Resolve the selected or inherited profile for the target server whenever a connection or server operation needs credentials. A shared LAPS profile performs a lookup for each target server; it does not reuse one server's retrieved password for another. Report lookup and authentication failures; do not silently substitute credentials.
- **DPAPI** is the default for saved passwords and the first persistent protection implementation, including saved LAPS lookup credentials. Use the Windows-only .NET [`ProtectedData`](https://learn.microsoft.com/en-us/dotnet/standard/security/how-to-use-data-protection) API from the `System.Security.Cryptography.ProtectedData` package: protect the password before saving, retain the encrypted bytes, and unprotect them only when needed. DPAPI manages the encryption keys.
- **DPAPI scope and portability:** `CurrentUser` is the recommended default, normally restricting decryption to the same Windows account, usually on the same machine. `LocalMachine` can allow other users on the same machine to decrypt the data and does not provide per-user isolation. The scope and storage location remain to be decided. Moving a configuration to another account or machine may require passwords to be re-entered; roaming profiles and backup arrangements can affect portability. Report decryption failures explicitly.
- **Memory-only mode:** profile metadata and assignments may be saved, but the password is never intentionally persisted, even in encrypted form. After each application start, prompt the first time the relevant direct credential or LAPS lookup credential is needed. Cache the entered password for that application session and reuse it for subsequent connections and operations using the same profile and credential, including servers that inherit or share the profile. Prompt separately for a different profile or credential. If the prompt is cancelled, cancel the pending operation without caching a password. Clear and dispose cached values when no longer needed or on application exit; prompt again after the next start. This cache policy does not apply to passwords retrieved from LAPS.
- **In-memory protection:** any password YACMan retains in memory must be encrypted while not actively being used, regardless of whether it was entered, loaded from storage or retrieved from LAPS or a future provider. Retain saved DPAPI-protected passwords as encrypted bytes and decrypt only when needed; do not retain a plaintext copy after use. LAPS passwords are resolved when needed and are not persisted; if retained beyond an operation, they must also be protected in memory, without changing the LAPS cache policy. Do not use `SecureString` as the session-cache design.
- Evaluate Windows [`CryptProtectMemory`](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectmemory) with same-process protection for in-memory secrets that are not already stored in an appropriate encrypted form. It protects memory during the running process and is separate from DPAPI protection for saved passwords. Finalize the mechanism after reviewing the input and RDP/PowerShell API boundaries; do not silently fall back to plaintext if protection fails.
- **Temporary plaintext:** passwords are exposed before protection and whenever decrypted for use. Minimize plaintext copies and their lifetime, avoid immutable strings where possible, clear owned mutable buffers promptly even on errors, and never log secrets. APIs or controls may create copies outside our control. Memory-only mode prevents intentional password persistence but does not protect against a compromised process, privileged attacker, or all operating-system and diagnostic copies; in-memory encryption is defense in depth, not a guarantee.
- Use abstractions that allow future options such as certificate-based protection and key-vault storage without changing consumers. A vault may retrieve a secret rather than simply encrypt or decrypt a locally stored value.
- LAPS support covers Windows LAPS (`msLAPS-Password`, `msLAPS-EncryptedPassword`) and legacy LAPS (`ms-Mcs-AdmPwd`), read via LDAP/AD.
- Encrypted Windows LAPS passwords need to be decrypted with care. Details are to be designed.
- LAPS is resolved when needed. The password is not persisted.

### 5.6 Server operations

- Provide operations such as listing sessions and logging off a session through PowerShell remoting to the selected server, using credentials resolved from that server's profile. These operations are independent of an interactive RDP session.
- Remoting requires a reachable, appropriately configured endpoint and sufficient permissions; report connection, authentication and authorization failures to the user. Confirm destructive actions such as logging off a session.
- In a later version, allow users to define custom scripts and run them from a server's context menu using the same server and profile. Script storage, parameterization, execution safeguards and error reporting are to be designed before implementation.

## 6. RDP

- Hosted through the `AxMSTSCLib` wrapper generated at build time (D14), which is an `AxHost` subclass.
- The interop is generated by a `COMReference` to the type library (`MSTSCLib`, GUID `8c11efa1-92c3-11d1-bc1e-00c04fa31489`) with `WrapperTool=aximp`. Whether this works with `dotnet build` on .NET 10 or needs full MSBuild is to be verified in the spike. The build machine needs `mstscax.dll`, so builds run on Windows.
- The generated interop exposes the newest interface versions of the build machine's client. Code must only use members available on the WS2019 client (D6), so the build should be done on, or checked against, that baseline.
- Minimum client is the one shipped with WS2019 / Windows 10 1809 (D6).
- The first version covers connect and disconnect, credentials, resolution and smart sizing, resize on window or tab change, clipboard and drive redirection, and reporting the disconnect reason.
- Handling of tab switching (keeping the control alive rather than recreating it), DPI and reconnect is to be proven early with a small spike.

## 7. UI

- Left: tree of groups and connections. Right: sessions as tabs, with a tile view for several live sessions at once.
- Standard WinForms controls, with a native look. A modern theme is not a goal.
- High-DPI with `PerMonitorV2`.

## 8. Open questions

1. **Settings file format and encryption.** JSON or Protocol Buffers, and whether the file itself can be password-protected.
2. **DPAPI storage.** Choose user or machine scope, where protected values are stored, and how credentials behave when moving a configuration to another user or machine.
3. **SSH terminal.** WebView2 + xterm.js or a native control (D9).
4. **Gateway and jump hosts.** An RD Gateway for RDP and a jump host for SSH. A common model or two separate ones.
5. **Plugin loading.** Whether connection types are compiled in, or can be loaded from separate assemblies.
6. **`.rdg` coverage.** Which parts of the format to import in the first version, and whether to export.
7. **Tiles.** Interaction model for the tile view, given that each session is a native window.
8. **Packaging.** MSI, MSIX, a portable zip, winget.
9. **Verify D6** on a real WS2019 machine: the RDP client interface versions available.
10. **Interop generation (D14).** Confirm `COMReference` + `aximp` builds under .NET 10 and in CI. A fallback is to declare the needed COM interfaces by hand with `[ComImport]`, which avoids the build tool dependency and limits the code to the WS2019 interface set.

## 9. Milestones (proposed)

1. **Spike:** WinForms host for `MsRdpClient`: tabs, resize, DPI, reconnect.
2. **Core:** connection tree and model, storage, credential abstraction, unit tests.
3. **App shell:** tree, tabs, a connection editor, RDP end to end.
4. **`.rdg` import.**
5. **LAPS.**
6. **Server operations:** PowerShell remoting for listing and logging off sessions.
7. **SSH.**
8. **Tiles.**
9. **Custom server scripts.**
