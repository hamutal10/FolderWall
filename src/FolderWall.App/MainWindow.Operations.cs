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
            SetBusy(true, "Scansione iniziale della cartella…");
            _logger.Info("Scansione iniziale della cartella protetta.");
            var scanProgress = new Progress<ScanProgress>(UpdateScanProgress);
            ScanResult scan;
            try
            {
                scan = await _scanner.ScanAsync(_settings.ProtectedFolder, scanProgress);
            }
            catch (Exception ex)
            {
                _logger.Error($"Scansione iniziale non riuscita: {ex.Message}");
                _lastScan = null;
                _lastReport = null;
                RebuildRows();
                UpdateUiState();
                ShowNotification($"Scansione iniziale non riuscita: {ex.Message}", NotificationKind.Error);
                return;
            }

            _lastScan = scan;
            LogScanSummary(scan);

            if (!_isElevated)
            {
                _lastReport = null;
                _firewallErrorCount = 0;
                _logger.Info("Privilegi amministratore assenti: lo stato delle regole firewall non viene letto. La scansione e la selezione cartella restano disponibili.");
                RebuildRows();
                UpdateUiState();
                if (_settings.ProtectionRequested)
                {
                    ShowNotification("Il blocco risulta configurato, ma servono privilegi amministratore per verificarlo e riprendere il monitoraggio automatico.", NotificationKind.Warning);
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
                    _logger.Warning("Nessun eseguibile trovato nella cartella: non viene applicato alcun blocco.");
                    ShowNotification("Nessun eseguibile .exe, .com o .scr trovato nella cartella selezionata.", NotificationKind.Warning);
                    return;
                }

                _logger.Info("Protezione richiesta: ripristino o aggiornamento automatico delle regole all'avvio.");
                await ApplyProtectionToScanAsync(scan, [], "Ripristino automatico all'avvio", isAuto: true);
            }
        }
        catch (Exception ex)
        {
            _firewallErrorCount++;
            _logger.Error($"Inizializzazione dello stato non riuscita: {ex.Message}");
            ShowNotification($"Errore durante la verifica iniziale: {ex.Message}", NotificationKind.Error);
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
            SetBusy(true, "Scansione della cartella e delle sottocartelle…");
            if (userInitiated)
            {
                _logger.Info("SCANSIONA CARTELLA: avvio scansione richiesta dall'utente.");
            }

            var scanProgress = new Progress<ScanProgress>(UpdateScanProgress);
            ScanResult scan;
            try
            {
                scan = await _scanner.ScanAsync(_settings.ProtectedFolder, scanProgress);
            }
            catch (Exception ex)
            {
                _logger.Error($"Scansione non riuscita: {ex.Message}");
                ShowNotification($"Scansione non riuscita: {ex.Message}", NotificationKind.Error);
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
                    var message = $"Scansione completata: {scan.Executables.Count} eseguibili individuati in {scan.Duration.TotalSeconds:F1} secondi.";
                    if (scan.ErrorCount > 0)
                    {
                        message += $" {scan.ErrorCount} errori di scansione: la copertura potrebbe essere incompleta.";
                    }
                    ShowNotification(message + (_settings.ProtectionRequested ? " Per verificare e aggiornare il firewall servono privilegi amministratore." : " Stato del firewall non verificato: privilegi amministratore richiesti."), scan.ErrorCount > 0 || _settings.ProtectionRequested ? NotificationKind.Warning : NotificationKind.Info);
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
                        ShowNotification($"Scansione e verifica completate: {scan.Executables.Count} eseguibili, {report.ActiveRuleCount} regole conformi. Protezione attiva.", NotificationKind.Success);
                    }
                    else if (report.ActiveRuleCount > 0)
                    {
                        ShowNotification($"Scansione completata. Protezione non completamente conforme: {report.MissingRuleCount} regole mancanti, {report.InvalidRuleCount} non corrette, {report.ExtraAppRuleCount} regole estranee al gruppo. Usa AGGIORNA PROTEZIONE o VERIFICA REGOLE FIREWALL.", NotificationKind.Warning);
                    }
                    else
                    {
                        ShowNotification($"Scansione completata: {scan.Executables.Count} eseguibili individuati. Il blocco non è attivo.", scan.ErrorCount > 0 ? NotificationKind.Warning : NotificationKind.Info);
                    }
                }
            }
            catch (Exception ex)
            {
                _firewallErrorCount++;
                _logger.Error($"Verifica delle regole dopo la scansione non riuscita: {ex.Message}");
                ShowNotification($"Scansione completata, ma verifica del firewall non riuscita: {ex.Message}", NotificationKind.Error);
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
            SetBusy(true, isUpdate ? "Scansione e aggiornamento della protezione…" : "Scansione e attivazione del blocco Internet…");
            _logger.Info($"{context}: avvio operazione.");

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
                _logger.Error($"{context}: scansione non riuscita: {ex.Message}");
                ShowNotification($"Operazione non riuscita: impossibile scansionare la cartella. {ex.Message}", NotificationKind.Error);
                return;
            }

            var newExecutables = hadPreviousScan
                ? scan.Executables.Where(e => !previousPaths.Contains(e.FullPath)).ToList()
                : [];
            _lastScan = scan;
            LogScanSummary(scan);

            if (scan.Executables.Count == 0)
            {
                _logger.Warning($"{context}: nessun eseguibile .exe, .com o .scr trovato. Nessuna regola creata.");
                ShowNotification("Nessun eseguibile .exe, .com o .scr trovato nella cartella. Il blocco non è stato attivato.", NotificationKind.Warning);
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
            _logger.Error($"{context}: errore imprevisto: {ex.Message}");
            ShowNotification($"Operazione non riuscita: {ex.Message}", NotificationKind.Error);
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
        SetBusy(true, "Aggiornamento delle regole di Windows Defender Firewall…");
        var backendProgress = new Progress<BackendProgress>(UpdateBackendProgress);
        ProtectionUpdateResult result;
        try
        {
            result = await _protection.ActivateOrUpdateAsync(scan, backendProgress);
        }
        catch (Exception ex)
        {
            _firewallErrorCount++;
            _logger.Error($"{context}: applicazione delle regole non riuscita: {ex.Message}");
            ShowNotification($"Aggiornamento delle regole firewall non riuscito: {ex.Message}", NotificationKind.Error);
            return;
        }

        _lastReport = result.Verification;
        _firewallErrorCount = result.ApplyResult.Errors.Count + result.SnapshotAfter.ReadErrors.Count;
        foreach (var error in result.ApplyResult.Errors)
        {
            _logger.Error($"Regola {error.Operation} '{error.Target}' non riuscita: {error.Message}");
        }
        foreach (var readError in result.SnapshotAfter.ReadErrors)
        {
            _logger.Error($"Lettura di una regola firewall non riuscita: {readError}");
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
                var rulesText = createdRules > 0 ? $"{createdRules} nuove regole create" : "regole gia presenti verificate";
                var message = $"Nuovo eseguibile rilevato: {newNames}. Protezione aggiornata automaticamente ({rulesText}).";
                _logger.Success(message);
                ShowNotification(message, NotificationKind.Success);
                NotifyTray(message, Forms.ToolTipIcon.Info);
            }
            else
            {
                var message = $"Nuovo eseguibile rilevato: {newNames}. L'aggiornamento automatico non è completo: controlla gli errori e usa VERIFICA REGOLE FIREWALL.";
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
                    ? $"Nessuna modifica necessaria: {result.Verification.ActiveRuleCount} regole sono gia conformi. Protezione attiva su {CountFullyBlockedPrograms(result.Verification)} programmi."
                    : $"Operazione completata: create {result.ApplyResult.Created}, aggiornate {result.ApplyResult.Updated}, rimosse {result.ApplyResult.Removed} regole. Protezione attiva: {result.Verification.ActiveRuleCount} regole conformi, {CountFullyBlockedPrograms(result.Verification)} programmi bloccati.";
                _logger.Success(message);
                ShowNotification(message, NotificationKind.Success);
            }
            else
            {
                var message = $"Operazione completata con anomalie: {result.Verification.ActiveRuleCount} regole conformi su {result.Verification.ExpectedRuleCount}; {result.Verification.MissingRuleCount} mancanti, {result.Verification.InvalidRuleCount} non corrette, {result.Verification.ExtraAppRuleCount} estranee. Controlla il log.";
                _logger.Warning(message);
                ShowNotification(message, NotificationKind.Warning);
            }
        }
        else if (!clean)
        {
            var message = $"Aggiornamento automatico: la protezione non è completamente conforme ({result.Verification.MissingRuleCount} mancanti, {result.Verification.InvalidRuleCount} non corrette, {result.Verification.ExtraAppRuleCount} estranee, {scan.ErrorCount} errori di scansione).";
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
            SetBusy(true, "Scansione e verifica delle regole firewall…");
            _logger.Info("VERIFICA REGOLE FIREWALL: avvio.");
            var scanProgress = new Progress<ScanProgress>(UpdateScanProgress);
            ScanResult scan;
            try
            {
                scan = await _scanner.ScanAsync(_settings.ProtectedFolder, scanProgress);
            }
            catch (Exception ex)
            {
                _firewallErrorCount++;
                _logger.Error($"Verifica: scansione non riuscita: {ex.Message}");
                ShowNotification($"Verifica non riuscita: scansione della cartella fallita. {ex.Message}", NotificationKind.Error);
                return;
            }

            _lastScan = scan;
            LogScanSummary(scan);

            if (scan.Executables.Count == 0)
            {
                ShowNotification("Verifica: nessun eseguibile trovato nella cartella selezionata.", NotificationKind.Warning);
                _logger.Warning("Verifica: nessun eseguibile trovato.");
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
                var message = $"Verifica superata: {report.ActiveRuleCount} regole attive e conformi su {report.ExpectedRuleCount}; {CountFullyBlockedPrograms(report)} programmi bloccati in entrambe le direzioni.";
                if (report.ConflictingAllowRuleCount > 0)
                {
                    message += $" Avviso: {report.ConflictingAllowRuleCount} regole Allow preesistenti per gli stessi eseguibili (le regole Block esplicite prevalgono).";
                }
                _logger.Success(message);
                ShowNotification(message, report.ConflictingAllowRuleCount > 0 || scan.WarningCount > 0 ? NotificationKind.Info : NotificationKind.Success);
            }
            else
            {
                var message = $"Verifica: {report.ActiveRuleCount} regole conformi su {report.ExpectedRuleCount}. Mancanti: {report.MissingRuleCount}; non corrette: {report.InvalidRuleCount}; regole estranee nel gruppo: {report.ExtraAppRuleCount}; problemi globali: {report.GlobalIssues.Count}; errori di scansione: {scan.ErrorCount}.";
                _logger.Warning(message);
                ShowNotification(message + " Dettagli nel log e nella tabella.", NotificationKind.Warning);
            }
        }
        catch (Exception ex)
        {
            _firewallErrorCount++;
            _logger.Error($"Verifica delle regole firewall non riuscita: {ex.Message}");
            ShowNotification($"Verifica non riuscita: {ex.Message}", NotificationKind.Error);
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
            SetBusy(true, "Rimozione delle regole dell'applicazione…");
            _logger.Info($"DISATTIVA BLOCCO INTERNET: rimozione delle sole regole del gruppo {_protection.GroupName}.");
            var progress = new Progress<BackendProgress>(UpdateBackendProgress);
            RemoveGroupResult result;
            try
            {
                result = await _protection.DeactivateAsync(progress);
            }
            catch (Exception ex)
            {
                _firewallErrorCount++;
                _logger.Error($"Rimozione delle regole non riuscita: {ex.Message}");
                ShowNotification($"Disattivazione non riuscita: {ex.Message}", NotificationKind.Error);
                return;
            }

            foreach (var error in result.Errors)
            {
                _logger.Error($"Rimozione regola '{error.Target}' non riuscita: {error.Message}");
            }
            _firewallErrorCount = result.Errors.Count;
            _logger.Info($"Rimozione completata: {result.Removed} regole dell'applicazione rimosse, {result.Errors.Count} errori.");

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
                    _logger.Error($"Verifica successiva alla rimozione non riuscita: {ex.Message}");
                }
            }

            if (result.Success && (_lastReport?.ActiveRuleCount ?? 0) == 0)
            {
                _settings.ProtectionRequested = false;
                TrySaveSettings();
                var message = $"Blocco disattivato: rimosse {result.Removed} regole create dall'applicazione. Nessun'altra regola del firewall è stata modificata.";
                _logger.Success(message);
                ShowNotification(message, NotificationKind.Success);
            }
            else if (!result.Success || (_lastReport?.ActiveRuleCount ?? 0) > 0)
            {
                var message = $"Disattivazione incompleta: {result.Removed} regole rimosse, {result.Errors.Count} errori. Potrebbero essere rimaste regole dell'applicazione. Riprova DISATTIVA BLOCCO INTERNET.";
                _logger.Warning(message);
                ShowNotification(message, NotificationKind.Warning);
            }

            RebuildRows(_lastReport, _lastScan);
            UpdateUiState();
        }
        catch (Exception ex)
        {
            _firewallErrorCount++;
            _logger.Error($"Disattivazione blocco non riuscita: {ex.Message}");
            ShowNotification($"Disattivazione non riuscita: {ex.Message}", NotificationKind.Error);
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

            var isPeriodic = reason.StartsWith("scansione periodica", StringComparison.OrdinalIgnoreCase);
            SetBusy(true, isPeriodic ? "Scansione periodica di controllo…" : "Aggiornamento automatico da monitoraggio cartella…");
            var previous = _lastScan;
            var previousPaths = new HashSet<string>(
                previous?.Executables.Select(e => e.FullPath) ?? [],
                StringComparer.OrdinalIgnoreCase);

            _logger.Info($"Controllo automatico avviato ({reason}).");
            var scanProgress = new Progress<ScanProgress>(UpdateScanProgress);
            ScanResult scan;
            try
            {
                scan = await _scanner.ScanAsync(_settings.ProtectedFolder, scanProgress);
            }
            catch (Exception ex)
            {
                _firewallErrorCount++;
                _logger.Error($"Controllo automatico: scansione non riuscita: {ex.Message}");
                ShowNotification($"Scansione automatica non riuscita: {ex.Message}", NotificationKind.Error);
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
                    var message = $"Nuovo eseguibile rilevato: {FormatNewExecutableNames(newExecutables)}. Per creare le regole servono privilegi amministratore.";
                    _logger.Warning(message);
                    ShowNotification(message, NotificationKind.Warning);
                    NotifyTray(message, Forms.ToolTipIcon.Warning);
                }
                return;
            }

            var shouldProtect = _settings.ProtectionRequested || (_lastReport?.ActiveRuleCount ?? 0) > 0;
            if (shouldProtect)
            {
                await ApplyProtectionToScanAsync(scan, newExecutables, $"Aggiornamento automatico ({reason})", isAuto: true);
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
                _logger.Info($"Controllo automatico completato: {scan.Executables.Count} eseguibili, {report.ActiveRuleCount} regole attive. Blocco non richiesto.");
                if (newExecutables.Count > 0)
                {
                    var message = $"Nuovo eseguibile rilevato: {FormatNewExecutableNames(newExecutables)}. Il blocco non è attivo: usa ATTIVA BLOCCO INTERNET per proteggerlo.";
                    _logger.Info(message);
                    ShowNotification(message, NotificationKind.Info);
                    NotifyTray(message, Forms.ToolTipIcon.Info);
                }
            }
        }
        catch (Exception ex)
        {
            _firewallErrorCount++;
            _logger.Error($"Aggiornamento automatico non riuscito: {ex.Message}");
            ShowNotification($"Aggiornamento automatico non riuscito: {ex.Message}", NotificationKind.Error);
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
            SetBusy(true, desired ? "Attivazione dell'avvio automatico con Windows…" : "Disattivazione dell'avvio automatico con Windows…");
            _logger.Info(desired ? "Richiesta attivazione avvio automatico con Windows." : "Richiesta disattivazione avvio automatico con Windows.");
            var result = desired
                ? await _autoStart.EnableAsync()
                : await _autoStart.DisableAsync();

            if (result.Success)
            {
                _settings.AutoStartRequested = desired;
                TrySaveSettings();
                var message = desired
                    ? "Avvio automatico attivato: al prossimo accesso a Windows l'applicazione partirà con privilegi elevati e monitoraggio attivo."
                    : "Avvio automatico con Windows disattivato.";
                _logger.Success(message);
                ShowNotification(message, NotificationKind.Success);
            }
            else
            {
                _settings.AutoStartRequested = previousSetting;
                TrySaveSettings();
                var message = $"Avvio automatico non modificato: {result.Message}";
                _logger.Error(message);
                ShowNotification(message, NotificationKind.Error);
            }
        }
        catch (Exception ex)
        {
            _settings.AutoStartRequested = previousSetting;
            TrySaveSettings();
            _logger.Error($"Configurazione avvio automatico non riuscita: {ex.Message}");
            ShowNotification($"Avvio automatico non modificato: {ex.Message}", NotificationKind.Error);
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
        _logger.Info($"Azione in attesa dopo elevazione: {action}");
        switch (action)
        {
            case "activate":
                await ActivateOrUpdateCoreAsync("ATTIVA BLOCCO INTERNET", isUpdate: false);
                break;
            case "update":
                await ActivateOrUpdateCoreAsync("AGGIORNA PROTEZIONE", isUpdate: true);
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
                _logger.Warning($"Azione dopo elevazione non riconosciuta: {action}");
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
                throw new InvalidOperationException("Percorso dell'eseguibile non determinabile.");
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"--pending-action {pendingAction}"
            };
            Process.Start(startInfo);
            _logger.Info($"Richiesta elevazione amministratore per l'azione '{pendingAction}'. L'istanza non elevata viene chiusa.");
            ExitForElevation();
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            _logger.Warning("Elevazione annullata dall'utente. Nessuna operazione eseguita.");
            ShowNotification("Operazione annullata: per modificare le regole del firewall servono privilegi amministratore.", NotificationKind.Warning);
            return false;
        }
        catch (Exception ex)
        {
            _logger.Error($"Impossibile richiedere l'elevazione: {ex.Message}");
            ShowNotification($"Impossibile richiedere i privilegi amministratore: {ex.Message}", NotificationKind.Error);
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
