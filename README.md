# YACMan

**Yet Another Connection Manager** is a Windows application for keeping remote connections organized in one place. It brings RDP, SSH, PowerShell remoting, and Windows LAPS together in a simple, tree-based workspace for system administrators. If you use RDCMan, you'll feel right at home with the familiar server tree and session view.

YACMan is in early development. Some features still need end-to-end testing; see the [detailed guide](docs/usage-and-development.md) for known limitations.

## Screenshots

![YACMan workspace, Windows view](docs/screenshots/main_win.png)

![YACMan workspace, Linux view](docs/screenshots/main_lx.png)

## What can it do?

- **Work with remote servers:** open RDP desktops and SSH terminals, and switch between connected servers in the tree.
- **Run PowerShell remotely:** open separate PowerShell sessions for Windows servers, or list and log off RDP sessions.
- **Keep connections organized:** use files and groups, with shared settings and credentials inherited by the servers beneath them.
- **Use Windows LAPS:** retrieve a server's local administrator password when connecting, without saving that password.
- **Bring existing connections:** preview and import RDCMan connection files. Passwords are not imported.
- **Choose how to handle credentials:** use shared profiles, save passwords protected by Windows, or enter them when needed.

## Get started

YACMan is for **64-bit Windows**. It targets Windows 10 1809 and Windows Server 2019 or newer. Windows LAPS additionally requires a domain-joined computer, the Windows LAPS PowerShell module, and permission to retrieve the password.

1. Visit [GitHub Releases](https://github.com/jurepurgar/YACMan/releases) and download a release when available.
2. Choose the **MSI** to install YACMan, or download **YACMan.exe** to run it without an installer. The executable includes .NET, so a separate .NET runtime installation is not needed.
3. Open YACMan and use **File** to create a connection file. Right-click it to add a group, then right-click the group to add a server. Alternatively, use **File > Import RDCMan file**.
4. Configure the server and credentials, save the file, and double-click the server to connect.

## How it works

- **RDP:** YACMan hosts the Remote Desktop client built into Windows. Available features depend on the Windows client, server, and policy.
- **SSH:** [SSH.NET](https://github.com/sshnet/SSH.NET) provides the connection, with password or private-key-file authentication. YACMan asks you to verify unfamiliar or changed host keys; check the fingerprint before accepting it.
- **PowerShell:** The [PowerShell SDK](https://github.com/PowerShell/PowerShell) connects to configured Windows remoting endpoints. Its interactive sessions are not full terminal sessions; native interactive console apps and PSReadLine are not yet supported.
- **Credentials:** Saved passwords, SSH key passphrases, and gateway tokens are protected using Windows DPAPI for the current Windows user. They may need to be entered again on another account or computer. You can instead choose to enter a secret when needed; it is cached only for the application session. SSH private keys remain in their files. LAPS passwords are retrieved as needed and are not saved or cached by YACMan. Connection details and usernames are not encrypted as a whole, so protect your connection files and Windows account as well.

## Acknowledgements

YACMan would not be here without this amazing software and the people behind it:

- [Microsoft .NET](https://dotnet.microsoft.com/), the [Windows Remote Desktop client](https://learn.microsoft.com/windows-server/remote/remote-desktop-services/clients/remote-desktop-clients), and [PowerShell](https://github.com/PowerShell/PowerShell).
- [SSH.NET](https://github.com/sshnet/SSH.NET) for SSH connections.
- [XTerm.NET](https://www.nuget.org/packages/XTerm.NET) and [SkiaSharp](https://github.com/mono/SkiaSharp) for terminal emulation and rendering.
- [WiX Toolset](https://wixtoolset.org/) for building the MSI installer.

## More information

- [Usage, limitations, and building from source](docs/usage-and-development.md)
- [Design and development notes](docs/design.md)
- [Report an issue or suggest an improvement](https://github.com/jurepurgar/YACMan/issues)

YACMan is available under the [MIT License](LICENSE). It is not affiliated with or endorsed by Microsoft.
