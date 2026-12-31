# Custom Scripts and MCP Design

Status: the application-level MCP settings, authenticated loopback HTTP host, OAuth-style client approval, file/group/server MCP access policy storage and editor, connection-tree discovery, event-log tools, file listing, reading, editing and copying tools, command execution, and four global approval modes are implemented. AI-guided approval, other remote tools and custom scripts are not implemented.

## 1. Purpose

Let a user define reusable actions for servers managed by YACMan, run them directly from a server's context menu, and make selected actions available to external agents through a YACMan Model Context Protocol (MCP) server. Remote actions use PowerShell remoting or SSH as appropriate. The feature should make routine administration and investigation easier without turning YACMan into a general monitoring or orchestration platform.

Proceed with MCP as an optional YACMan capability rather than a separate product. YACMan hosts the initial local HTTP endpoint; whether a standalone or headless option is useful later remains to be designed.

This document extends the [main design](design.md), especially server operations, connection settings and credentials.

## 2. Goals

### Scripts and commands

- Let users define reusable PowerShell and Bash scripts or commands, and run applicable actions from a server entry's context menu.
- Each script has one language, initially PowerShell or Bash; multiple language variants in one definition are not required. Language and transport are separate: PowerShell can run over PowerShell remoting or SSH, while Bash uses SSH. The runner selects a compatible configured transport for each target; selection details remain to be designed.
- For a group, report incompatible targets as skipped and a missing interpreter as a failure. Bash on Windows is unsupported initially and should be reported as incompatible. Do not retry an action over another transport after it has started, since it may already have changed the target.
- Provide built-in scripts using the same model and capabilities as custom scripts. Built-in definitions are supplied by YACMan and cannot be changed or removed; their availability can be configured like that of custom scripts. MCP approval is controlled globally.
- Each script has separate application and agent availability settings alongside its definition. Both are disabled by default and can be enabled by the user there, including application access to built-in scripts.
- Support targeting an individual server or a group. Group targets include servers in nested groups and temporary Quick Connect entries. Check the effective permissions for each server; run on permitted servers and report disallowed servers as skipped. Show results separately per server, with an overall summary of successes, failures and skipped servers.
- If any permitted server requires approval, request one approval covering the entire permitted set, showing the target servers before approval. Do not request separate approvals for each server.
- Run remote actions using the appropriate transport and each target server's configured settings and credentials. For now, do not select a different identity for a script. Actions must also work on disconnected servers by opening a separate remote connection when needed; an interactive RDP, SSH or PowerShell session is not required.
- Define named, typed parameters separately from the script content, including required parameters and optional parameters with defaults, so both YACMan and MCP clients can collect the inputs. Users can configure the parameter definitions.
- For PowerShell, discover supported parameter information from the script to populate an initial definition, which the user can then configure. Discover metadata without running the script. For Bash, define parameters separately without introducing a custom metadata comment convention. The supported types, validation and discovery behavior remain to be designed.
- Return script output as text for now. Provide a usable way to see progress, results and errors; the exact input and output experience remains to be designed.
- Build on existing server-operation behavior where appropriate, including explicit failure reporting and confirmation of destructive actions.

### MCP access for agents

- Provide an MCP server in YACMan so an external agent can discover and invoke actions that the user has made available for a server or group. The MCP server is disabled by default and initially limited to local clients.
- Support GitHub Copilot as a client while designing for interoperability with MCP-compatible clients generally, rather than tying the feature to a particular client.
- Provide a globally available connection-tree discovery tool. It cannot be disabled by file, group or server settings. Return MCP-visible files, groups and servers even when no remote action tools are available, with ancestor paths needed for visible descendants. Include connection state and active session types without exposing credentials.
- A file, group or server has an **MCP visible** setting and a list of allowed action tools. These settings inherit as a whole or override the whole section. MCP tool-call approval is a separate global setting.
- Start with a few built-in tools to test the initial implementation, and make it easy to add more later. Potential tools include listing directories and files, reading files, and, for Windows targets, reading the registry and event logs; the initial selection remains open.
- Include custom scripts and support for state-changing agent actions in the initial version, alongside read-only built-in tools, subject to the user's availability and approval settings.
- Defer RDP screenshots until after the core MCP functionality is working. Both YACMan-hosted and other remote desktop sessions remain future scenarios; their design and feasibility are not initial implementation gates.
- Allow user-defined PowerShell scripts and SSH commands or scripts to be offered as custom tools as well as being run manually.
- Make failures and unavailable capabilities clear to both the user and the calling agent; do not imply an action succeeded when it did not.

### Control and trust

- Give users an **MCP visible** setting and action-tool allowlist at the connection-file, group and server levels, including nested groups. As with RDP settings, the whole MCP access section inherits or is overridden as a whole. The connection-tree discovery tool is globally available and is not controlled by these allowlists.
- Keep MCP approval separate from file/group/server access. Users select one global mode; there are no per-tool, file, group or server approval overrides. The modes and their behavior are defined in section 5.4.
- Use MCP client elicitation when approval is required. If the client cannot perform elicitation, reject the action for now; do not execute an action when approval is declined or cancelled.
- MCP hints, such as read-only and destructive hints, are descriptive, not proof that a tool is safe: reads can disclose sensitive data, and custom scripts can have effects that their hints do not reveal.
- Make the effective permissions understandable, including their source and whether an action is available to an agent, to a person through the context menu, or both.
- Respect the existing connection, credential and SSH host-trust configuration. Remote access is subject to the target's own authentication and authorization; YACMan permissions do not grant remote privileges.
- Account for sensitive results, including file contents, event logs, registry data and screenshots, as well as the risks of custom code and agent-supplied input. The trust and approval model must be agreed before enabling agent access.
- Plan to log tool calls to disk. The initial implementation may use a fake logger at the logging point and must not imply that calls are persisted until disk logging is implemented. Log content, sensitive-data handling and retention remain to be decided.
- Keep YACMan's existing connection and manual administration workflows working when scripts or MCP access are not configured.

## 3. Suggestions for discussion

These are proposals, not decisions:

- **Shared and imported configuration:** trust MCP visibility and permissions stored in opened connection files; do not add a separate local file-trust gate. Custom scripts and their sharing remain deferred.
- **Provide transparency:** show the target, tool, caller, inputs, outcome and relevant timing to the user, while avoiding logging credentials and unnecessarily retaining sensitive inputs or results. Agree on retention and redaction before deciding what to record.
- **Bound execution:** consider cancellation, time limits and output limits; report when output is truncated or an operation cannot be stopped. Make it clear that cancelling a request may not undo remote changes.

## 4. Open questions

### Product and permissions

1. **Agent access and approvals:** How should MCP hints be assigned to built-in tools and custom scripts, including sensitive reads? How should AI-guided approval instructions and results be presented to users?
2. **Policy details:** How should future action definitions interact with connection-file permissions and whole-section overrides?
3. **Definitions and sharing:** Should sharing custom script definitions be supported later, and how should users review them?
4. **Scope and rollout:** Which small set of built-in tools is best for initial testing? Additional built-in tools and screenshot support can follow later.

### Execution and user experience

5. **Inputs and results:** Which parameter types, PowerShell metadata and validation rules should scripts support? How should rediscovery report conflicts or unsupported metadata? How should large text results and errors be presented?
6. **Group execution:** How should cancellation and incomplete per-server outcomes be presented alongside the group summary?
7. **Script transports:** How should the runner select among compatible configured transports, locate remote interpreters and determine target compatibility?
8. **RDP screenshots (deferred):** How should users or agents identify the session to capture, including one not hosted by YACMan? What permissions and prerequisites are needed, and what happens if a session is disconnected, minimized, locked or covered? How do approval presets apply to captures?
9. **Client access:** How should multiple YACMan instances be distinguished? Per-client identity and authorization remain future design questions.
10. **Visibility and history:** What information should users see while actions run and afterward? Which calls and fields should be logged, should manual executions be included, and what retention and sensitive-data protections should apply once disk logging is implemented?
11. **Availability and safety:** What limits are needed for running time, output size and concurrent requests? How should user approval, cancellation, connection failures and remote operations that continue after cancellation be reported?

## 5. Initial technical design proposal

The following is a proposal to review, not an implementation commitment. Focus first on working core MCP functionality; defer screenshot design and feasibility work. Assume clients support elicitation and do not make client compatibility verification a prerequisite.

### 5.1 Existing building blocks

- `src/YACMan.PowerShell/PowerShellScript.cs` has a script definition with name, script text and output visibility, plus an executor that passes named parameters to PowerShell and reports errors. `src/YACMan.App/Connections/PowerShellServerOperations.cs` defines existing list-session and logoff scripts. They are app operations today, not an MCP catalog; their existing UX and safety checks must be preserved.
- `src/YACMan.App/MainForm.PowerShell.cs` connects these operations to the app and an output dialog. Separate orchestration and presentation from execution so app and MCP calls share authorization and result handling without requiring dialogs inside Core.
- `src/YACMan.Core/ConnectionTree/ConnectionWorkspace.cs` resolves whole settings sections through the hierarchy and identifies their source. `src/YACMan.Core/Storage/JsonStorageDtos.cs` persists global and connection-file data. Extend existing versioned storage and immutable workspace update patterns rather than bypassing them.
- `PowerShellRemotingPlan` accepts RDP entries; `SshConnectionPlan` accepts SSH entries. RDP entries use PowerShell remoting for actions, and SSH entries use SSH or SFTP. Neither connection type establishes the remote operating system. `SshSession` owns interactive shells; `SshCommandService` runs noninteractive commands and SFTP operations separately.
- `src/YACMan.App/Connections/SessionManager.cs` tracks live sessions and exposes a connected RDP view. Tree discovery must also account for PowerShell children and temporary entries; persistent connection-file data alone does not describe the live tree.

### 5.2 Components and action model

Propose an application-independent action layer with stable IDs for built-in and custom definitions. A definition contains a name, description, one language and body, typed parameter definitions, MCP hints, and separate app and agent enablement. Built-ins are immutable definitions with editable local availability; custom definitions are editable. MCP approval is configured globally rather than per action. Treat tree discovery as a built-in operation using the same catalog and authorization interface even though it needs application state rather than a remote script and cannot be disabled by target allowlists.

An action request carries the caller channel, action ID, target server or group, and validated parameter values. It produces text and explicit per-server outcomes, including success, failure, skipped, cancelled and not started; group responses include a summary. Keep an audit interface at the shared boundary with an explicit fake implementation initially; it does not persist records.

The app composes the action service, workspace, session state, credential and trust services, remote runners and UI. The MCP adapter exposes the catalog and delegates requests to the same service; it must not bypass policy. Marshal access to UI-owned state and prompts to the UI thread, and do not hold workspace locks while waiting for approval or remote work.

### 5.3 Parameters and execution

- Support a small initial parameter set, proposed as string, integer, number and Boolean, with names, descriptions, required/optional state, literal defaults and simple validation. Generate the same input contract for the app and MCP JSON Schema. Explicitly report unsupported parameter types or metadata rather than guessing.
- Use PowerShell's parser to inspect supported declarations and help without executing the script. Import only metadata that can be determined statically; do not evaluate default expressions or invoke dynamic parameters to populate the editor. Users edit the resulting separate definitions. Rediscovery merges changes: preserve configured parameters, add newly discovered ones and ask before removing any. Report unsupported metadata and conflicts without silently discarding user configuration.
- Pass PowerShell parameters through the existing named-parameter mechanism when using remoting. SSH requires a separate noninteractive execution path: define a fixed, tested argument/data protocol that keeps user inputs as data rather than interpolating them into shell source. Validate values before execution and reject unsupported combinations. Do not send secrets as command-line arguments or log them.
- Resolve the configured server identity, credentials and protocol settings at invocation time. Reuse existing SSH host-key verification and credential handling, including file-level trust precedence; reject an unknown or changed key until the existing approval workflow completes. Do not silently relax WSMan certificate validation or fall back to another identity. When an agent action needs an unsaved credential or SSH host-key approval, show the existing prompt in YACMan; cancellation or rejection stops the affected action and is reported to the agent. Do not request passwords through MCP form elicitation. Prompt concurrency and lifecycle remain to be designed.
- Establish a compatible transport before starting the action; do not retry once execution may have begun. For now, PowerShell-specific tools reject SSH entries, and other tools detect the OS only when their implementation needs it. File tools use PowerShell remoting for RDP entries and SFTP for SSH entries without OS detection. Configuring SSH for scripting on an RDP entry is a possible future enhancement, not an implicit fallback.
- Set bounded concurrency, execution time and output limits; report truncation and per-server failures. Cancellation is best effort, may not terminate a remote process, and never implies rollback. Do not automatically retry uncertain state-changing operations.

### 5.4 Policy, approval and tree discovery

Use a whole-section MCP access policy resolved using `ConnectionWorkspace.ResolveSection`, with an explicit default of not MCP-visible and no allowed action tools. A file, group or server policy contains its MCP-visible setting and the complete allowed-tool list; the nearest group or server override replaces the inherited section as a whole. The tree-discovery tool is always exposed independently of the action allowlists, and reports MCP-visible items regardless of available actions. Existing manually initiated operations must retain their current behavior unless intentionally migrated and tested.

MCP tool-call approval is configured globally in Settings > Options > MCP, separately from availability and target permissions. Changes are saved on OK and discarded on Cancel. There are no per-tool or per-file/group/server approval overrides. Approval never grants access to a tool or target that is not otherwise allowed; the MCP client may also apply its own approval rules. The modes are:

| Mode | YACMan manual approval requirement |
| --- | --- |
| **Approve every call** (default) | Every tool call, including connection-tree discovery. |
| **Approve changes** | Every tool not explicitly marked read-only by its MCP hint; a missing or uncertain hint requires approval. |
| **Approve commands and scripts** | Only `run_command` currently requires approval; future script tools must be explicitly added to this mode. Other enabled tools do not require approval, even if they change data. |
| **No approval** | YACMan requests no manual approval for tool calls. |

Connection-tree discovery, file listing and reading, and event-log listing and reading are read-only; `edit_file`, `copy_file_from_server`, `copy_file_to_server` and `run_command` are not. **Approve changes** requires approval for all four; **Approve commands and scripts** requires approval for `run_command` but not file editing, copying or other unlisted tools. Read-only calls can still disclose sensitive data. MCP `openWorldHint` describes interaction with an external system, not arbitrary command execution, and must not be used as its proxy.

AI-guided approval is deferred. A future design may use a configured LLM provider or a local model; no integration approach has been selected. Any such design must consider privacy, model errors, untrusted inputs and manual-approval fallback.

For a group invocation, expand the current tree recursively, including temporary entries; resolve action availability and permission per server. Exclude denied or incompatible entries and report them separately. Freeze the permitted target identities, action definition including script content, input and approval requirements before requesting a single approval if any permitted target requires it; show the action, inputs and permitted targets and execute the captured definition. If configuration or group membership changes while approval is pending, revalidate immediately before execution and reject or request a new approval rather than expanding or changing the approved operation. A declined, cancelled, failed or unavailable elicitation must not execute any part of a group request requiring approval. Handle the all-skipped case without asking for approval.

The connection-tree discovery tool is always available and does not depend on its own permission, avoiding circular discovery rules. Show MCP-visible files, groups and servers, including empty files and groups, regardless of available action tools. Include the names and IDs of hidden ancestors needed to locate visible descendants, but do not expose hidden siblings or descendants. Include connection state and active session types, without credentials. Recheck visibility and action permissions on invocation; discovery is not a grant.

### 5.5 Local MCP integration and client compatibility

The PowerShell event-log and file tools share `McpPowerShellRunner`: check MCP visibility and the tool allowlist for one server, apply the global approval policy to the exact target and inputs, then resolve credentials with the app's existing handling and run the script. Paginated scripts receive a `$Limit` parameter, and the runner reports when more results are available. Calls are limited to two minutes, except file copies, which have a five-minute timeout. The timeout includes any credential prompt and waiting for a connection.

MCP tools, list sessions and logoff run scripts through `PowerShellCommandService` in `YACMan.PowerShell`, which has no UI. It keeps a connection pool: up to three commands run in parallel per server, further ones wait, and idle connections close after five minutes. Connections are reused only for the same endpoint and credentials; arbitrary `run_command` scripts instead use a fresh connection that is discarded afterward. Each script runs in a local scope, and a started script is never retried. Running commands do not block moving a server, closing its file or exiting; exit cancels them. Interactive PowerShell consoles keep their own connections and share only `PowerShellConnection`.

The event log tools target one server per call. `list_event_logs` searches log names, omitting empty logs by default. `read_event_log` takes a log name with an optional XPath filter, or a structured XML query, and returns at most `maxEvents` (default 100, maximum 1000) with messages cut at 4000 characters. Time filtering is part of the XPath or XML query.

The `list_files` and `read_file` tools each require their own allowlist permission and follow the global approval policy. They operate on one server and accept literal remote paths. Directory listings may recurse without following directory symbolic links. An entry offset supports subsequent pages, although directory changes or ordering changes between calls can affect results. File reads use 1-based line ranges (`startLine` and `maxLines`); each returned line has its complete text and exact `LineEnding` (`\r\n`, `\r`, `\n` or empty at EOF). Each call returns at most 500 entries or lines (default 100) and reports when more exist. Reads fail rather than truncate when returned text and line endings exceed 1,048,576 characters or scanning exceeds 8,388,608 characters; request a smaller range where possible. File reads expect UTF-8 text and also recognize Unicode BOMs. RDP entries use PowerShell remoting and allow concurrent writers and deletion when opening files; an exclusive lock or denied access still prevents reading, and changing files may yield inconsistent content. SSH entries use SFTP, with no Python or OS detection required; file sharing and locks are governed by the SFTP server and remote filesystem. If SFTP is unavailable or not permitted, the operation fails without falling back to SCP or shell commands. SFTP directory scans are limited to 100,000 entries. File ranges are streamed but reaching a later line still requires reading the preceding text.

The `edit_file` tool requires its own permission and replaces exactly one ordinal match; missing or multiple matches fail without writing. Inputs are limited to 16,384 characters each and the file and edited result to 1 MiB. UTF-8 with or without BOM and UTF-16/UTF-32 with a BOM are supported; encoding, BOM and unchanged line endings are preserved. When approval is required, it shows the exact old and new text. The tool rechecks permission and target and detects changes before writing, but cannot eliminate every concurrent-update race. PowerShell rejects reparse-point targets and stages and replaces the file; an interrupted operation can leave a remote staging file. SSH follows the SFTP server's symbolic-link behavior and writes the original file in place to preserve its existing metadata where supported. SSH interruption or failure after writing starts can leave a partially changed file. PowerShell commit failure can have an uncertain outcome. Edits are not automatically retried.

The `copy_file_from_server` and `copy_file_to_server` tools have separate allowlist permissions and follow the global approval policy. Local paths are absolute paths on the computer running YACMan, not necessarily the MCP client's computer. When approval is required, it shows the source and exact destination; replacement is also permitted in modes that do not require approval. Transfers stage data in the destination directory before replacing the destination. RDP uses bounded binary chunks through the pooled PowerShell service; SSH streams through SFTP, and uploads require the server's POSIX rename extension. A server or filesystem that cannot replace the destination fails rather than deleting the old file first. Cancellation or connection failure can leave a remote staging file; a failure during commit can leave the destination's outcome uncertain. Copying a changing file is not a consistent snapshot. Transfers have a five-minute timeout and return the destination path and byte count.

`run_command` requires its own allowlist permission and operates on one server. RDP entries use PowerShell remoting in a fresh runspace; SSH entries use the remote SSH shell. Approval, when required, shows the server, endpoint, transport and exact command; it is also bound to the file and server IDs and complete connection target even though those details are not displayed. PowerShell output and error records are formatted as text, each limited to 1,048,576 characters; exceeding the limit fails the call and the command may already have changed the server. `PowerShellHadErrors` indicates error records, not native exit status; `LastNativeExitCode` is the last native process exit code, if available, and does not establish that the whole script succeeded. SSH returns stdout, stderr, and the server-reported exit status or signal. Commands are noninteractive and have a two-minute timeout, including credential prompts and connection waits. Cancellation, timeout or output-limit failures do not imply rollback or guarantee that a remote process stopped; started commands are not retried.

SSH commands and SFTP file operations use a separate UI-independent `SshCommandService`: at most three operations per endpoint run concurrently, further calls wait, and each operation opens a fresh connection rather than sharing interactive sessions. It reuses the configured credentials and host-key policy; unknown or changed host keys require approval in YACMan. An approved host key permits a new connection attempt only before the operation has started. Shutdown cancels outstanding operations; remote termination is best effort. SSH tool calls have the same two-minute operation timeout as PowerShell tools, except for file copies. For SSH commands, captured stdout and stderr are each limited to 1 MiB, but SSH.NET's internal buffers do not have a configurable hard memory limit.

YACMan hosts an MCP Streamable HTTP endpoint backed by its running workspace; there is no companion process. MCP is disabled by default and YACMan must not open an HTTP listener before the user explicitly enables it. It listens only on loopback initially and stops when disabled or YACMan exits. Do not expose a remote listener in the initial version. Support for remote access is a separate future design requiring appropriate network security and authentication.

When first enabled, select an available local port automatically and persist the selected port for subsequent use, so the endpoint stays stable. Show the port and copyable endpoint in the MCP tab of Settings > Options together with the authentication controls. Enabling or disabling MCP takes effect and is saved immediately without closing Options; cancelling the dialog does not undo it. The port can be changed while the server is stopped; it is saved on enabling the server or on OK. Provide a **Select free port** button beside the port. If startup failed while MCP remains enabled, allow selecting a different port and retrying the start. If the saved port is in use, show an error and direct the user to settings to change it; do not silently select a different endpoint. This also applies when another YACMan instance already uses the saved port: a later instance reports the conflict and the user may select another port. Never silently connect a client to a different workspace. Selecting a free port does not guarantee it remains free until binding, so report any subsequent bind failure.

Authenticate every MCP HTTP request, including requests belonging to existing sessions, with an access token obtained through a minimal OAuth authorization-code flow served by YACMan itself. Clients are public and use the fixed client ID `yacman`; there is no client registration, secret, password or scope. Require PKCE with `S256`, and accept only `http://127.0.0.1` redirect addresses with a port of 1024 or higher. The browser shows a waiting page with a verification code, and the user authenticates the request by allowing it in YACMan (deny is the default). Authorization codes are single use and expire after one minute; pending requests expire after five minutes; access tokens are random opaque values valid for eight hours, with no refresh tokens. Keep everything in memory, so stopping the server or exiting YACMan requires approval again without client reconfiguration. A `401` response points to protected-resource metadata, which leads to authorization-server metadata. The endpoints use loopback HTTP, although the MCP authorization specification requires HTTPS for authorization-server endpoints; compatibility with the target clients must be verified. Remote access requires separate design.

Bind only to explicit loopback addresses, validate Host against the configured loopback address and port, reject unexpected Origin headers, reject requests that a browser marks with `Sec-Fetch-Site` as `cross-site` or `same-site`, and initially allow no browser origins. Native clients that omit Origin still need authentication; Origin is not a client identity. Do not rely on permissive CORS or automatically sent cookies. Apply tool policy and approval after authentication. A token cannot protect against a malicious process that obtains it from the same user account.

Use the maintained .NET MCP SDK package `ModelContextProtocol.AspNetCore` 2.5.0 and host Streamable HTTP in-process in the running WinForms app. The endpoint is `/mcp`; application settings persist enablement and the selected port, while access tokens exist only in memory and expire when the host stops. The initial host validates the numeric loopback Host and port, rejects requests containing Origin, and requires bearer authentication on every `/mcp` request. Request approvals with Multi Round-Trip Requests (MRTR): the tool returns an input request and the client repeats the call with the user's answer. Use the SDK's hybrid session mode (`StatefulForInitializeClients`), so `2026-07-28` clients are served statelessly while initialize-handshake clients still get a session, through which the SDK bridges the same request to legacy elicitation. Approval answers are supplied by the client; before adding state-changing tools, bind each approval to the exact targets and inputs. The connection-tree, event log and file tools are available. Make tool schemas and catalog changes visible to clients, while enforcing authorization again on every call. Include a stable target identity rather than relying on potentially duplicated names, and never expose passwords or saved ciphertext.

Assume clients support MCP form elicitation; do not perform client compatibility verification as part of this work. Elicitation returns accept, decline or cancel, and its form mode must not collect passwords or other credentials. Follow negotiated capabilities and reject the action if approval is required but elicitation is unavailable, declined or cancelled, as agreed. See the [MCP specification](https://modelcontextprotocol.io/specification/2025-11-25/client/elicitation).

### 5.6 Storage, lifecycle and trust

Store custom scripts in a local per-user library under `%LOCALAPPDATA%\YACMan\Scripts`, with a directory per stable script ID. Each directory contains `script.ps1` or `script.sh` and a separate `definition.json` for its name, description, parameters, MCP hints and app/agent enablement. Script bodies are not embedded in existing connection JSON. Built-in definitions ship with YACMan and cannot be changed or removed; store their configurable settings separately. File, group and server allowlists refer to stable tool IDs rather than copying script bodies. Sharing definitions in connection files remains a future design question.

Users manage scripts through YACMan. Do not advertise external editing or add file watching, external change detection or other special handling for edits made outside the app. For an approved invocation, execute the script content captured as part of the action request, rather than reopening the file after approval.

Existing files should gain no agent access by default; version any new settings sections and preserve existing save/discard behavior. Missing actions or newer formats must be surfaced rather than silently granting access.

MCP visibility and tool permissions in opened connection files are trusted; there is no separate local file-trust gate. The global MCP enablement, client authorization and approval mode still apply. Permission changes while an action awaits approval must invalidate or recheck the request. Custom script definitions and their sharing are deferred.

### 5.7 Proposed implementation phases

1. **MCP host foundation (implemented):** persist explicit enablement and port; run an in-process loopback Streamable HTTP host with OAuth-style client approval and settings controls in the Options dialog's MCP tab. MCP-specific application UI and service types live under `src/YACMan.App/Mcp`.
2. **File/group/server access policy (implemented foundation):** persist and edit whole-section MCP visibility and action-tool allowlists on files, groups and entries. Existing built-in action tools can be selected; no per-file/group/server approval settings are added.
3. **Core and policy:** add definitions, static parameter discovery, schema validation, target expansion, global approval modes and per-target results.
4. **Remote execution:** extend plans and build noninteractive runners for PowerShell remoting and SSH, reusing credential and host-trust paths, with bounded output, cancellation and no automatic retry after execution starts.
5. **Application and MCP integration:** add definition editing, enablement and effective-policy visibility, group execution/results, tree filtering, elicitation and the fake audit hook. Preserve existing context-menu behavior.
6. **Initial working flows:** provide a small set of built-ins, including tree discovery and a remote read, plus custom scripts and state-changing action support. Handle disconnected servers, nested groups, skipped targets and mixed results.

Defer screenshot providers and their feasibility work until after core MCP functionality is working. Persistent audit logging and custom script sharing also remain future work.

## 6. Details to resolve during implementation

Proceed with the initial implementation using the agreed behavior above. Resolve implementation details as they arise; do not hold up the work for decisions that can be made safely in the implementation. Surface consequential product changes or blockers for discussion.

- Verify that target clients accept the preconfigured client ID and loopback HTTP authorization. Assume clients support elicitation; do not require client verification of it.
- Determine transport settings, target OS/interpreter compatibility and concurrent credential or host-trust prompt handling.
- Select a small initial set of built-ins, finite limits and supported parameter metadata. Defer additional tools and screenshot support.
