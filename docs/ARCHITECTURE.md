# Architettura

## Progetti

- **Core** (`net8.0`): modelli, scansione, generazione regole, verifica, backend PowerShell, logger, monitor, impostazioni, avvio automatico.
- **App** (`net8.0-windows`, WPF, `UseWindowsForms` solo per `NotifyIcon`/`FolderBrowserDialog`): UI, elevazione, tray.
- **Tests** (`net8.0`, console): harness self-contained senza framework esterni; `--integration` per i test reali.

## Flusso

1. `ExecutableScanner` percorre la cartella con stack iterativo e percorso esteso, saltando i reparse point e registrando errori senza abortire.
2. `RuleCatalog` genera due `RuleSpec` per eseguibile: nomi `FolderWall_<rootHash>_<fileHash>_{IN|OUT}`, gruppo `FolderWall`, Block/Any/Any.
3. `PowerShellFirewallBackend` scrive una richiesta JSON temporanea ed esegue `FirewallBackend.ps1` con Windows PowerShell 5.1. Il backend usa esclusivamente i cmdlet NetSecurity e comunica eventi di avanzamento/risultato tramite righe `FolderWall_EVENT:`/`FolderWall_RESULT:`.
4. `RuleVerifier` confronta snapshot e regole attese (presenza, Enabled, Action, Direction, Profile, Protocol, Program, Group); produce piano Create/Update/Remove. `ProtectionService` orchestra ispezione → piano → applicazione → ri-verifica.
5. `MainWindow` (WPF) usa `SemaphoreSlim` per serializzare le operazioni; `FileSystemWatcher` con debounce e timer periodico richiamano la riconciliazione. Tutte le chiamate firewall avvengono fuori dal thread UI tramite `Task`/`Progress<T>`.
6. Elevazione: manifest `asInvoker`. Se non elevati, solo le azioni firewall chiamano `ShellExecute runas` sul medesimo exe con `--pending-action`; l'istanza normale si chiude e quella elevata esegue l'azione.
7. `AutoStartService`: Scheduled Task al logon `FolderWall-AutoStart`, `RunLevel Highest`, `LogonType Interactive`, argomenti `--autostart --minimized`.

## Gestione errori

- Scansione: errori di accesso/lettura per cartella o file → `ScanIssue` con gravità Error, log, il resto prosegue.
- Backend: ogni operazione su regola è in try/catch; errori accumulati in `Errors` e `Success=false`; C# convalida il risultato JSON e verifica lo stato finale.
- Avvio/eccezioni UI: `DispatcherUnhandledException` registra e mostra messaggio senza uscire.
- Log: file condiviso in lettura/scrittura, best-effort; export manuale.

## Dati

In `%LOCALAPPDATA%\FolderWall` oppure `data\` accanto all'exe se esiste `portable.flag`:
`settings.json`, `logs\FolderWall.log`, `engine\FirewallBackend.ps1`, `requests\`.

## Cosa non fa

Non crea regole generiche, non usa wildcard, non modifica profili firewall/registro/servizi, non blocca processi fuori dalla cartella, non è una sandbox. La verifica è configurazionale e non sostituisce una prova di traffico o un isolamento di rete.
