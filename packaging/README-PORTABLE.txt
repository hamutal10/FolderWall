FolderWall 1.0.0 - VERSIONE PORTABLE
=====================================================

Requisiti
---------
- Windows 10 o Windows 11 a 64 bit.
- Privilegi di amministratore per creare, modificare o rimuovere regole del firewall.
- Nessuna installazione di .NET richiesta: il runtime e incluso nell'eseguibile.

Avvio
-----
1. Estrarre TUTTO il contenuto dello ZIP in una cartella scrivibile, per esempio:
   C:\Strumenti\FolderWall
   Non eseguire l'exe direttamente dallo ZIP.
2. Avviare FolderWall.exe con doppio clic.
3. Usa CAMBIA CARTELLA per scegliere la cartella di un programma.
   Evita le cartelle di sistema. Il blocco riguarda anche la rete locale.
4. Fare clic su ATTIVA BLOCCO INTERNET e approvare la richiesta UAC.

La cartella "data" accanto all'eseguibile contiene:
- logs\FolderWall.log : registro operazioni;
- settings.json                     : cartella scelta e preferenze;
- engine\FirewallBackend.ps1        : backend NetSecurity (estratto automaticamente);
- requests\                         : richieste temporanee, rimosse dopo l'uso.

La presenza del file "portable.flag" accanto all'eseguibile attiva questa
modalita portable. Per un'installazione normale usare scripts\install.ps1.

Sicurezza e limiti
------------------
- L'applicazione usa solo Windows Defender Firewall tramite i cmdlet NetSecurity
  e non modifica le regole che non appartengono al gruppo:
  FolderWall
- Non disattiva Windows Firewall, antivirus o protezioni di sistema.
- Le regole Block vengono create per INBOUND e OUTBOUND, profilo Any,
  protocollo Any, per ogni file .exe, .com, .scr trovato ricorsivamente.
- Il blocco riguarda gli eseguibili individuati. Servizi Windows, WebView2,
  DLL caricate in altri processi, script eseguiti da interpreti esterni e file
  copiati fuori dalla cartella NON sono coperti automaticamente.
- Con servizi che usano la rete locale, il blocco di
  INBOUND/OUTBOUND puo impedire il funzionamento: provare prima su un profilo
  o una macchina di test.
- L'eseguibile non e firmato digitalmente con un certificato commerciale:
  Windows SmartScreen potrebbe mostrare un avviso. Verificare l'hash SHA-256
  incluso nel pacchetto prima di eseguirlo.
- Il monitoraggio automatico e la rimozione del blocco richiedono privilegi
  amministratore; la GUI li richiede solo quando servono (elevazione UAC).

Guida completa, architettura e procedura di compilazione:
vedere README.md nella radice del progetto.
