using System.Security.Principal;
using System.Text.Json;
using FolderWall.Core.Models;
using FolderWall.Core.Services;

namespace FolderWall.Tests;

internal static class UnitTests
{
    public static IEnumerable<(string Name, Func<Task> Run)> All()
    {
        yield return ("RuleCatalog: nomi univoci, due direzioni, duplicati deduplicati", RuleCatalogTest);
        yield return ("RuleVerifier: stato completamente protetto", FullyProtectedTest);
        yield return ("RuleVerifier: regola mancante e piano di creazione", MissingRuleTest);
        yield return ("RuleVerifier: proprieta errate rilevate e piano di ripristino", InvalidPropertiesTest);
        yield return ("RuleVerifier: regola estranea nel gruppo e rimozione pianificata", ExtraRuleTest);
        yield return ("RuleVerifier: profili firewall disattivati", DisabledProfilesTest);
        yield return ("RuleVerifier: servizio mpssvc non attivo", ServiceStoppedTest);
        yield return ("RuleVerifier: regole Allow preesistenti segnalate come avviso", AllowConflictsTest);
        yield return ("ProtectionService: attiva, idempotenza, aggiornamento, rimozione selettiva", ProtectionLifecycleTest);
        yield return ("ExecutableScanner: ricorsione, estensioni, file nascosti, percorso lungo", ScannerRecursiveTest);
        yield return ("ExecutableScanner: collegamenti simbolici ignorati", ScannerSymlinkTest);
        yield return ("ExecutableScanner: errori di accesso a cartella e file, la scansione prosegue", ScannerAccessErrorTest);
        yield return ("ExecutableScanner: cartella inesistente", ScannerMissingFolderTest);
        yield return ("FolderMonitor: rileva un nuovo eseguibile in una sottocartella", FolderMonitorTest);
        yield return ("AppSettingsStore: salvataggio, ripristino e file corrotto", SettingsStoreTest);
        yield return ("AppLogger: scrittura su file ed esportazione", LoggerTest);
        yield return ("PowerShellFirewallBackend: errore senza privilegi restituito in modo gestito", BackendNonAdminTest);
    }

    private static async Task RuleCatalogTest()
    {
        const string root = @"C:\Program Files\Example Apps";
        var expected = RuleCatalog.BuildExpected(
            root,
            [@"C:\Program Files\Example Apps\Editor\Editor.exe", @"c:\program files\example apps\Editor\Editor.exe", @"C:\Program Files\Example Apps\Viewer\Viewer.exe"]);

        Check.Equal(4, expected.Count, "Due eseguibili unici x due direzioni");
        Check.Equal(4, expected.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "Nomi regola univoci");
        Check.Equal(2, expected.Count(r => r.Direction == RuleDirection.Inbound), "Regole INBOUND");
        Check.Equal(2, expected.Count(r => r.Direction == RuleDirection.Outbound), "Regole OUTBOUND");
        Check.True(expected.All(r => r.Group == FirewallConstants.GroupName), "Gruppo dedicato");
        Check.True(expected.All(r => r.Name.StartsWith("FolderWall_", StringComparison.Ordinal)), "Prefisso nomi");

        var again = RuleCatalog.BuildExpected(root, [@"C:\Program Files\Example Apps\Viewer\Viewer.exe"]);
        var firstAgain = RuleCatalog.BuildExpected(root, [@"C:\Program Files\Example Apps\Viewer\Viewer.exe"]);
        Check.Equal(2, again.Count, "Un eseguibile produce due regole");
        Check.True(firstAgain.All(a => again.Any(b => b.Name == a.Name && b.Direction == a.Direction)), "Nomi deterministici");
        await Task.CompletedTask;
    }

    private static (string Root, string[] Exes, IReadOnlyList<RuleSpec> Expected, FirewallSnapshot Snapshot) CreateValid()
    {
        const string root = @"C:\Program Files\Example Apps";
        var exes = new[] { root + @"\Editor\Editor.exe", root + @"\Viewer\Viewer.exe" };
        var expected = RuleCatalog.BuildExpected(root, exes);
        var snapshot = new FirewallSnapshot
        {
            Rules = expected.Select(ToRule).ToList(),
            Profiles =
            [
                new FirewallProfileInfo { Name = "Domain", Enabled = true },
                new FirewallProfileInfo { Name = "Private", Enabled = true },
                new FirewallProfileInfo { Name = "Public", Enabled = true }
            ],
            ServiceRunning = true
        };
        return (root, exes, expected, snapshot);
    }

    private static FirewallRuleInfo ToRule(RuleSpec spec) => new()
    {
        Name = spec.Name,
        DisplayName = spec.DisplayName,
        Description = spec.Description,
        Group = spec.Group,
        Program = spec.ProgramPath,
        Direction = spec.Direction.ToString(),
        Action = "Block",
        Enabled = true,
        Profile = "Any",
        Protocol = "Any"
    };

    private static Task FullyProtectedTest()
    {
        var (_, _, expected, snapshot) = CreateValid();
        var report = RuleVerifier.Evaluate(expected, snapshot);
        Check.True(report.IsFullyProtected, "La protezione deve risultare completa");
        Check.Equal(4, report.ActiveRuleCount, "Regole attive");
        Check.Equal(0, report.MissingRuleCount, "Nessuna mancante");
        Check.Equal(0, report.InvalidRuleCount, "Nessuna non corretta");
        Check.True(report.AllProfilesEnabled, "Tutti i profili attivi");
        Check.True(report.ServiceRunning, "Servizio attivo");
        Check.True(RuleVerifier.BuildPlan(expected, snapshot).IsEmpty, "Piano vuoto per stato conforme");
        return Task.CompletedTask;
    }

    private static Task MissingRuleTest()
    {
        var (_, _, expected, snapshot) = CreateValid();
        var reduced = new FirewallSnapshot
        {
            Rules = snapshot.Rules.Skip(1).ToList(),
            Profiles = snapshot.Profiles,
            ServiceRunning = true
        };
        var report = RuleVerifier.Evaluate(expected, reduced);
        Check.Equal(1, report.MissingRuleCount, "Una regola mancante");
        Check.Equal(RuleHealth.Missing, report.Rules.Single(r => r.Health == RuleHealth.Missing).Health, "Stato Missing");
        Check.False(report.IsFullyProtected, "Protezione incompleta");
        var plan = RuleVerifier.BuildPlan(expected, reduced);
        Check.Equal(1, plan.Create.Count, "Una regola da creare");
        Check.Equal(0, plan.Update.Count, "Nessuna da aggiornare");
        Check.Equal(0, plan.Remove.Count, "Nessuna da rimuovere");
        return Task.CompletedTask;
    }

    private static Task InvalidPropertiesTest()
    {
        var (_, _, expected, baseSnapshot) = CreateValid();
        var corruptions = new List<(string Name, Action<FirewallRuleInfo> Corrupt)>
        {
            ("Enabled", r => r.Enabled = false),
            ("Action", r => r.Action = "Allow"),
            ("Direction", r => r.Direction = r.Direction == "Inbound" ? "Outbound" : "Inbound"),
            ("Profile", r => r.Profile = "Domain"),
            ("Protocol", r => r.Protocol = "TCP"),
            ("Program", r => r.Program = @"C:\Altro\programma.exe"),
            ("Group", r => r.Group = "ALTRO_GRUPPO")
        };

        foreach (var (name, corrupt) in corruptions)
        {
            var rules = baseSnapshot.Rules.Select(r => ToRule(expected.First(e => e.Name == r.Name))).ToList();
            corrupt(rules[0]);
            var snapshot = new FirewallSnapshot { Rules = rules, Profiles = baseSnapshot.Profiles, ServiceRunning = true };
            var report = RuleVerifier.Evaluate(expected, snapshot);
            Check.Equal(1, report.InvalidRuleCount, $"Regola non corretta per {name}");
            Check.Equal(RuleHealth.Invalid, report.Rules[0].Health, $"Stato Invalid per {name}");
            Check.True(report.Rules[0].Issues.Count > 0, $"Motivazione presente per {name}");
            Check.False(report.IsFullyProtected, $"Protezione non completa per {name}");
            var plan = RuleVerifier.BuildPlan(expected, snapshot);
            Check.Equal(1, plan.Update.Count, $"Una regola da ripristinare per {name}");
            Check.Equal(0, plan.Create.Count, $"Nessuna da creare per {name}");
        }
        return Task.CompletedTask;
    }

    private static Task ExtraRuleTest()
    {
        var (root, _, expected, snapshot) = CreateValid();
        var rules = snapshot.Rules.ToList();
        rules.Add(new FirewallRuleInfo
        {
            Name = "FolderWall_OBSOLETA",
            DisplayName = "Regola obsoleta",
            Group = FirewallConstants.GroupName,
            Program = root + @"\Vecchio.exe",
            Direction = "Outbound",
            Action = "Block",
            Enabled = true,
            Profile = "Any",
            Protocol = "Any"
        });
        var withExtra = new FirewallSnapshot { Rules = rules, Profiles = snapshot.Profiles, ServiceRunning = true };
        var report = RuleVerifier.Evaluate(expected, withExtra);
        Check.Equal(1, report.ExtraAppRuleCount, "Una regola estranea al gruppo");
        Check.Equal(4, report.ActiveRuleCount, "Le regole previste restano valide");
        Check.False(report.IsFullyProtected, "Regola obsoleta da rimuovere");
        var plan = RuleVerifier.BuildPlan(expected, withExtra);
        Check.Equal(1, plan.Remove.Count, "Una regola da rimuovere");
        Check.Equal("FolderWall_OBSOLETA", plan.Remove[0], "Nome regola obsoleta");
        Check.Equal(0, plan.Create.Count + plan.Update.Count, "Nessuna altra modifica");
        return Task.CompletedTask;
    }

    private static Task DisabledProfilesTest()
    {
        var (_, _, expected, snapshot) = CreateValid();
        snapshot = new FirewallSnapshot
        {
            Rules = snapshot.Rules,
            Profiles = [new FirewallProfileInfo { Name = "Domain", Enabled = true }, new FirewallProfileInfo { Name = "Private", Enabled = false }, new FirewallProfileInfo { Name = "Public", Enabled = true }],
            ServiceRunning = true
        };
        var report = RuleVerifier.Evaluate(expected, snapshot);
        Check.False(report.AllProfilesEnabled, "Profilo Private disattivato");
        Check.True(report.GlobalIssues.Any(i => i.Contains("Private", StringComparison.OrdinalIgnoreCase)), "Problema globale sul profilo");
        Check.False(report.IsFullyProtected, "Regole non funzionanti su un profilo");
        return Task.CompletedTask;
    }

    private static Task ServiceStoppedTest()
    {
        var (_, _, expected, snapshot) = CreateValid();
        snapshot = new FirewallSnapshot { Rules = snapshot.Rules, Profiles = snapshot.Profiles, ServiceRunning = false };
        var report = RuleVerifier.Evaluate(expected, snapshot);
        Check.False(report.ServiceRunning, "Servizio non attivo");
        Check.True(report.GlobalIssues.Any(i => i.Contains("mpssvc", StringComparison.OrdinalIgnoreCase)), "Problema globale mpssvc");
        Check.False(report.IsFullyProtected, "Protezione non funzionante senza servizio");
        return Task.CompletedTask;
    }

    private static Task AllowConflictsTest()
    {
        var (_, exes, expected, snapshot) = CreateValid();
        var withConflict = new FirewallSnapshot
        {
            Rules = snapshot.Rules,
            Profiles = snapshot.Profiles,
            ServiceRunning = true,
            ConflictingAllowRules =
            [
                new FirewallRuleInfo
                {
                    Name = "ALLOW_ESISTENTE",
                    Group = "ALTRO",
                    Program = exes[0],
                    Direction = "Outbound",
                    Action = "Allow",
                    Enabled = true,
                    Profile = "Any",
                    Protocol = "Any"
                }
            ]
        };
        var report = RuleVerifier.Evaluate(expected, withConflict);
        Check.Equal(1, report.ConflictingAllowRuleCount, "Regola Allow segnalata");
        Check.True(report.IsFullyProtected, "Un Allow ordinario non annulla il Block esplicito");
        return Task.CompletedTask;
    }

    private static async Task ProtectionLifecycleTest()
    {
        using var temp = new TempDirectory("protection");
        var root = temp.Combine("root");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        await File.WriteAllTextAsync(Path.Combine(root, "a.exe"), "MZ-test");
        await File.WriteAllTextAsync(Path.Combine(root, "sub", "b.exe"), "MZ-test");

        var scanner = new ExecutableScanner();
        var backend = new InMemoryFirewallBackend();
        var group = "FolderWall_TEST_" + Guid.NewGuid().ToString("N")[..8];
        var service = new ProtectionService(backend, group);
        const string otherGroup = "ALTRO_GRUPPO";
        const string sentinelProgram = @"C:\Windows\System32\notepad.exe";
        backend.SeedRule(otherGroup, "SENTINEL_ALTRO", sentinelProgram, RuleDirection.Outbound);
        backend.SeedRule(group, "FolderWall_OBSOLETA", @"C:\Vecchio\old.exe", RuleDirection.Inbound);

        var scan = scanner.Scan(root);
        Check.Equal(2, scan.Executables.Count, "Due eseguibili iniziali");
        var first = await service.ActivateOrUpdateAsync(scan);
        Check.True(first.ApplyResult.Success, "Prima attivazione riuscita");
        Check.Equal(4, first.Plan.Create.Count, "Quattro regole create");
        Check.Equal(1, first.Plan.Remove.Count, "Una regola obsoleta rimossa");
        Check.Equal(4, first.ApplyResult.Created, "Created riportato");
        Check.Equal(1, first.ApplyResult.Removed, "Removed riportato");
        Check.True(first.Verification.IsFullyProtected, "Verifica completa dopo attivazione");
        Check.Equal(4, first.Verification.ActiveRuleCount, "Quattro regole attive");
        Check.True(
            backend.Rules.Where(r => r.Group == group).GroupBy(r => r.Program, StringComparer.OrdinalIgnoreCase).All(g => g.Count() == 2),
            "Due regole (INBOUND e OUTBOUND) per ogni eseguibile");
        Check.Equal(4, backend.Rules.Count(r => r.Group == group), "Quattro regole nel gruppo di test");
        Check.True(backend.Rules.Any(r => r.Name == "SENTINEL_ALTRO" && r.Program == sentinelProgram), "Regola di altro gruppo intatta");
        Check.False(backend.Rules.Any(r => r.Group == group && r.Name == "FolderWall_OBSOLETA"), "Regola obsoleta del gruppo rimossa");

        backend.ResetCounters();
        var second = await service.ActivateOrUpdateAsync(scan);
        Check.True(second.Plan.IsEmpty, "Seconda esecuzione: piano vuoto");
        Check.Equal(0, backend.ApplyCalls, "Nessuna scrittura quando lo stato e conforme");
        Check.Equal(4, backend.Rules.Count(r => r.Group == group), "Nessun duplicato dopo seconda esecuzione");

        await File.WriteAllTextAsync(Path.Combine(root, "sub", "c.scr"), "MZ-test");
        var scanAdded = scanner.Scan(root);
        Check.Equal(3, scanAdded.Executables.Count, "Nuovo eseguibile rilevato dalla scansione");
        var added = await service.ActivateOrUpdateAsync(scanAdded);
        Check.Equal(2, added.Plan.Create.Count, "Due regole per il nuovo eseguibile");
        Check.Equal(2, added.ApplyResult.Created, "Due regole create");
        Check.Equal(6, backend.Rules.Count(r => r.Group == group), "Sei regole dopo aggiunta");

        var outboundToBreak = backend.Rules.First(r => r.Group == group && r.Direction == "Outbound");
        outboundToBreak.Enabled = false;
        var tampered = await service.VerifyAsync(scanAdded);
        Check.Equal(1, tampered.InvalidRuleCount, "Regola disattivata rilevata");
        Check.False(tampered.IsFullyProtected, "Protezione non conforme dopo manomissione");
        var repaired = await service.ActivateOrUpdateAsync(scanAdded);
        Check.Equal(1, repaired.Plan.Update.Count, "Una regola da ripristinare");
        Check.Equal(1, repaired.ApplyResult.Updated, "Una regola ripristinata");
        Check.True(repaired.Verification.IsFullyProtected, "Protezione ripristinata");

        backend.AllowConflicts.Add(new FirewallRuleInfo
        {
            Name = "ALLOW_ESTERNA",
            Group = "ALTRO",
            Program = scanAdded.Executables[0].FullPath,
            Direction = "Outbound",
            Action = "Allow",
            Enabled = true,
            Profile = "Any",
            Protocol = "Any"
        });
        var conflictReport = await service.VerifyAsync(scanAdded);
        Check.Equal(1, conflictReport.ConflictingAllowRuleCount, "Allow esterna segnalata");
        Check.True(conflictReport.IsFullyProtected, "Il blocco esplicito resta valido");

        File.Delete(Path.Combine(root, "sub", "b.exe"));
        var scanRemoved = scanner.Scan(root);
        var removed = await service.ActivateOrUpdateAsync(scanRemoved);
        Check.Equal(2, removed.Plan.Remove.Count, "Due regole obsolete da rimuovere");
        Check.Equal(2, removed.ApplyResult.Removed, "Due regole rimosse");
        Check.Equal(4, backend.Rules.Count(r => r.Group == group), "Quattro regole residue");
        Check.True(removed.Verification.IsFullyProtected, "Protezione ancora completa dopo rimozione eseguibile");

        var deactivate = await service.DeactivateAsync();
        Check.True(deactivate.Success, "Disattivazione riuscita");
        Check.Equal(4, deactivate.Removed, "Rimosse tutte e sole le quattro regole dell'app");
        Check.Equal(0, backend.Rules.Count(r => r.Group == group), "Nessuna regola del gruppo residua");
        Check.True(backend.Rules.Any(r => r.Group == otherGroup && r.Name == "SENTINEL_ALTRO" && r.Program == sentinelProgram), "Regola estranea ancora presente e invariata");
    }

    private static async Task ScannerRecursiveTest()
    {
        using var temp = new TempDirectory("scanner");
        var root = temp.Combine("root");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "sub", "deep1", "deep2"));
        await File.WriteAllTextAsync(Path.Combine(root, "a.exe"), "x");
        await File.WriteAllTextAsync(Path.Combine(root, "sub", "b.COM"), "x");
        await File.WriteAllTextAsync(Path.Combine(root, "sub", "deep1", "deep2", "c.Scr"), "x");
        await File.WriteAllTextAsync(Path.Combine(root, "ignore.txt"), "x");
        await File.WriteAllTextAsync(Path.Combine(root, "fake.exe.bak"), "x");
        await File.WriteAllTextAsync(Path.Combine(root, "library.dll"), "x");
        var hidden = Path.Combine(root, "hidden.exe");
        await File.WriteAllTextAsync(hidden, "x");
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);

        var longDirectory = root;
        var part = 0;
        while (longDirectory.Length < 310)
        {
            longDirectory = Path.Combine(longDirectory, new string((char)('a' + (part++ % 26)), 28));
        }
        Directory.CreateDirectory(@"\\?\" + longDirectory);
        var longFile = Path.Combine(longDirectory, "long.exe");
        await File.WriteAllTextAsync(@"\\?\" + longFile, "x");
        Check.True(longFile.Length > 260, "Percorso di test realmente oltre MAX_PATH");

        try
        {
            var result = await new ExecutableScanner().ScanAsync(root);
            var names = result.Executables.Select(e => e.FileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            Check.Equal(5, names.Count, "Cinque eseguibili (.exe/.com/.scr, incluso nascosto e percorso lungo)");
            Check.True(names.Contains("a.exe") && names.Contains("b.COM") && names.Contains("c.Scr"), "Tutte le estensioni e profondita");
            Check.True(names.Contains("hidden.exe"), "File nascosto e di sistema incluso");
            Check.True(names.Contains("long.exe"), "Percorso lungo incluso");
            Check.False(names.Contains("ignore.txt") || names.Contains("fake.exe.bak") || names.Contains("library.dll"), "File non eseguibili esclusi");
            Check.Equal(0, result.ErrorCount, "Nessun errore di scansione");
            Check.Equal(result.Executables.Count, result.Executables.Select(e => e.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "Nessun duplicato");
            Check.True(result.Executables.All(e => Path.IsPathFullyQualified(e.FullPath)), "Percorsi assoluti");
        }
        finally
        {
            try { Directory.Delete(@"\\?\" + root, recursive: true); } catch { }
        }
    }

    private static async Task ScannerSymlinkTest()
    {
        using var temp = new TempDirectory("symlink");
        var root = temp.Combine("root");
        var outside = temp.Combine("outside");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(root, "inside.exe"), "x");
        await File.WriteAllTextAsync(Path.Combine(outside, "outside.exe"), "x");

        var fileLink = Path.Combine(root, "collegamento.exe");
        var dirLink = Path.Combine(root, "cartella-collegata");
        var createdFileLink = false;
        var createdDirLink = false;
        try
        {
            File.CreateSymbolicLink(fileLink, Path.Combine(outside, "outside.exe"));
            createdFileLink = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            // Creazione link non consentita in questo ambiente.
        }
        try
        {
            Directory.CreateSymbolicLink(dirLink, outside);
            createdDirLink = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            // Creazione link non consentita in questo ambiente.
        }

        if (!createdDirLink)
        {
            // Un junction non richiede il privilegio di creazione dei collegamenti simbolici.
            var junction = ProcessHelper.Run("cmd.exe", ["/c", "mklink", "/J", dirLink, outside]);
            createdDirLink = junction.ExitCode == 0 && Directory.Exists(dirLink);
        }

        if (!createdFileLink && !createdDirLink)
        {
            throw new TestSkipException("Creazione di collegamenti simbolici non consentita in questo ambiente (privilegio/Developer Mode).");
        }

        try
        {
            var result = await new ExecutableScanner().ScanAsync(root);
            Check.Equal(1, result.Executables.Count, "Solo l'eseguibile reale dentro la radice");
            Check.Equal("inside.exe", result.Executables[0].FileName, "L'eseguibile esterno non viene incluso");
            Check.True(result.Executables.All(e => !e.FullPath.Contains("outside", StringComparison.OrdinalIgnoreCase)), "Nessun target esterno");
            Check.True(result.Issues.Any(i => i.Severity == ScanIssueSeverity.Warning), "Collegamenti segnalati come avvisi");
            Check.Equal(0, result.ErrorCount, "I collegamenti ignorati non sono errori fatali");
        }
        finally
        {
            try { if (createdFileLink) File.Delete(fileLink); } catch { }
            try { if (createdDirLink) Directory.Delete(dirLink); } catch { }
        }
    }

    private static async Task ScannerAccessErrorTest()
    {
        using var temp = new TempDirectory("access");
        var root = temp.Combine("root");
        var locked = Path.Combine(root, "locked");
        Directory.CreateDirectory(locked);
        await File.WriteAllTextAsync(Path.Combine(root, "visible.exe"), "x");
        await File.WriteAllTextAsync(Path.Combine(locked, "secret.exe"), "x");
        var unreadable = Path.Combine(root, "unreadable.exe");
        await File.WriteAllTextAsync(unreadable, "x");

        var scanner = new FailingPathScanner(locked, unreadable);
        var result = await scanner.ScanAsync(root);
        Check.True(result.Executables.Any(e => e.FileName == "visible.exe"), "La scansione prosegue sugli elementi accessibili");
        Check.False(result.Executables.Any(e => e.FileName == "secret.exe"), "Il contenuto della cartella non leggibile non viene elencato");
        Check.False(result.Executables.Any(e => e.FileName == "unreadable.exe"), "Il file con attributi non leggibili non interrompe la scansione");
        Check.True(result.Issues.Any(i => i.Severity == ScanIssueSeverity.Error && i.Path.Equals(locked, StringComparison.OrdinalIgnoreCase)), "L'errore sulla cartella viene registrato");
        Check.True(result.Issues.Any(i => i.Severity == ScanIssueSeverity.Error && i.Path.Equals(unreadable, StringComparison.OrdinalIgnoreCase)), "L'errore sul file viene registrato");
        Check.Equal(2, result.ErrorCount, "Il contatore errori include entrambi i problemi");
    }

    private sealed class FailingPathScanner : ExecutableScanner
    {
        private readonly string _deniedDirectory;
        private readonly string _unreadableFile;

        public FailingPathScanner(string deniedDirectory, string unreadableFile)
        {
            _deniedDirectory = Path.GetFullPath(deniedDirectory);
            _unreadableFile = Path.GetFullPath(unreadableFile);
        }

        protected override IEnumerable<string> EnumerateFileSystemEntries(string path)
        {
            if (Normalize(path).Equals(_deniedDirectory, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("Accesso negato simulato alla cartella.");
            }
            return base.EnumerateFileSystemEntries(path);
        }

        protected override FileAttributes GetAttributes(string path)
        {
            if (Normalize(path).Equals(_unreadableFile, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("Accesso negato simulato al file.");
            }
            return base.GetAttributes(path);
        }

        private static string Normalize(string path) =>
            (path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static async Task ScannerMissingFolderTest()
    {
        using var temp = new TempDirectory("missing");
        var missing = temp.Combine("non-esiste");
        await Check.ThrowsAsync<DirectoryNotFoundException>(
            () => new ExecutableScanner().ScanAsync(missing),
            "Cartella inesistente deve generare DirectoryNotFoundException");
    }

    private static async Task FolderMonitorTest()
    {
        using var temp = new TempDirectory("monitor");
        var root = temp.Combine("root");
        Directory.CreateDirectory(root);
        using var monitor = new FolderMonitor(TimeSpan.FromMilliseconds(120));
        var signal = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.ChangeDetected += reason => signal.TrySetResult(reason);
        monitor.Start(root);
        Check.True(monitor.IsRunning, "Monitor attivo");
        await Task.Delay(150);

        var newDirectory = Directory.CreateDirectory(Path.Combine(root, "nuova-sottocartella")).FullName;
        await File.WriteAllTextAsync(Path.Combine(newDirectory, "nuovo.exe"), "MZ");

        var completed = await Task.WhenAny(signal.Task, Task.Delay(5000));
        Check.True(ReferenceEquals(completed, signal.Task), "FileSystemWatcher deve rilevare il nuovo eseguibile entro 5 secondi");
        var reason = await signal.Task;
        Check.True(reason.Length > 0, "Motivo della variazione presente");
        monitor.Stop();
        Check.False(monitor.IsRunning, "Monitor fermato");

        var scan = await new ExecutableScanner().ScanAsync(root);
        Check.True(scan.Executables.Any(e => e.FileName == "nuovo.exe"), "La scansione successiva trova il nuovo eseguibile");
    }

    private static Task SettingsStoreTest()
    {
        using var temp = new TempDirectory("settings");
        var path = temp.Combine("settings.json");
        var store = new AppSettingsStore(path);
        var initial = store.Load();
        Check.Equal(FirewallConstants.DefaultProtectedFolder, initial.ProtectedFolder, "Cartella predefinita");
        Check.False(initial.ProtectionRequested, "Protezione non richiesta di default");
        Check.Equal(300, initial.PeriodicScanSeconds, "Intervallo predefinito");

        initial.ProtectedFolder = temp.Combine("cartella");
        initial.ProtectionRequested = true;
        initial.AutoStartRequested = true;
        initial.PeriodicScanSeconds = 45;
        store.Save(initial);
        var loaded = new AppSettingsStore(path).Load();
        Check.Equal(initial.ProtectedFolder, loaded.ProtectedFolder, "Cartella ripristinata");
        Check.True(loaded.ProtectionRequested, "Protezione ripristinata");
        Check.True(loaded.AutoStartRequested, "Avvio automatico ripristinato");
        Check.Equal(45, loaded.PeriodicScanSeconds, "Intervallo ripristinato");

        File.WriteAllText(path, "{ json non valido");
        var recovered = store.Load();
        Check.Equal(FirewallConstants.DefaultProtectedFolder, recovered.ProtectedFolder, "File corrotto: default sicuri");
        Check.True(File.Exists(path + ".invalid"), "Copia del file corrotto conservata");
        return Task.CompletedTask;
    }

    private static Task LoggerTest()
    {
        using var temp = new TempDirectory("logger");
        var logPath = temp.Combine("logs", "test.log");
        var exportPath = temp.Combine("export.txt");
        LogEntry? captured = null;
        using (var logger = new AppLogger(logPath))
        {
            logger.EntryWritten += entry => captured = entry;
            logger.Info("Operazione di test");
            logger.Error("Errore di test");
            logger.ExportTo(exportPath);
            Check.True(captured is not null, "Evento del logger notificato");
            Check.True(File.Exists(logPath), "File di log creato");
            var text = ReadShared(logPath);
            Check.Contains("Operazione di test", text, "Messaggio INFO nel file");
            Check.Contains("Errore di test", text, "Messaggio ERRORE nel file");
            Check.True(ReadShared(exportPath).Contains("Operazione di test", StringComparison.Ordinal), "Log esportato");
        }
        return Task.CompletedTask;
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static async Task BackendNonAdminTest()
    {
        if (Check.IsAdministrator())
        {
            throw new TestSkipException("Il test negativo senza privilegi non si applica a una sessione elevata.");
        }

        using var temp = new TempDirectory("backend");
        var paths = AppPaths.ForDirectory(temp.Combine("data"));
        var backend = new PowerShellFirewallBackend(paths);
        var ex = await Check.ThrowsAsync<FirewallBackendException>(
            () => backend.InspectAsync("FolderWall_TEST_NONADMIN", []),
            "Senza privilegi il backend deve restituire un errore gestito");
        Check.True(ex.Message.Length > 0, "Messaggio di errore backend presente");
        Check.True(File.Exists(paths.EngineScriptPath), "Script backend estratto nella cartella dati");
        Check.Equal(0, Directory.GetFiles(paths.RequestDirectory).Length, "File di richiesta temporaneo eliminato");
    }
}
