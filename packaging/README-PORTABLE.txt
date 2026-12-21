FolderWall 1.0.3 - PORTABLE WINDOWS X64

Extract every file into a private, writable folder and open FolderWall.exe.
The .NET runtime is included. Requires Windows 10/11 x64 and Windows Firewall.

Click CHOOSE FOLDER to select a program's folder, then review the scan.
Click ENABLE NETWORK BLOCK and approve the administrator prompt.
Blocking covers inbound and outbound traffic, including the local network.
Avoid system folders and drive roots.
Click DISABLE NETWORK BLOCK to remove the app's rules before deleting the app.
Rules remain active after closing the window or exiting the app.

New files may connect before a blocking rule is applied. External programs,
interpreters and services are outside the selected folder's scope.
Automatic monitoring requires the app to remain running with elevated privileges.
The app does not disable Windows Firewall or antivirus.

portable.flag enables portable storage. Settings, logs and the extracted backend
are stored under data next to the executable. Keep this location private,
particularly if you enable elevated startup with Windows.

The executable is unsigned. Compare Get-FileHash .\FolderWall.exe with
SHA256SUMS.txt. See the repository for source code and the GNU GPL v3.0.
https://github.com/hamutal10/FolderWall
