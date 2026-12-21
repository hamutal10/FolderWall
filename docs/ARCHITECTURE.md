# Architecture

FolderWall uses a WPF desktop interface, a .NET core library and a Windows PowerShell NetSecurity backend.

## Scan and rule lifecycle

ExecutableScanner recursively finds .exe, .com and .scr files in the selected folder. It records access errors, skips reparse points and reports progress. RuleCatalog creates two expected rules per absolute executable path, using deterministic names derived from the root and file path.

ProtectionService compares expected rules with the current firewall state. It creates missing rules, repairs invalid rules and removes obsolete rules within the app's group. RuleVerifier checks direction, action, program path, profile, protocol and enabled state, plus firewall service and profile status.

PowerShellFirewallBackend communicates with the embedded FirewallBackend.ps1 through temporary JSON requests and structured progress and result events. The app requests UAC elevation when a privileged operation is needed.

## Monitoring and storage

FolderMonitor uses FileSystemWatcher with debouncing. Periodic full scans provide an additional check. Monitoring runs while the app is running. Existing firewall rules persist after it exits.

Settings, logs and the extracted backend live under %LOCALAPPDATA%\FolderWall, or under data next to the executable when portable.flag is present. The FolderWall_DATA_DIR environment variable can override the data location.

AutoStartService manages an optional elevated logon task named FolderWall-AutoStart. Firewall rules are in the FolderWall group.

## Verification

Unit tests cover rule generation, reconciliation, verification, scanning, monitoring, settings and logs. Integration tests exercise actual Windows firewall operations in an elevated test environment. The screenshot command captures the real WPF window and exits without enabling network blocking.
