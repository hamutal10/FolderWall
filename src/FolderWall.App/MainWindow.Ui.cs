using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using FolderWall.Core.Models;
using FolderWall.Core.Services;
using Forms = System.Windows.Forms;

namespace FolderWall.App;

public partial class MainWindow
{
    private enum NotificationKind
    {
        Info,
        Success,
        Warning,
        Error
    }

    private static readonly SolidColorBrush NeutralTextBrush = BrushFrom("#F1F5F9");
    private static readonly SolidColorBrush AccentTextBrush = BrushFrom("#86EFAC");
    private static readonly SolidColorBrush WarningTextBrush = BrushFrom("#FCD34D");
    private static readonly SolidColorBrush DangerTextBrush = BrushFrom("#FCA5A5");
    private static readonly SolidColorBrush InfoTextBrush = BrushFrom("#7DD3FC");
    private static readonly SolidColorBrush MutedBrush = BrushFrom("#64748B");

    private static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en-US");

    private static SolidColorBrush BrushFrom(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    private void MainWindow_LogEntryWritten(LogEntry entry)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action<LogEntry>(AppendLogEntry), entry);
            return;
        }
        AppendLogEntry(entry);
    }

    private void AppendLogEntry(LogEntry entry)
    {
        try
        {
            if (LogTextBox.Text.Length > 180_000)
            {
                LogTextBox.Text = LogTextBox.Text[^90_000..];
                LogTextBox.CaretIndex = LogTextBox.Text.Length;
            }
            LogTextBox.AppendText(AppLogger.FormatUi(entry) + Environment.NewLine);
            LogTextBox.ScrollToEnd();
        }
        catch
        {
            // Un error della console non deve interrompere l'operazione.
        }
    }

    private void ShowNotification(string message, NotificationKind kind)
    {
        var (background, border, foreground) = kind switch
        {
            NotificationKind.Success => ("#102E24", "#1E6B4C", "#A7F3D0"),
            NotificationKind.Warning => ("#332711", "#7A5514", "#FDE68A"),
            NotificationKind.Error => ("#351620", "#7F1D2C", "#FECACA"),
            _ => ("#102B45", "#1E5A7A", "#BAE6FD")
        };

        NotificationBanner.Background = BrushFrom(background);
        NotificationBanner.BorderBrush = BrushFrom(border);
        TxtNotification.Foreground = BrushFrom(foreground);
        TxtNotification.Text = message;
        NotificationBanner.Visibility = Visibility.Visible;
    }

    private void NotifyTray(string message, Forms.ToolTipIcon icon)
    {
        try
        {
            if (_trayIcon is not null && !IsVisible)
            {
                _trayIcon.ShowBalloonTip(5000, "FolderWall", message, icon);
            }
        }
        catch
        {
            // Notifica di sistema best-effort.
        }
    }

    private void SetAutoStartCheckbox(bool value)
    {
        _suppressAutoStartEvents = true;
        try
        {
            ChkAutoStart.IsChecked = value;
        }
        finally
        {
            _suppressAutoStartEvents = false;
        }
    }

    private bool TrySaveSettings()
    {
        try
        {
            _settingsStore.Save(_settings);
            return true;
        }
        catch (Exception ex)
        {
            _logger.Warning($"Settings could not be saved: {ex.Message}");
            return false;
        }
    }

    private void SetBusy(bool busy, string? progressText = null)
    {
        _isBusy = busy;
        if (busy)
        {
            BusyPanel.Visibility = Visibility.Visible;
            SetStatus(
                "OPERATION IN PROGRESS",
                progressText ?? "Refreshing protection status…",
                "#7DD3FC", "#102B45", "#1E5A7A");
            ProgressBar.IsIndeterminate = true;
            ProgressBar.Maximum = 1;
            ProgressBar.Value = 0;
            TxtProgress.Text = progressText ?? "Operation in progress…";
            TxtProgressCounter.Text = string.Empty;
        }
        else
        {
            BusyPanel.Visibility = Visibility.Collapsed;
            ProgressBar.IsIndeterminate = true;
            TxtProgress.Text = string.Empty;
            TxtProgressCounter.Text = string.Empty;
        }
        UpdateButtonStates();
    }

    private void UpdateScanProgress(ScanProgress progress)
    {
        if (!_isBusy)
        {
            return;
        }
        TxtProgress.Text = $"Scan: {progress.ItemsSeen.ToString("N0", EnglishCulture)} items scanned · {progress.ExecutablesFound} executables found";
        TxtProgressCounter.Text = string.Empty;
    }

    private void UpdateBackendProgress(BackendProgress progress)
    {
        if (!_isBusy)
        {
            return;
        }

        ProgressBar.IsIndeterminate = false;
        ProgressBar.Maximum = Math.Max(1, progress.Total);
        ProgressBar.Value = Math.Min(progress.Done, Math.Max(1, progress.Total));
        TxtProgressCounter.Text = $"{progress.Done} / {progress.Total}";
        if (progress.Total > 0 && progress.Done >= progress.Total)
        {
            ProgressBar.IsIndeterminate = true;
            TxtProgress.Text = progress.Phase.Equals("Remove", StringComparison.OrdinalIgnoreCase)
                ? "Removal complete. Refreshing firewall status…"
                : "Rules applied. Performing final firewall verification…";
            return;
        }
        TxtProgress.Text = progress.Phase.Equals("Remove", StringComparison.OrdinalIgnoreCase)
            ? "Removing application rules…"
            : progress.Operation switch
            {
                "Create" => "Creating new firewall rules…",
                "Update" => "Verifying and repairing existing rules…",
                "Remove" => "Removing obsolete rules…",
                _ => "Updating firewall rules…"
            };
    }

    private void UpdateUiState()
    {
        TxtFolder.Text = string.IsNullOrWhiteSpace(_settings.ProtectedFolder)
            ? "Choose a folder to protect" : _settings.ProtectedFolder;

        var exeCount = _lastScan?.Executables.Count ?? 0;
        TxtExecutables.Text = _lastScan is null ? "—" : exeCount.ToString("N0", EnglishCulture);
        TxtTableCount.Text = exeCount.ToString("N0", EnglishCulture);

        var report = _isElevated ? _lastReport : null;
        if (report is not null)
        {
            TxtRules.Text = report.ActiveRuleCount.ToString("N0", EnglishCulture);
            TxtRules.ToolTip = $"Compliant rules: {report.ActiveRuleCount} out of {report.ExpectedRuleCount} expected.";
            TxtRules.Foreground = report.ActiveRuleCount > 0 ? AccentTextBrush : NeutralTextBrush;

            var blocked = CountFullyBlockedPrograms(report);
            TxtBlocked.Text = blocked.ToString("N0", EnglishCulture);
            TxtBlocked.Foreground = blocked > 0 ? AccentTextBrush : NeutralTextBrush;
        }
        else
        {
            TxtRules.Text = "—";
            TxtRules.ToolTip = "Number of compliant firewall rules. Requires administrator privileges.";
            TxtRules.Foreground = NeutralTextBrush;
            TxtBlocked.Text = "—";
            TxtBlocked.Foreground = NeutralTextBrush;
        }

        var errors = ComputeErrorCount();
        TxtErrors.Text = _lastScan is null && report is null ? "—" : errors.ToString("N0", EnglishCulture);
        TxtErrors.Foreground = errors > 0 ? DangerTextBrush : NeutralTextBrush;
        TxtErrors.ToolTip = "Scan errors, firewall backend errors and missing or invalid rules when blocking is requested.";

        TxtLastScan.Text = _lastScan is null
            ? "—"
            : _lastScan.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        TxtAdminMode.Text = _isElevated
            ? "ADMINISTRATOR · elevated privileges"
            : "STANDARD USER · elevation on demand";
        TxtAdminMode.Foreground = _isElevated ? AccentTextBrush : WarningTextBrush;

        UpdateMonitorIndicator();
        UpdateStatusBadge();
        UpdateButtonStates();
    }

    private void UpdateMonitorIndicator()
    {
        var running = _monitor.IsRunning;
        MonitorDot.Fill = running ? AccentTextBrush : MutedBrush;
        TxtMonitorState.Text = running
            ? "Real-time monitoring active"
            : "Real-time monitoring inactive";
        TxtMonitorState.Foreground = running ? AccentTextBrush : MutedBrush;
    }

    private int ComputeErrorCount()
    {
        var errors = _lastScan?.ErrorCount ?? 0;
        errors += _firewallErrorCount;
        if (_isElevated && _lastReport is not null)
        {
            errors += _lastReport.GlobalIssues.Count;
            var protectionExpected = _settings.ProtectionRequested || _lastReport.ActiveRuleCount > 0;
            if (protectionExpected)
            {
                errors += _lastReport.MissingRuleCount + _lastReport.InvalidRuleCount + _lastReport.ExtraAppRuleCount;
            }
        }
        return errors;
    }

    private static int CountFullyBlockedPrograms(VerificationReport report)
    {
        return report.Rules
            .GroupBy(r => r.Expected.ProgramPath, StringComparer.OrdinalIgnoreCase)
            .Count(g => g.All(r => r.Health == RuleHealth.Active));
    }

    private void UpdateStatusBadge()
    {
        if (string.IsNullOrWhiteSpace(_settings.ProtectedFolder))
        {
            SetStatus("PROTECTION INACTIVE", "Choose a folder to scan before enabling network blocking.", "#C7D5E5", "#1B2B40", "#334155");
            return;
        }

        if (!_isElevated)
        {
            if (_settings.ProtectionRequested)
            {
                SetStatus(
                    "ADMINISTRATOR PRIVILEGES REQUIRED",
                    "Blocking is configured. Use a protection command and approve elevation to verify rules and resume automatic monitoring.",
                    "#FCD34D", "#3B2C14", "#7A5514");
            }
            else
            {
                SetStatus(
                    "PROTECTION INACTIVE",
                    "Blocking is inactive. Scanning is available without administrator privileges. Elevation is required to apply rules.",
                    "#FCA5A5", "#3B1823", "#7F1D1D");
            }
            return;
        }

        if (_lastReport is null)
        {
            SetStatus(
                "VERIFICATION IN PROGRESS",
                "Reading Windows Defender Firewall status and application rules…",
                "#7DD3FC", "#102B45", "#1E5A7A");
            return;
        }

        var report = _lastReport;
        if (!report.ServiceRunning || !report.AllProfilesEnabled)
        {
            SetStatus(
                "PROTECTION NOT WORKING",
                "Windows Defender Firewall or the mpssvc service is inactive. Existing rules cannot be applied correctly.",
                "#FCA5A5", "#3B1823", "#7F1D1D");
            return;
        }

        if (report.ActiveRuleCount == 0)
        {
            if (report.InvalidRuleCount > 0)
            {
                SetStatus(
                    "PROTECTION NEEDS ATTENTION",
                    $"No rules match the expected configuration; {report.InvalidRuleCount} existing rules have incorrect settings. Use UPDATE PROTECTION or VERIFY FIREWALL RULES.",
                    "#FCD34D", "#3B2C14", "#7A5514");
            }
            else
            {
                SetStatus(
                    "PROTECTION INACTIVE",
                    "No application rules found in the firewall. Enable blocking to protect the detected executables.",
                    "#FCA5A5", "#3B1823", "#7F1D1D");
            }
            return;
        }

        if (report.IsFullyProtected)
        {
            if ((_lastScan?.ErrorCount ?? 0) > 0 || _firewallErrorCount > 0)
            {
                SetStatus(
                    "PROTECTION ACTIVE WITH WARNINGS",
                    $"All expected rules for readable executables are compliant, but scan or backend errors were reported. Check the log and table.",
                    "#FCD34D", "#3B2C14", "#7A5514");
            }
            else
            {
                var detail = $"{CountFullyBlockedPrograms(report)} programs blocked in both directions with {report.ActiveRuleCount} compliant rules. Rules remain active after restarting.";
                if (report.ConflictingAllowRuleCount > 0)
                {
                    detail += $" There are {report.ConflictingAllowRuleCount} existing Allow rules for the same executables. Explicit Block rules take precedence.";
                }
                SetStatus("PROTECTION ACTIVE", detail, "#86EFAC", "#123B2C", "#1F8A5B");
            }
            return;
        }

        var partial = $"{report.ActiveRuleCount} compliant rules out of {report.ExpectedRuleCount}. Missing: {report.MissingRuleCount}; invalid: {report.InvalidRuleCount}; unexpected rules in group: {report.ExtraAppRuleCount}; global issues: {report.GlobalIssues.Count}.";
        SetStatus("PARTIAL PROTECTION", partial + " Run UPDATE PROTECTION or VERIFY FIREWALL RULES for details.", "#FCD34D", "#3B2C14", "#7A5514");
    }

    private void SetStatus(string text, string detail, string foreground, string background, string border)
    {
        TxtStatus.Text = text;
        TxtStatus.Foreground = BrushFrom(foreground);
        StatusDot.Fill = BrushFrom(foreground);
        StatusBadge.Background = BrushFrom(background);
        StatusBadge.BorderBrush = BrushFrom(border);
        TxtStatusDetail.Text = detail;
    }

    private void UpdateButtonStates()
    {
        if (BtnActivate is null)
        {
            return;
        }

        var hasFolder = !string.IsNullOrWhiteSpace(_settings.ProtectedFolder);
        var canInteract = !_isBusy && !_isClosingForExit;
        var report = _isElevated ? _lastReport : null;
        var hasRules = _settings.ProtectionRequested || (report?.ActiveRuleCount ?? 0) > 0;

        BtnActivate.IsEnabled = hasFolder && canInteract && !(report?.IsFullyProtected == true && _isElevated);
        BtnDeactivate.IsEnabled = canInteract && hasRules;
        BtnScan.IsEnabled = hasFolder && canInteract;
        BtnUpdate.IsEnabled = hasFolder && canInteract && _settings.ProtectionRequested;
        BtnVerify.IsEnabled = hasFolder && canInteract;
        BtnBrowse.IsEnabled = canInteract && !_settings.ProtectionRequested;
        BtnExportLog.IsEnabled = !_isBusy;
        ChkAutoStart.IsEnabled = canInteract;
    }

    private void RebuildRows(VerificationReport? report = null, ScanResult? scan = null)
    {
        report ??= _lastReport;
        scan ??= _lastScan;
        Rows.Clear();
        if (scan is null)
        {
            return;
        }

        var health = new Dictionary<string, RuleHealth>(StringComparer.OrdinalIgnoreCase);
        if (report is not null)
        {
            foreach (var result in report.Rules)
            {
                health[RowKey(result.Expected.ProgramPath, result.Expected.Direction)] = result.Health;
            }
        }

        foreach (var executable in scan.Executables)
        {
            health.TryGetValue(RowKey(executable.FullPath, RuleDirection.Inbound), out var inbound);
            health.TryGetValue(RowKey(executable.FullPath, RuleDirection.Outbound), out var outbound);
            if (!Enum.IsDefined(typeof(RuleHealth), inbound))
            {
                inbound = RuleHealth.Unknown;
            }
            if (!Enum.IsDefined(typeof(RuleHealth), outbound))
            {
                outbound = RuleHealth.Unknown;
            }
            Rows.Add(new ExecutableRow
            {
                FileName = executable.FileName,
                FullPath = executable.FullPath,
                Directory = Path.GetDirectoryName(executable.FullPath) ?? string.Empty,
                InboundHealth = inbound,
                OutboundHealth = outbound
            });
        }
    }

    private static string RowKey(string path, RuleDirection direction) => path + "\0" + direction;

    private static string FormatNewExecutableNames(IReadOnlyList<ExecutableEntry> entries)
    {
        var names = entries.Select(e => e.FileName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 0)
        {
            return "nessuno";
        }
        var shown = string.Join(", ", names.Take(3));
        return names.Count > 3 ? $"{shown} and {names.Count - 3}" : shown;
    }

    private void LogScanSummary(ScanResult scan)
    {
        _logger.Info($"Scan complete: {scan.Executables.Count} executables found, {scan.ItemsSeen.ToString("N0", EnglishCulture)} items scanned in {scan.Duration.TotalSeconds:F2}s. Errors: {scan.ErrorCount}, warnings: {scan.WarningCount}.");

        var logged = 0;
        foreach (var issue in scan.Issues.Where(i => i.Severity == ScanIssueSeverity.Error))
        {
            if (logged >= 20)
            {
                break;
            }
            _logger.Error($"Scan: {issue.Path} — {issue.Message}");
            logged++;
        }
        if (scan.ErrorCount > logged)
        {
            _logger.Error($"Scan: additional {scan.ErrorCount - logged} errors not shown individually.");
        }

        logged = 0;
        foreach (var issue in scan.Issues.Where(i => i.Severity == ScanIssueSeverity.Warning))
        {
            if (logged >= 10)
            {
                break;
            }
            _logger.Warning($"Scan: {issue.Path} — {issue.Message}");
            logged++;
        }
        if (scan.WarningCount > logged)
        {
            _logger.Warning($"Scan: additional {scan.WarningCount - logged} warnings not shown individually.");
        }
    }

    private void LogPlanAndApplySummary(ProtectionUpdateResult result, string context)
    {
        var plan = result.Plan;
        var apply = result.ApplyResult;
        _logger.Info($"{context}: rule plan — {plan.Create.Count} to created, {plan.Update.Count} to update, {plan.Remove.Count} to remove. Results — {apply.Created} created, {apply.Updated} updated, {apply.Removed} removed, {apply.Errors.Count} errors.");
        if (plan.IsEmpty)
        {
            _logger.Info("No changes needed. All expected rules are already compliant.");
        }
    }

    private void LogVerificationSummary(VerificationReport report, bool includeConflicts)
    {
        if (report.IsFullyProtected)
        {
            _logger.Success($"Rule verification: {report.ActiveRuleCount}/{report.ExpectedRuleCount} active compliant rules; {CountFullyBlockedPrograms(report)} programs blocked in both directions. Firewall profiles active: {report.AllProfilesEnabled}; mpssvc service active: {report.ServiceRunning}.");
        }
        else
        {
            _logger.Warning($"Rule verification: {report.ActiveRuleCount}/{report.ExpectedRuleCount} compliant; {report.MissingRuleCount} missing, {report.InvalidRuleCount} invalid, {report.ExtraAppRuleCount} unexpected rules in group, {report.GlobalIssues.Count} global issues.");
        }

        var logged = 0;
        foreach (var item in report.Rules.Where(r => r.Health != RuleHealth.Active))
        {
            if (logged >= 25)
            {
                break;
            }
            var state = item.Health == RuleHealth.Missing ? "MISSING" : "INVALID";
            _logger.Warning($"{state}: {item.Expected.Direction} — {item.Expected.ProgramPath} — {string.Join(" ", item.Issues)}");
            logged++;
        }
        var problemCount = report.MissingRuleCount + report.InvalidRuleCount;
        if (problemCount > logged)
        {
            _logger.Warning($"Verification: altre {problemCount - logged} noncompliant rules not shown individually.");
        }

        foreach (var extra in report.ExtraAppRules.Take(15))
        {
            _logger.Warning($"UNEXPECTED RULE IN GROUP: {extra.Name} — {extra.DisplayName} — {extra.Program}");
        }
        if (report.ExtraAppRules.Count > 15)
        {
            _logger.Warning($"Verification: altre {report.ExtraAppRules.Count - 15} unexpected rules not shown individually.");
        }

        foreach (var global in report.GlobalIssues)
        {
            _logger.Error($"Firewall verification: {global}");
        }

        if (includeConflicts && report.ConflictingAllowRules.Count > 0)
        {
            _logger.Warning($"Verification: detected {report.ConflictingAllowRules.Count} existing outbound Allow rules for the same executables. Explicit Block rules take precedence over standard Allow rules. Existing rules were not modified.");
            foreach (var conflict in report.ConflictingAllowRules.Take(8))
            {
                _logger.Warning($"Existing Allow rule: {conflict.Name} — {conflict.DisplayName} — {conflict.Program}");
            }
        }
    }

    private bool ConfirmDeactivation()
    {
        var answer = MessageBox.Show(
            this,
            "Disable network blocking?\n\nOnly rules in the following group will be removed " +
            $"{_protection.GroupName} created by this application. Rules belonging to Windows, other programs or other groups will remain unchanged.\n\n" +
            "Blocking remains active until you confirm.",
            "FolderWall",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        return answer == MessageBoxResult.Yes;
    }

    private void BtnActivate_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }
        if (!_isElevated)
        {
            EnsureElevated("activate");
            return;
        }
        _ = ActivateOrUpdateCoreAsync("ENABLE NETWORK BLOCK", isUpdate: false);
    }

    private void BtnDeactivate_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }
        if (!ConfirmDeactivation())
        {
            _logger.Info("Disabling cancelled by user.");
            return;
        }
        if (!_isElevated)
        {
            EnsureElevated("deactivate");
            return;
        }
        _ = DeactivateCoreAsync();
    }

    private void BtnScan_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }
        _ = ScanOnlyAsync(userInitiated: true);
    }

    private void BtnUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }
        if (!_settings.ProtectionRequested && (_lastReport?.ActiveRuleCount ?? 0) == 0)
        {
            ShowNotification("Blocking is inactive. Use ENABLE NETWORK BLOCK to create rules.", NotificationKind.Info);
            return;
        }
        if (!_isElevated)
        {
            EnsureElevated("update");
            return;
        }
        _ = ActivateOrUpdateCoreAsync("UPDATE PROTECTION", isUpdate: true);
    }

    private void BtnVerify_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }
        if (!_isElevated)
        {
            EnsureElevated("verify");
            return;
        }
        _ = VerifyCoreAsync();
    }

    private async void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }
        if (_settings.ProtectionRequested || (_lastReport?.ActiveRuleCount ?? 0) > 0)
        {
            ShowNotification("Disable network blocking before choosing another folder. Existing rules remain associated with the current folder.", NotificationKind.Warning);
            return;
        }

        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "Choose a folder to protect. All .exe, .com and .scr files in its subfolders will be included.",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_settings.ProtectedFolder) ? _settings.ProtectedFolder : string.Empty,
            ShowNewFolderButton = false
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK)
        {
            return;
        }

        string selected;
        try
        {
            selected = RuleCatalog.NormalizeRoot(dialog.SelectedPath);
        }
        catch (Exception ex)
        {
            ShowNotification($"Invalid selected path: {ex.Message}", NotificationKind.Error);
            return;
        }

        if (!Directory.Exists(selected))
        {
            ShowNotification("The selected folder does not exist or cannot be accessed.", NotificationKind.Error);
            return;
        }

        if (string.Equals(selected, _settings.ProtectedFolder, StringComparison.OrdinalIgnoreCase))
        {
            _logger.Info("The selected folder has not changed.");
            return;
        }

        _settings.ProtectedFolder = selected;
        _settings.ProtectionRequested = false;
        TrySaveSettings();
        _logger.Info($"Protected folder changed to: {selected}");
        _lastScan = null;
        _lastReport = null;
        _firewallErrorCount = 0;
        Rows.Clear();
        TxtFolder.Text = selected;
        RestartMonitor();
        _periodicTimer.Start();
        UpdateUiState();
        await ScanOnlyAsync(userInitiated: true);
    }

    private void BtnExportLog_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export FolderWall log",
            Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            FileName = $"FolderWall-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
            InitialDirectory = Directory.Exists(_paths.ExportDirectory) ? _paths.ExportDirectory : _paths.DataDirectory,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            _logger.Info($"Exporting log to: {dialog.FileName}");
            _logger.ExportTo(dialog.FileName);
            ShowNotification($"Log exported successfully: {dialog.FileName}", NotificationKind.Success);
        }
        catch (Exception ex)
        {
            _logger.Error($"Log export failed: {ex.Message}");
            ShowNotification($"Log export failed: {ex.Message}", NotificationKind.Error);
        }
    }

    private async void ChkAutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressAutoStartEvents || !_isInitialized)
        {
            return;
        }
        if (_isBusy)
        {
            SetAutoStartCheckbox(_settings.AutoStartRequested);
            return;
        }
        await HandleAutoStartToggleAsync(ChkAutoStart.IsChecked == true);
    }
}
