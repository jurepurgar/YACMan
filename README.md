# YACMan

**Yet Another Connection Manager** is a Windows application for keeping remote connections organized in one place. It brings RDP, SSH, PowerShell remoting, and Windows LAPS together in a simple, tree-based workspace for system administrators. If you use RDCMan, you'll feel right at home with the familiar server tree and session view.

YACMan is actively being developed, and new features are being added.

<a href="https://apps.microsoft.com/detail/9MWCNW2H2JMF?hl=en-us&gl=US"><picture><source media="(prefers-color-scheme: dark)" srcset="https://get.microsoft.com/images/en-us%20dark.svg"><img src="https://get.microsoft.com/images/en-us%20light.svg" alt="Get it from Microsoft" height="44"></picture></a>

## Download and install

YACMan is a native **Windows x64 application**. Choose an option:

1. Install from the [Microsoft Store](https://apps.microsoft.com/detail/9MWCNW2H2JMF).
2. Install with Windows Package Manager: `winget install YACMan`.
3. Download the **MSI installer** or portable **YACMan.exe** from [GitHub Releases](https://github.com/jurepurgar/YACMan/releases).

## Screenshots

| Windows / RDP | Linux / SSH |
| --- | --- |
| <a href="docs/screenshots/main_win.png"><img src="docs/screenshots/main_win.png" alt="YACMan workspace, Windows view" width="480"></a> | <a href="docs/screenshots/main_lx.png"><img src="docs/screenshots/main_lx.png" alt="YACMan workspace, Linux view" width="480"></a> |

## What can it do?

- **Work with remote servers:** open RDP desktops and SSH terminals, and switch between connected servers in the tree.
- **Run PowerShell remotely:** open separate PowerShell sessions for Windows servers, or list and log off RDP sessions.
- **Keep connections organized:** use files and groups, with shared settings and credentials inherited by the servers beneath them.
- **Use Windows LAPS:** retrieve a server's local administrator password when connecting, without saving that password.
- **Bring existing connections:** preview and import RDCMan connection files. Passwords are not imported.
- **Choose how to handle credentials:** use shared profiles, save passwords protected by Windows, or enter them when needed.

## Get started

1. Install YACMan from the [Microsoft Store](https://apps.microsoft.com/detail/9MWCNW2H2JMF), run `winget install YACMan`, or download the MSI or portable executable from [GitHub Releases](https://github.com/jurepurgar/YACMan/releases).
2. Open YACMan and use **File** to create a connection file. Right-click it to add a group, then right-click the group to add a server. Alternatively, use **File > Import RDCMan file**.
3. Configure the server and credentials, save the file, and double-click the server to connect.

## How it works

- **RDP:** YACMan hosts the Remote Desktop client built into Windows. Available features depend on the Windows client, server, and policy.
- **SSH:** YACMan supports password or private-key-file authentication. It asks you to verify unfamiliar or changed host keys; check the fingerprint before accepting it.
- **PowerShell:** YACMan connects to configured Windows remoting endpoints. Interactive sessions are not full terminal sessions; native interactive console apps and PSReadLine are not yet supported.
- **Credentials:** Saved passwords, SSH key passphrases, and gateway tokens are protected using Windows DPAPI for the current Windows user. They may need to be entered again on another account or computer. You can instead choose to enter a secret when needed and it is cached only for the application session. SSH private keys remain in their files. LAPS passwords are retrieved as needed and are not saved or cached by YACMan. Connection details and usernames are not encrypted as a whole, so protect your connection files and Windows account as well.

## AI-assisted development

YACMan was built with AI assistance. The software architecture was created by a human, and all code was reviewed by a human.

## Acknowledgements

YACMan would not be here without this amazing software and the people behind it:

- [Microsoft .NET](https://dotnet.microsoft.com/).
- [PowerShell](https://github.com/PowerShell/PowerShell).
- [SSH.NET](https://github.com/sshnet/SSH.NET) for SSH connections.
- [XTerm.NET](https://www.nuget.org/packages/XTerm.NET) for terminal emulation.
- [SkiaSharp](https://github.com/mono/SkiaSharp) for terminal rendering.
- [WiX Toolset](https://wixtoolset.org/) for building the MSI installer.

## More information

- [User guide: installation and usage](docs/user-guide.md)
- [Development guide: building, packaging, and releases](docs/development.md)
- [Design notes](docs/design.md)
- [Report an issue or suggest an improvement](https://github.com/jurepurgar/YACMan/issues)

YACMan is available under the [MIT License](LICENSE). It is not affiliated with or endorsed by Microsoft.
