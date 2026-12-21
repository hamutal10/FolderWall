<img src="src/FolderWall.App/Assets/app-256.png" width="76" alt="FolderWall">

# FolderWall

Block inbound and outbound traffic for programs in a folder and its subfolders using Windows Firewall. The interface is in Italian.

[Scarica per Windows x64](https://github.com/hamutal10/FolderWall/releases/latest) · [Architettura](docs/ARCHITECTURE.md) · [Licenza MIT](LICENSE)

## Come si usa

1. Estrai lo ZIP in una cartella scrivibile riservata al tuo utente e apri `FolderWall.exe`. Il pacchetto include il runtime .NET.
2. Premi **Cambia cartella** e scegli la cartella di un programma. Controlla l'elenco dei file `.exe`, `.com` e `.scr` trovati anche nelle sottocartelle. La scansione ignora i collegamenti simbolici e le giunzioni incontrati.
3. Premi **Attiva blocco Internet** e autorizza la modifica come amministratore. Per ogni percorso FolderWall crea due regole nel gruppo `FolderWall`, una in ingresso e una in uscita.
4. Per ripristinare le connessioni o scegliere un'altra cartella, premi **Disattiva blocco Internet**. Fallo anche prima di eliminare l'app. Le regole restano attive quando chiudi la finestra o esci.

**Il blocco riguarda anche la rete locale.** Evita le cartelle di sistema e le radici dei dischi. Aggiornamenti, sincronizzazione e servizi di rete dei programmi selezionati possono interrompersi.

## Cosa copre il blocco

FolderWall gestisce una cartella alla volta. Mentre è in esecuzione monitora le modifiche e ripete la scansione periodicamente. Un file nuovo può comunicare prima che venga applicata la sua regola. I programmi esterni alla cartella, inclusi interpreti e servizi usati da altre applicazioni, possono ancora comunicare. La verifica controlla le regole e lo stato del firewall senza simulare traffico.

Richiede Windows 10 o 11 x64, Windows PowerShell con NetSecurity e Windows Firewall attivo. L'eseguibile è privo di firma digitale. Confronta il risultato di `Get-FileHash .\\FolderWall.exe` con SHA256SUMS.txt. Conserva la cartella portable in un percorso privato, soprattutto se abiliti l'avvio automatico con privilegi elevati.

## Compilazione e test

Su Windows con SDK .NET 8 (8.0.4xx), dalla radice del progetto esegui in PowerShell

```powershell
.\\scripts\\build.ps1
```

Lo script compila l'app WPF, esegue i test unitari e crea lo ZIP portable in `dist`. I test di integrazione sono separati e modificano temporaneamente il firewall. Eseguili soltanto in un ambiente Windows di prova con privilegi amministrativi.
