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

    private static readonly CultureInfo ItalianCulture = CultureInfo.GetCultureInfo("it-IT");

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
            // Un errore della console non deve interrompere l'operazione.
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
            _logger.Warning($"Impostazioni non salvate: {ex.Message}");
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
                "OPERAZIONE IN CORSO",
                progressText ?? "Aggiornamento dello stato della protezione…",
                "#7DD3FC", "#102B45", "#1E5A7A");
            ProgressBar.IsIndeterminate = true;
            ProgressBar.Maximum = 1;
            ProgressBar.Value = 0;
            TxtProgress.Text = progressText ?? "Operazione in corso…";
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
        TxtProgress.Text = $"Scansione: {progress.ItemsSeen.ToString("N0", ItalianCulture)} elementi esaminati · {progress.ExecutablesFound} eseguibili individuati";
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
                ? "Rimozione completata. Aggiornamento dello stato del firewall…"
                : "Regole applicate. Verifica finale dello stato del firewall…";
            return;
        }
        TxtProgress.Text = progress.Phase.Equals("Remove", StringComparison.OrdinalIgnoreCase)
            ? "Rimozione delle regole dell'applicazione…"
            : progress.Operation switch
            {
                "Create" => "Creazione delle nuove regole firewall…",
                "Update" => "Verifica e ripristino delle regole esistenti…",
                "Remove" => "Rimozione delle regole obsolete…",
                _ => "Aggiornamento delle regole firewall…"
            };
    }

    private void UpdateUiState()
    {
        TxtFolder.Text = string.IsNullOrWhiteSpace(_settings.ProtectedFolder)
            ? "Seleziona la cartella da proteggere" : _settings.ProtectedFolder;

        var exeCount = _lastScan?.Executables.Count ?? 0;
        TxtExecutables.Text = _lastScan is null ? "—" : exeCount.ToString("N0", ItalianCulture);
        TxtTableCount.Text = exeCount.ToString("N0", ItalianCulture);

        var report = _isElevated ? _lastReport : null;
        if (report is not null)
        {
            TxtRules.Text = report.ActiveRuleCount.ToString("N0", ItalianCulture);
            TxtRules.ToolTip = $"Regole conformi: {report.ActiveRuleCount} su {report.ExpectedRuleCount} previste.";
            TxtRules.Foreground = report.ActiveRuleCount > 0 ? AccentTextBrush : NeutralTextBrush;

            var blocked = CountFullyBlockedPrograms(report);
            TxtBlocked.Text = blocked.ToString("N0", ItalianCulture);
            TxtBlocked.Foreground = blocked > 0 ? AccentTextBrush : NeutralTextBrush;
        }
        else
        {
            TxtRules.Text = "—";
            TxtRules.ToolTip = "Numero di regole firewall conformi. Richiede privilegi amministratore.";
            TxtRules.Foreground = NeutralTextBrush;
            TxtBlocked.Text = "—";
            TxtBlocked.Foreground = NeutralTextBrush;
        }

        var errors = ComputeErrorCount();
        TxtErrors.Text = _lastScan is null && report is null ? "—" : errors.ToString("N0", ItalianCulture);
        TxtErrors.Foreground = errors > 0 ? DangerTextBrush : NeutralTextBrush;
        TxtErrors.ToolTip = "Errori di scansione, errori del backend firewall e, se il blocco è richiesto, regole mancanti o non conformi.";

        TxtLastScan.Text = _lastScan is null
            ? "—"
            : _lastScan.Timestamp.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);

        TxtAdminMode.Text = _isElevated
            ? "AMMINISTRATORE · privilegi attivi"
            : "UTENTE STANDARD · elevazione su richiesta";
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
            ? "Monitoraggio in tempo reale attivo"
            : "Monitoraggio in tempo reale non attivo";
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
        if (!_isElevated)
        {
            if (_settings.ProtectionRequested)
            {
                SetStatus(
                    "PRIVILEGI AMMINISTRATORE RICHIESTI",
                    "Il blocco risulta configurato. Per verificare le regole e riprendere il monitoraggio automatico, usa un comando di protezione e approva la richiesta di elevazione.",
                    "#FCD34D", "#3B2C14", "#7A5514");
            }
            else
            {
                SetStatus(
                    "PROTEZIONE NON ATTIVA",
                    "Il blocco non è attivo. Puoi scansionare la cartella anche senza privilegi amministratore; per applicare le regole serve l'elevazione.",
                    "#FCA5A5", "#3B1823", "#7F1D1D");
            }
            return;
        }

        if (_lastReport is null)
        {
            SetStatus(
                "VERIFICA IN CORSO",
                "Lettura dello stato di Windows Defender Firewall e delle regole dell'applicazione…",
                "#7DD3FC", "#102B45", "#1E5A7A");
            return;
        }

        var report = _lastReport;
        if (!report.ServiceRunning || !report.AllProfilesEnabled)
        {
            SetStatus(
                "PROTEZIONE NON FUNZIONANTE",
                "Windows Defender Firewall o il servizio mpssvc non risultano attivi su tutti i profili. Le regole presenti non possono essere applicate correttamente.",
                "#FCA5A5", "#3B1823", "#7F1D1D");
            return;
        }

        if (report.ActiveRuleCount == 0)
        {
            if (report.InvalidRuleCount > 0)
            {
                SetStatus(
                    "PROTEZIONE NON CONFORME",
                    $"Nessuna regola è conforme all'atteso; {report.InvalidRuleCount} regole presenti hanno impostazioni errate. Usa AGGIORNA PROTEZIONE o VERIFICA REGOLE FIREWALL.",
                    "#FCD34D", "#3B2C14", "#7A5514");
            }
            else
            {
                SetStatus(
                    "PROTEZIONE NON ATTIVA",
                    "Nessuna regola dell'applicazione presente nel firewall. Attiva il blocco per proteggere gli eseguibili individuati.",
                    "#FCA5A5", "#3B1823", "#7F1D1D");
            }
            return;
        }

        if (report.IsFullyProtected)
        {
            if ((_lastScan?.ErrorCount ?? 0) > 0 || _firewallErrorCount > 0)
            {
                SetStatus(
                    "PROTEZIONE ATTIVA CON AVVISI",
                    $"Tutte le regole previste per gli eseguibili leggibili sono conformi, ma sono stati segnalati errori di scansione o del backend. Controlla il log e la tabella.",
                    "#FCD34D", "#3B2C14", "#7A5514");
            }
            else
            {
                var detail = $"{CountFullyBlockedPrograms(report)} programmi bloccati in entrambe le direzioni con {report.ActiveRuleCount} regole conformi. Le regole restano attive dopo il riavvio.";
                if (report.ConflictingAllowRuleCount > 0)
                {
                    detail += $" Sono presenti {report.ConflictingAllowRuleCount} regole Allow preesistenti per gli stessi eseguibili: le regole Block esplicite prevalgono.";
                }
                SetStatus("PROTEZIONE ATTIVA", detail, "#86EFAC", "#123B2C", "#1F8A5B");
            }
            return;
        }

        var partial = $"{report.ActiveRuleCount} regole conformi su {report.ExpectedRuleCount}. Mancanti: {report.MissingRuleCount}; non corrette: {report.InvalidRuleCount}; regole estranee nel gruppo: {report.ExtraAppRuleCount}; problemi globali: {report.GlobalIssues.Count}.";
        SetStatus("PROTEZIONE PARZIALE", partial + " Esegui AGGIORNA PROTEZIONE o VERIFICA REGOLE FIREWALL per i dettagli.", "#FCD34D", "#3B2C14", "#7A5514");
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
        return names.Count > 3 ? $"{shown} e altri {names.Count - 3}" : shown;
    }

    private void LogScanSummary(ScanResult scan)
    {
        _logger.Info($"Scansione completata: {scan.Executables.Count} eseguibili individuati, {scan.ItemsSeen.ToString("N0", ItalianCulture)} elementi esaminati in {scan.Duration.TotalSeconds:F2}s. Errori: {scan.ErrorCount}, avvisi: {scan.WarningCount}.");

        var logged = 0;
        foreach (var issue in scan.Issues.Where(i => i.Severity == ScanIssueSeverity.Error))
        {
            if (logged >= 20)
            {
                break;
            }
            _logger.Error($"Scansione: {issue.Path} — {issue.Message}");
            logged++;
        }
        if (scan.ErrorCount > logged)
        {
            _logger.Error($"Scansione: altri {scan.ErrorCount - logged} errori non mostrati singolarmente.");
        }

        logged = 0;
        foreach (var issue in scan.Issues.Where(i => i.Severity == ScanIssueSeverity.Warning))
        {
            if (logged >= 10)
            {
                break;
            }
            _logger.Warning($"Scansione: {issue.Path} — {issue.Message}");
            logged++;
        }
        if (scan.WarningCount > logged)
        {
            _logger.Warning($"Scansione: altri {scan.WarningCount - logged} avvisi non mostrati singolarmente.");
        }
    }

    private void LogPlanAndApplySummary(ProtectionUpdateResult result, string context)
    {
        var plan = result.Plan;
        var apply = result.ApplyResult;
        _logger.Info($"{context}: piano regole — {plan.Create.Count} da creare, {plan.Update.Count} da aggiornare, {plan.Remove.Count} da rimuovere. Esecuzione — {apply.Created} create, {apply.Updated} aggiornate, {apply.Removed} rimosse, {apply.Errors.Count} errori.");
        if (plan.IsEmpty)
        {
            _logger.Info("Nessuna modifica necessaria: tutte le regole previste sono gia conformi.");
        }
    }

    private void LogVerificationSummary(VerificationReport report, bool includeConflicts)
    {
        if (report.IsFullyProtected)
        {
            _logger.Success($"Verifica regole: {report.ActiveRuleCount}/{report.ExpectedRuleCount} regole attive e conformi; {CountFullyBlockedPrograms(report)} programmi bloccati in entrambe le direzioni. Profili firewall attivi: {report.AllProfilesEnabled}; servizio mpssvc attivo: {report.ServiceRunning}.");
        }
        else
        {
            _logger.Warning($"Verifica regole: {report.ActiveRuleCount}/{report.ExpectedRuleCount} conformi; {report.MissingRuleCount} mancanti, {report.InvalidRuleCount} non corrette, {report.ExtraAppRuleCount} regole estranee nel gruppo, {report.GlobalIssues.Count} problemi globali.");
        }

        var logged = 0;
        foreach (var item in report.Rules.Where(r => r.Health != RuleHealth.Active))
        {
            if (logged >= 25)
            {
                break;
            }
            var state = item.Health == RuleHealth.Missing ? "MANCANTE" : "NON CORRETTA";
            _logger.Warning($"{state}: {item.Expected.Direction} — {item.Expected.ProgramPath} — {string.Join(" ", item.Issues)}");
            logged++;
        }
        var problemCount = report.MissingRuleCount + report.InvalidRuleCount;
        if (problemCount > logged)
        {
            _logger.Warning($"Verifica: altre {problemCount - logged} regole non conformi non mostrate singolarmente.");
        }

        foreach (var extra in report.ExtraAppRules.Take(15))
        {
            _logger.Warning($"REGOLA ESTRANEA NEL GRUPPO: {extra.Name} — {extra.DisplayName} — {extra.Program}");
        }
        if (report.ExtraAppRules.Count > 15)
        {
            _logger.Warning($"Verifica: altre {report.ExtraAppRules.Count - 15} regole estranee non mostrate singolarmente.");
        }

        foreach (var global in report.GlobalIssues)
        {
            _logger.Error($"Verifica firewall: {global}");
        }

        if (includeConflicts && report.ConflictingAllowRules.Count > 0)
        {
            _logger.Warning($"Verifica: rilevate {report.ConflictingAllowRules.Count} regole di autorizzazione in uscita (Allow) preesistenti per gli stessi eseguibili. Le regole Block esplicite hanno precedenza sulle normali regole Allow; nessuna regola preesistente e stata modificata.");
            foreach (var conflict in report.ConflictingAllowRules.Take(8))
            {
                _logger.Warning($"Allow preesistente: {conflict.Name} — {conflict.DisplayName} — {conflict.Program}");
            }
        }
    }

    private bool ConfirmDeactivation()
    {
        var answer = MessageBox.Show(
            this,
            "Disattivare il blocco Internet?\n\nVerranno rimosse tutte e sole le regole del gruppo " +
            $"{_protection.GroupName} create dall'applicazione. Le regole di Windows, di altri programmi o di altri gruppi non saranno modificate.\n\n" +
            "Il blocco resta attivo finché non confermi.",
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
        _ = ActivateOrUpdateCoreAsync("ATTIVA BLOCCO INTERNET", isUpdate: false);
    }

    private void BtnDeactivate_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }
        if (!ConfirmDeactivation())
        {
            _logger.Info("Disattivazione annullata dall'utente.");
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
            ShowNotification("Il blocco non è attivo. Usa ATTIVA BLOCCO INTERNET per creare le regole.", NotificationKind.Info);
            return;
        }
        if (!_isElevated)
        {
            EnsureElevated("update");
            return;
        }
        _ = ActivateOrUpdateCoreAsync("AGGIORNA PROTEZIONE", isUpdate: true);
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
            ShowNotification("Per cambiare cartella protetta disattiva prima il blocco Internet. Le regole esistenti restano associate alla cartella corrente.", NotificationKind.Warning);
            return;
        }

        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "Seleziona la cartella da proteggere. Verranno considerati tutti i file .exe, .com e .scr e le sottocartelle.",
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
            ShowNotification($"Percorso selezionato non valido: {ex.Message}", NotificationKind.Error);
            return;
        }

        if (!Directory.Exists(selected))
        {
            ShowNotification("La cartella selezionata non esiste o non è accessibile.", NotificationKind.Error);
            return;
        }

        if (string.Equals(selected, _settings.ProtectedFolder, StringComparison.OrdinalIgnoreCase))
        {
            _logger.Info("Cartella selezionata invariata.");
            return;
        }

        _settings.ProtectedFolder = selected;
        _settings.ProtectionRequested = false;
        TrySaveSettings();
        _logger.Info($"Cartella protetta cambiata in: {selected}");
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
            Title = "Esporta log di FolderWall",
            Filter = "File di testo (*.txt)|*.txt|Tutti i file (*.*)|*.*",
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
            _logger.Info($"Esportazione del log in: {dialog.FileName}");
            _logger.ExportTo(dialog.FileName);
            ShowNotification($"Log esportato correttamente: {dialog.FileName}", NotificationKind.Success);
        }
        catch (Exception ex)
        {
            _logger.Error($"Esportazione del log non riuscita: {ex.Message}");
            ShowNotification($"Esportazione del log non riuscita: {ex.Message}", NotificationKind.Error);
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
