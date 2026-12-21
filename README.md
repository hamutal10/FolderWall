<img src="src/FolderWall.App/Assets/app-256.png" width="76" alt="FolderWall">

# FolderWall

Block inbound and outbound traffic for programs in a folder and its subfolders using Windows Firewall. The app and documentation are in English.

[Download for Windows x64](https://github.com/hamutal10/FolderWall/releases/download/v1.0.3/FolderWall-1.0.3-portable-win-x64.zip) · [Download for Windows ARM64](https://github.com/hamutal10/FolderWall/releases/download/v1.0.3/FolderWall-1.0.3-portable-win-arm64.zip) · [Architecture](docs/ARCHITECTURE.md) · [GNU GPL v3.0](LICENSE)

## Getting started

1. Extract the portable ZIP into a private, writable folder and open **FolderWall.exe**. The .NET runtime is included.
2. Click **Choose folder** and select a program's folder. Review the detected `.exe`, `.com` and `.scr` files, including those in subfolders.
3. Click **Enable network block** and approve the administrator prompt. FolderWall creates an inbound and an outbound blocking rule for each executable path.
4. Click **Disable network block** to restore connectivity or select another folder. Disable blocking before removing the app. Existing rules remain active when you close the window or exit.

**Blocking also affects your local network.** Avoid system folders and drive roots. Updates, synchronization and network features of selected programs may stop working.

## Screenshots

Screenshots are captured from the English Windows build. The initial screen lets you select a folder before scanning or applying rules.

![FolderWall initial screen](https://github.com/hamutal10/FolderWall/releases/download/v1.0.3/FolderWall-1.0.3-start.png)

![FolderWall after scanning a sample folder](https://github.com/hamutal10/FolderWall/releases/download/v1.0.3/FolderWall-1.0.3-scan.png)

## Features and scope

- Manages one selected folder at a time, including subfolders.
- Creates inbound and outbound Block rules in the dedicated `FolderWall` group.
- Monitors file changes while running and repeats scans periodically.
- Supports elevated startup with Windows, activity logs and log export.
- Skips symbolic links and junctions encountered during scanning.

A new executable may connect before its rule is applied. External programs, interpreters and services used by an application may still communicate. Verification checks firewall rules and service status without generating test traffic.

The x64 package requires Windows 10 or 11 x64. The ARM64 package targets Windows 11 on Arm, including Windows ARM virtual machines in Parallels. Both require Windows PowerShell with NetSecurity and an active Windows Firewall. The executable is unsigned. Compare `Get-FileHash .\FolderWall.exe` with the included `SHA256SUMS.txt`. Keep the portable folder private, especially when enabling elevated startup.

Choose the ZIP matching your Windows architecture. Both packages include their own .NET runtime. The ARM64 package is built and its startup is checked on a native Windows ARM64 runner. Actual firewall blocking on ARM64 still needs functional testing.

## Building and testing

With .NET SDK 8 (8.0.4xx) installed on Windows, run from the project root in PowerShell

```powershell
.\scripts\build.ps1
```

The script builds the WPF app, runs the unit tests and creates a portable ZIP in `dist`. Integration tests modify firewall rules temporarily and require an elevated Windows test environment.

GitHub Actions runs Windows build and unit checks on pushes and pull requests. A manually triggered run also builds, verifies and publishes the version declared in the app project.

## License

[GNU General Public License v3.0](LICENSE)
