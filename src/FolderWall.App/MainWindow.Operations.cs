using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using FolderWall.Core.Models;
using FolderWall.Core.Services;
using Forms = System.Windows.Forms;

namespace FolderWall.App;

public partial class MainWindow
{
    private async Task InitialScanAndStateAsync()
    {
        await _operationGate.WaitAsync();
        try
        {
            SetBusy(true, "Initial folder scan…");
            _logger.Info("Initial protected folder scan.");
            var scanProgress = new Progress<ScanProgress>(UpdateScanProgress);
            ScanResult scan;
            try
            {
                scan = await _scanner.ScanAsync(_settings.ProtectedFolder, scanProgress);
            }
            catch (Exception ex)
            {
                _logger.Error($"Initial scan failed: {ex.Message}");
                _lastScan = null;
                _lastReport = null;
                RebuildRows();
                UpdateUiState();
                ShowNotification($"Initial scan failed: {ex.Message}", NotificationKind.Error);
                return;
            }

            _lastScan = scan;
            LogScanSummary(scan);

            if (!_isElevated)
            {
                _lastReport = null;
                _firewallErrorCount = 0;
                _logger.Info("Administrator privileges unavailable. Firewall status cannot be read. Scanning and folder selection remain available.");
                RebuildRows();
                UpdateUiState();
                if (_settings.ProtectionRequested)
                {
                    ShowNotification("Blocking is configured. Administrator privileges are required to verify it and resume automatic monitoring.", NotificationKind.Warning);
                }
                return;
            }

            var report = await _protection.VerifyAsync(scan, includeAllowConflicts: false);
            _lastReport = report;
            _firewallErrorCount = 0;
            if (report.ActiveRuleCount > 0 && !_settings.ProtectionRequested)
            {
                _settings.ProtectionRequested = true;
                TrySaveSettings();
            }

            LogVerificationSummary(report, includeConflicts: false);
            RebuildRows(report, scan);
            UpdateUiState();

            if (_settings.ProtectionRequested)
            {
                if (scan.Executables.Count == 0)
                {
                    _logger.Warning("No executables found in the folder. No blocking applied.");
                    ShowNotification("No .exe, .com or .scr files found in the selected folder.", NotificationKind.Warning);
                    return;
                }

                _logger.Info("Protection requested. Automatically repairing or updating rules at startup.");
                await ApplyProtectionToScanAsync(scan, [], "Automatic repair at startup", isAuto: true);
            }
        }
        catch (Exception ex)
        {
            _firewallErrorCount++;
            _logger.Error($"Status initialization failed: {ex.Message}");
            ShowNotification($"Initial verification error: {ex.Message}", NotificationKind.Error);
            UpdateUiState();
        }
        finally
        {
            SetBusy(false);
            _operationGate.Release();
        }
    }

    private async Task ScanOnlyAsync(bool userInitiated)
    {
        if (!await WaitForGateAsync())
        {
            return;
        }

        try
        {
            SetBusy(true, "Scanning folder and subfolders…");
            if (userInitiated)
            {
                _logger.Info("SCAN FOLDER: starting scan requested by user.");
            }

            var scanProgress = new Progress<ScanProgress>(UpdateScanProgress);
            ScanResult scan;
            try
            {
                scan = await _scanner.ScanAsync(_settings.ProtectedFolder, scanProgress);
            }
            catch (Exception ex)
            {
                _logger.Error($"Scan failed: {ex.Message}");
                ShowNotification($"Scan failed: {ex.Message}", NotificationKind.Error);
                return;
            }

            _lastScan = scan;
            LogScanSummary(scan);

            if (!_isElevated)
            {
                _lastReport = null;
                _firewallErrorCount = 0;
                RebuildRows();
                UpdateUiState();

                if (userInitiated)
                {
                    var message = $"Scan complete: {scan.Executables.Count} executables found in {scan.Duration.TotalSeconds:F1} seconds.";
                    if (scan.ErrorCount > 0)
                    {
                        message += $" {scan.ErrorCount} scan errors. Coverage may be incomplete.";
                    }
                    ShowNotification(message + (_settings.ProtectionRequested ? " Administrator privileges are required to verify and update the firewall." : " Firewall status not verified. Administrator privileges required."), scan.ErrorCount > 0 || _settings.ProtectionRequested ? NotificationKind.Warning : NotificationKind.Info);
                }
                return;
            }

            try
            {
                var report = await _protection.VerifyAsync(scan, includeAllowConflicts: userInitiated);
                _lastReport = report;
                _firewallErrorCount = 0;
                if (report.ActiveRuleCount > 0 && !_settings.ProtectionRequested)
                {
                    _settings.ProtectionRequested = true;
                    TrySaveSettings();
                }

                LogVerificationSummary(report, includeConflicts: userInitiated);
                RebuildRows(report, scan);
                UpdateUiState();

                if (userInitiated)
                {
                    if (report.IsFullyProtected && scan.ErrorCount == 0)
                    {
                        ShowNotification($"Scan and verification complete: {scan.Executables.Count} executables, {report.ActiveRuleCount} compliant rules. Protection active.", NotificationKind.Success);
                    }
                    else if (report.ActiveRuleCount > 0)
                    {
                        ShowNotification($"Scan complete. Protection is not fully compliant: {report.MissingRuleCount} missing rules, {report.InvalidRuleCount} invalid, {report.ExtraAppRuleCount} unexpected rules in the group. Use UPDATE PROTECTION or VERIFY FIREWALL RULES.", NotificationKind.Warning);
                    }
                    else
                    {
                        ShowNotification($"Scan complete: {scan.Executables.Count} executables found. Blocking is inactive.", scan.ErrorCount > 0 ? NotificationKind.Warning : NotificationKind.Info);
                    }
                }
            }
            catch (Exception ex)
            {
                _firewallErrorCount++;
                _logger.Error($"Post-scan rule verification failed: {ex.Message}");
                ShowNotification($"Scan complete, but firewall verification failed: {ex.Message}", NotificationKind.Error);
                RebuildRows();
                UpdateUiState();
            }
        }
        finally
        {
            SetBusy(false);
            _operationGate.Release();
        }
    }

    private async Task ActivateOrUpdateCoreAsync(string context, bool isUpdate)
    {
        if (!await WaitForGateAsync())
        {
            return;
        }

        try
        {
            SetBusy(true, isUpdate ? "Scanning and updating protection…" : "Scanning and enabling network blocking…");
            _logger.Info($"{context}: starting operation.");

            var previousPaths = new HashSet<string>(
                _lastScan?.Executables.Select(e => e.FullPath) ?? [],
                StringComparer.OrdinalIgnoreCase);
            var hadPreviousScan = _lastScan is not null;

            var scanProgress = new Progress<ScanProgress>(UpdateScanProgress);
            ScanResult scan;
            try
            {
                scan = await _scanner.ScanAsync(_settings.ProtectedFolder, scanProgress);
            }
            catch (Exception ex)
            {
                _firewallErrorCount++;
                _logger.Error($"{context}: scan failed: {ex.Message}");
                ShowNotification($"Operation failed: unable to scan folder. {ex.Message}", NotificationKind.Error);
                return;
            }

            var newExecutables = hadPreviousScan
                ? scan.Executables.Where(e => !previousPaths.Contains(e.FullPath)).ToList()
                : [];
            _lastScan = scan;
            LogScanSummary(scan);

            if (scan.Executables.Count == 0)
            {
                _logger.Warning($"{context}: no .exe, .com or .scr files found. No rules created.");
                ShowNotification("No .exe, .com or .scr files found. Blocking was not enabled.", NotificationKind.Warning);
                if (_isElevated && _lastReport is not null)
                {
                    var report = await _protection.VerifyAsync(scan, includeAllowConflicts: false);
                    _lastReport = report;
                    RebuildRows(report, scan);
                    UpdateUiState();
                }
                return;
            }

            await ApplyProtectionToScanAsync(scan, newExecutables, context, isAuto: false);
        }
        catch (Exception ex)
        {
            _firewallErrorCount++;
            _logger.Error($"{context}: unexpected error: {ex.Message}");
            ShowNotification($"Operation failed: {ex.Message}", NotificationKind.Error);
            UpdateUiState();
        }
        finally
        {
            SetBusy(false);
            _operationGate.Release();
        }
    }

    private async Task ApplyProtectionToScanAsync(
        ScanResult scan,
        IReadOnlyList<ExecutableEntry> newExecutables,
        string context,
        bool isAuto)
    {
        SetBusy(true, "Updating Windows Defender Firewall rules…");
        var backendProgress = new Progress<BackendProgress>(UpdateBackendProgress);
        ProtectionUpdateResult result;
        try
        {
            result = await _protection.ActivateOrUpdateAsync(scan, backendProgress);
        }
        catch (Exception ex)
        {
            _firewallErrorCount++;
            _logger.Error($"{context}: rule application failed: {ex.Message}");
            ShowNotification($"Failed to update firewall rules: {ex.Message}", NotificationKind.Error);
            return;
        }

        _lastReport = result.Verification;
        _firewallErrorCount = result.ApplyResult.Errors.Count + result.SnapshotAfter.ReadErrors.Count;
        foreach (var error in result.ApplyResult.Errors)
        {
            _logger.Error($"Rule {error.Operation} '{error.Target}' failed: {error.Message}");
        }
        foreach (var readError in result.SnapshotAfter.ReadErrors)
        {
            _logger.Error($"Failed to read firewall rule: {readError}");
        }

        if (result.Verification.ActiveRuleCount > 0)
        {
            if (!_settings.ProtectionRequested)
            {
                _settings.ProtectionRequested = true;
            }
            TrySaveSettings();
        }

        LogPlanAndApplySummary(result, context);
        LogVerificationSummary(result.Verification, includeConflicts: true);
        RebuildRows(result.Verification, scan);
        UpdateUiState();

        var clean = result.Verification.IsFullyProtected && scan.ErrorCount == 0 && result.ApplyResult.Errors.Count == 0;
        var newNames = FormatNewExecutableNames(newExecutables);
        if (newExecutables.Count > 0)
        {
            if (clean)
            {
                var createdRules = result.ApplyResult.Created;
                var rulesText = createdRules > 0 ? $"{createdRules} new rules created" : "existing rules verified";
                var message = $"New executable detected: {newNames}. Protection updated automatically ({rulesText}).";
                _logger.Success(message);
                ShowNotification(message, NotificationKind.Success);
                NotifyTray(message, Forms.ToolTipIcon.Info);
            }
            else
            {
                var message = $"New executable detected: {newNames}. Automatic update incomplete. Check errors and use VERIFY FIREWALL RULES.";
                _logger.Warning(message);
                ShowNotification(message, NotificationKind.Warning);
                NotifyTray(message, Forms.ToolTipIcon.Warning);
            }
        }
        else if (!isAuto)
        {
            if (clean)
            {
                var message = result.Plan.IsEmpty
                    ? $"No changes needed: {result.Verification.ActiveRuleCount} rules are already compliant. Protection active for {CountFullyBlockedPrograms(result.Verification)} programs."
                    : $"Operation completed. Created {result.ApplyResult.Created}, updated {result.ApplyResult.Updated}, removed {result.ApplyResult.Removed} rules. Protection active: {result.Verification.ActiveRuleCount} compliant rules, {CountFullyBlockedPrograms(result.Verification)} programs blocked.";
                _logger.Success(message);
                ShowNotification(message, NotificationKind.Success);
            }
            else
            {
                var message = $"Operation completed with issues: {result.Verification.ActiveRuleCount} compliant rules out of {result.Verification.ExpectedRuleCount}; {result.Verification.MissingRuleCount} missing, {result.Verification.InvalidRuleCount} invalid, {result.Verification.ExtraAppRuleCount} estranee. Check the log.";
                _logger.Warning(message);
                ShowNotification(message, NotificationKind.Warning);
            }
        }
        else if (!clean)
        {
            var message = $"Automatic update. Protection is not fully compliant ({result.Verification.MissingRuleCount} missing, {result.Verification.InvalidRuleCount} invalid, {result.Verification.ExtraAppRuleCount} estranee, {scan.ErrorCount} scan errors).";
            _logger.Warning(message);
            ShowNotification(message, NotificationKind.Warning);
        }
    }

    private async Task VerifyCoreAsync()
    {
        if (!await WaitForGateAsync())
        {
            return;
        }

        try
        {
            SetBusy(true, "Scanning and verifying firewall rules…");
            _logger.Info("VERIFY FIREWALL RULES: starting.");
            var scanProgress = new Progress<ScanProgress>(UpdateScanProgress);
            ScanResult scan;
            try
            {
                scan = await _scanner.ScanAsync(_settings.ProtectedFolder, scanProgress);
            }
            catch (Exception ex)
            {
                _firewallErrorCount++;
                _logger.Error($"Verification. Scan failed: {ex.Message}");
                ShowNotification($"Verification failed. Folder scan failed. {ex.Message}", NotificationKind.Error);
                return;
            }

            _lastScan = scan;
            LogScanSummary(scan);

            if (scan.Executables.Count == 0)
            {
                ShowNotification("Verification: no executables found in the selected folder.", NotificationKind.Warning);
                _logger.Warning("Verification: no executables found.");
                return;
            }

            var report = await _protection.VerifyAsync(scan, includeAllowConflicts: true);
            _lastReport = report;
            _firewallErrorCount = 0;
            if (report.ActiveRuleCount > 0 && !_settings.ProtectionRequested)
            {
                _settings.ProtectionRequested = true;
                TrySaveSettings();
            }

            LogVerificationSummary(report, includeConflicts: true);
            RebuildRows(report, scan);
            UpdateUiState();

            if (report.IsFullyProtected && scan.ErrorCount == 0)
            {
                var message = $"Verification passed: {report.ActiveRuleCount} active compliant rules out of {report.ExpectedRuleCount}; {CountFullyBlockedPrograms(report)} programs blocked in both directions.";
                if (report.ConflictingAllowRuleCount > 0)
                {
                    message += $" Warning: {report.ConflictingAllowRuleCount} existing Allow rules for the same executables (explicit Block rules take precedence).";
                }
                _logger.Success(message);
                ShowNotification(message, report.ConflictingAllowRuleCount > 0 || scan.WarningCount > 0 ? NotificationKind.Info : NotificationKind.Success);
            }
            else
            {
                var message = $"Verification: {report.ActiveRuleCount} compliant rules out of {report.ExpectedRuleCount}. Missing: {report.MissingRuleCount}; invalid: {report.InvalidRuleCount}; unexpected rules in group: {report.ExtraAppRuleCount}; global issues: {report.GlobalIssues.Count}; scan errors: {scan.ErrorCount}.";
                _logger.Warning(message);
                ShowNotification(message + " See the log and table for details.", NotificationKind.Warning);
            }
        }
        catch (Exception ex)
        {
            _firewallErrorCount++;
            _logger.Error($"Firewall rule verification failed: {ex.Message}");
            ShowNotification($"Verification failed: {ex.Message}", NotificationKind.Error);
            UpdateUiState();
        }
        finally
        {
            SetBusy(false);
            _operationGate.Release();
        }
    }

    private async Task DeactivateCoreAsync()
    {
        if (!await WaitForGateAsync())
        {
            return;
        }

        try
        {
            SetBusy(true, "Removing application rules…");
            _logger.Info($"DISABLE NETWORK BLOCK: removing only rules in group {_protection.GroupName}.");
            var progress = new Progress<BackendProgress>(UpdateBackendProgress);
            RemoveGroupResult result;
            try
            {
                result = await _protection.DeactivateAsync(progress);
            }
            catch (Exception ex)
            {
                _firewallErrorCount++;
                _logger.Error($"Failed to remove rules: {ex.Message}");
                ShowNotification($"Failed to disable: {ex.Message}", NotificationKind.Error);
                return;
            }

            foreach (var error in result.Errors)
            {
                _logger.Error($"Removing rule '{error.Target}' failed: {error.Message}");
            }
            _firewallErrorCount = result.Errors.Count;
            _logger.Info($"Removal complete: {result.Removed} application rules removed, {result.Errors.Count} errors.");

            ScanResult? scan = _lastScan;
            if (_isElevated && scan is not null)
            {
                try
                {
                    var report = await _protection.VerifyAsync(scan, includeAllowConflicts: false);
                    _lastReport = report;
                    LogVerificationSummary(report, includeConflicts: false);
                }
                catch (Exception ex)
                {
                    _firewallErrorCount++;
                    _logger.Error($"Post-removal verification failed: {ex.Message}");
                }
            }

            if (result.Success && (_lastReport?.ActiveRuleCount ?? 0) == 0)
            {
                _settings.ProtectionRequested = false;
                TrySaveSettings();
                var message = $"Blocking disabled. Removed {result.Removed} rules created by the application. Other firewall rules are unchanged.";
                _logger.Success(message);
                ShowNotification(message, NotificationKind.Success);
            }
            else if (!result.Success || (_lastReport?.ActiveRuleCount ?? 0) > 0)
            {
                var message = $"Blocking was not fully disabled: {result.Removed} rules removed, {result.Errors.Count} errors. Some application rules may remain. Try again with DISABLE NETWORK BLOCK.";
                _logger.Warning(message);
                ShowNotification(message, NotificationKind.Warning);
            }

            RebuildRows(_lastReport, _lastScan);
            UpdateUiState();
        }
        catch (Exception ex)
        {
            _firewallErrorCount++;
            _logger.Error($"Failed to disable blocking: {ex.Message}");
            ShowNotification($"Failed to disable: {ex.Message}", NotificationKind.Error);
            UpdateUiState();
        }
        finally
        {
            SetBusy(false);
            _operationGate.Release();
        }
    }

    private async Task AutoRefreshAsync(string reason)
    {
        if (_isClosingForExit)
        {
            return;
        }

        var gateTaken = false;
        try
        {
            await _operationGate.WaitAsync();
            gateTaken = true;
            if (_isClosingForExit)
            {
                return;
            }

            var isPeriodic = reason.StartsWith("periodic scan", StringComparison.OrdinalIgnoreCase);
            SetBusy(true, isPeriodic ? "Periodic verification scan…" : "Automatic update from folder monitoring…");
            var previous = _lastScan;
            var previousPaths = new HashSet<string>(
                previous?.Executables.Select(e => e.FullPath) ?? [],
                StringComparer.OrdinalIgnoreCase);

            _logger.Info($"Automatic check started ({reason}).");
            var scanProgress = new Progress<ScanProgress>(UpdateScanProgress);
            ScanResult scan;
            try
            {
                scan = await _scanner.ScanAsync(_settings.ProtectedFolder, scanProgress);
            }
            catch (Exception ex)
            {
                _firewallErrorCount++;
                _logger.Error($"Automatic check. Scan failed: {ex.Message}");
                ShowNotification($"Automatic scan failed: {ex.Message}", NotificationKind.Error);
                return;
            }

            var newExecutables = previous is null
                ? []
                : scan.Executables.Where(e => !previousPaths.Contains(e.FullPath)).ToList();
            _lastScan = scan;
            LogScanSummary(scan);

            if (!_isElevated)
            {
                _lastReport = null;
                _firewallErrorCount = 0;
                RebuildRows();
                UpdateUiState();
                if (newExecutables.Count > 0)
                {
                    var message = $"New executable detected: {FormatNewExecutableNames(newExecutables)}. Administrator privileges are required to create rules.";
                    _logger.Warning(message);
                    ShowNotification(message, NotificationKind.Warning);
                    NotifyTray(message, Forms.ToolTipIcon.Warning);
                }
                return;
            }

            var shouldProtect = _settings.ProtectionRequested || (_lastReport?.ActiveRuleCount ?? 0) > 0;
            if (shouldProtect)
            {
                await ApplyProtectionToScanAsync(scan, newExecutables, $"Automatic update ({reason})", isAuto: true);
            }
            else
            {
                var report = await _protection.VerifyAsync(scan, includeAllowConflicts: false);
                _lastReport = report;
                _firewallErrorCount = 0;
                if (report.ActiveRuleCount > 0 && !_settings.ProtectionRequested)
                {
                    _settings.ProtectionRequested = true;
                    TrySaveSettings();
                }
                RebuildRows(report, scan);
                UpdateUiState();
                _logger.Info($"Automatic check complete: {scan.Executables.Count} executables, {report.ActiveRuleCount} active rules. Blocking not requested.");
                if (newExecutables.Count > 0)
                {
                    var message = $"New executable detected: {FormatNewExecutableNames(newExecutables)}. Blocking is inactive. Use ENABLE NETWORK BLOCK to protect it.";
                    _logger.Info(message);
                    ShowNotification(message, NotificationKind.Info);
                    NotifyTray(message, Forms.ToolTipIcon.Info);
                }
            }
        }
        catch (Exception ex)
        {
            _firewallErrorCount++;
            _logger.Error($"Automatic update failed: {ex.Message}");
            ShowNotification($"Automatic update failed: {ex.Message}", NotificationKind.Error);
            UpdateUiState();
        }
        finally
        {
            if (gateTaken)
            {
                SetBusy(false);
                _operationGate.Release();
            }
        }
    }

    private async Task HandleAutoStartToggleAsync(bool desired)
    {
        var previous = _settings.AutoStartRequested;
        if (desired == previous)
        {
            return;
        }

        _settings.AutoStartRequested = desired;
        TrySaveSettings();

        if (!_isElevated)
        {
            if (!EnsureElevated(desired ? "autostart-on" : "autostart-off"))
            {
                _settings.AutoStartRequested = previous;
                TrySaveSettings();
                SetAutoStartCheckbox(previous);
            }
            return;
        }

        await ApplyAutoStartAsync(desired, previous);
    }

    private async Task ApplyAutoStartAsync(bool desired, bool previousSetting)
    {
        if (!await WaitForGateAsync())
        {
            return;
        }

        try
        {
            SetBusy(true, desired ? "Enabling startup with Windows…" : "Disabling startup with Windows…");
            _logger.Info(desired ? "Requested startup with Windows." : "Requested disabling startup with Windows.");
            var result = desired
                ? await _autoStart.EnableAsync()
                : await _autoStart.DisableAsync();

            if (result.Success)
            {
                _settings.AutoStartRequested = desired;
                TrySaveSettings();
                var message = desired
                    ? "Startup enabled. On your next Windows login the application will start elevated with monitoring active."
                    : "Startup with Windows disabled.";
                _logger.Success(message);
                ShowNotification(message, NotificationKind.Success);
            }
            else
            {
                _settings.AutoStartRequested = previousSetting;
                TrySaveSettings();
                var message = $"Startup setting unchanged: {result.Message}";
                _logger.Error(message);
                ShowNotification(message, NotificationKind.Error);
            }
        }
        catch (Exception ex)
        {
            _settings.AutoStartRequested = previousSetting;
            TrySaveSettings();
            _logger.Error($"Startup configuration failed: {ex.Message}");
            ShowNotification($"Startup setting unchanged: {ex.Message}", NotificationKind.Error);
        }
        finally
        {
            SetAutoStartCheckbox(_settings.AutoStartRequested);
            SetBusy(false);
            _operationGate.Release();
        }
    }

    private async Task ExecutePendingActionAsync(string action)
    {
        _logger.Info($"Pending action after elevation: {action}");
        switch (action)
        {
            case "activate":
                await ActivateOrUpdateCoreAsync("ENABLE NETWORK BLOCK", isUpdate: false);
                break;
            case "update":
                await ActivateOrUpdateCoreAsync("UPDATE PROTECTION", isUpdate: true);
                break;
            case "deactivate":
                await DeactivateCoreAsync();
                break;
            case "verify":
                await VerifyCoreAsync();
                break;
            case "autostart-on":
                await ApplyAutoStartAsync(desired: true, previousSetting: false);
                break;
            case "autostart-off":
                await ApplyAutoStartAsync(desired: false, previousSetting: true);
                break;
            default:
                _logger.Warning($"Unrecognized action after elevation: {action}");
                break;
        }
    }

    private bool EnsureElevated(string pendingAction)
    {
        try
        {
            var executablePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                executablePath = Process.GetCurrentProcess().MainModule?.FileName;
            }
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                throw new InvalidOperationException("Unable to determine executable path.");
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"--pending-action {pendingAction}"
            };
            Process.Start(startInfo);
            _logger.Info($"Requesting administrator elevation for action '{pendingAction}'. The non-elevated instance is closing.");
            ExitForElevation();
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            _logger.Warning("Elevation cancelled by user. No operation performed.");
            ShowNotification("Operation cancelled. Administrator privileges are required to modify firewall rules.", NotificationKind.Warning);
            return false;
        }
        catch (Exception ex)
        {
            _logger.Error($"Unable to request elevation: {ex.Message}");
            ShowNotification($"Unable to request administrator privileges: {ex.Message}", NotificationKind.Error);
            return false;
        }
    }

    private void ExitForElevation()
    {
        _isClosingForExit = true;
        _periodicTimer.Stop();
        _monitor.Dispose();
        DisposeTrayIcon();
        Close();
        Application.Current.Shutdown();
    }

    private async Task<bool> WaitForGateAsync()
    {
        if (_isClosingForExit)
        {
            return false;
        }

        await _operationGate.WaitAsync();
        if (_isClosingForExit)
        {
            _operationGate.Release();
            return false;
        }
        return true;
    }
}
