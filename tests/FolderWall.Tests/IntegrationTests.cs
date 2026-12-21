using System.Text;
using FolderWall.Core.Models;
using FolderWall.Core.Services;

namespace FolderWall.Tests;

internal static class IntegrationTests
{
    public static IEnumerable<(string Name, Func<Task> Run)> All()
    {
        yield return ("Integrazione reale: creazione, idempotenza, aggiornamento, verifica, rimozione selettiva", RealFirewallLifecycleTest);
    }

    private static async Task RealFirewallLifecycleTest()
    {
        if (!Check.IsAdministrator())
        {
            throw new TestSkipException("Richiesti privilegi amministratore.");
        }

        using var temp = new TempDirectory("integration");
        var root = temp.Combine("root");
        var nested = Path.Combine(root, "sub", "deep");
        Directory.CreateDirectory(nested);
        var exe1 = Path.Combine(root, "probe-one.exe");
        var exe2 = Path.Combine(root, "sub", "probe-two.com");
        var exe3 = Path.Combine(nested, "probe-three.scr");
        var dummy = Encoding.ASCII.GetBytes("MZ-FolderWall-INTEGRATION-TEST-NOT-EXECUTED");
        await File.WriteAllBytesAsync(exe1, dummy);
        await File.WriteAllBytesAsync(exe2, dummy);
        await File.WriteAllBytesAsync(exe3, dummy);
        await File.WriteAllTextAsync(Path.Combine(root, "readme.txt"), "file non eseguibile");

        var paths = AppPaths.ForDirectory(temp.Combine("data"));
        paths.EnsureDirectories();
        using var logger = new AppLogger(Path.Combine(paths.LogDirectory, "integration.log"));
        var backend = new PowerShellFirewallBackend(paths);
        var group = "FolderWall_INTEGRATION_" + Guid.NewGuid().ToString("N")[..8];
        var service = new ProtectionService(backend, group);
        var scanner = new ExecutableScanner();
        var ruleCountBefore = 0;
        var baselineFingerprint = string.Empty;

        try
        {
            baselineFingerprint = await GetOtherRulesFingerprintAsync(group);

            var scan = await scanner.ScanAsync(root);
            Check.Equal(3, scan.Executables.Count, "Scansione reale: tre eseguibili");
            logger.Info($"Test integrazione: gruppo {group}, {scan.Executables.Count} eseguibili.");

            var first = await service.ActivateOrUpdateAsync(scan);
            logger.Info($"Prima attivazione: create={first.ApplyResult.Created}, aggiornate={first.ApplyResult.Updated}, rimosse={first.ApplyResult.Removed}, errori={first.ApplyResult.Errors.Count}.");
            var applyErrors = string.Join(" | ", first.ApplyResult.Errors.Select(e => $"{e.Operation} {e.Target}: {e.Message}"));
            Check.True(first.ApplyResult.Success, "Attivazione reale riuscita. Errori: " + applyErrors);
            Check.Equal(6, first.ApplyResult.Created, "Sei regole reali create");
            Check.Equal(0, first.ApplyResult.Errors.Count, "Nessun errore di creazione");
            Check.True(first.Verification.IsFullyProtected, "Verifica reale: protezione completa");
            Check.Equal(6, first.Verification.ActiveRuleCount, "Sei regole attive e conformi");
            Check.Equal(0, first.Verification.MissingRuleCount + first.Verification.InvalidRuleCount, "Nessuna regola mancante o non corretta (verifica esplicita)");

            var rawAfterFirst = await backend.InspectAsync(group, [], CancellationToken.None);
            ruleCountBefore = rawAfterFirst.Rules.Count;
            Check.Equal(6, ruleCountBefore, "Il firewall contiene esattamente sei regole del gruppo di test");
            Check.Equal(6, rawAfterFirst.Rules.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "Nomi regola univoci, nessun duplicato");
            Check.Equal(3, rawAfterFirst.Rules.Count(r => r.Direction.Equals("Inbound", StringComparison.OrdinalIgnoreCase)), "Tre regole INBOUND reali");
            Check.Equal(3, rawAfterFirst.Rules.Count(r => r.Direction.Equals("Outbound", StringComparison.OrdinalIgnoreCase)), "Tre regole OUTBOUND reali");
            Check.True(rawAfterFirst.Rules.All(r => r.Group == group && r.Action == "Block" && r.Enabled && r.Protocol == "Any" && r.Profile == "Any"), "Campi delle regole reali corretti");

            var fingerprintAfterApply = await GetOtherRulesFingerprintAsync(group);
            Check.Equal(baselineFingerprint, fingerprintAfterApply, "Nessuna regola estranea modificata durante la creazione");

            var second = await service.ActivateOrUpdateAsync(scan);
            Check.True(second.Plan.IsEmpty, "Seconda applicazione: piano vuoto");
            Check.Equal(0, second.ApplyResult.Created + second.ApplyResult.Updated + second.ApplyResult.Removed, "Nessuna scrittura o duplicato");
            var rawAfterSecond = await backend.InspectAsync(group, [], CancellationToken.None);
            Check.Equal(6, rawAfterSecond.Rules.Count, "Ancora esattamente sei regole dopo la seconda applicazione");

            var addedPath = Path.Combine(root, "sub", "nuovo.exe");
            await File.WriteAllBytesAsync(addedPath, dummy);
            var scanAdded = await scanner.ScanAsync(root);
            Check.Equal(4, scanAdded.Executables.Count, "Nuovo eseguibile visto dalla scansione");
            var added = await service.ActivateOrUpdateAsync(scanAdded);
            Check.Equal(2, added.Plan.Create.Count, "Il nuovo eseguibile richiede due regole");
            Check.Equal(2, added.ApplyResult.Created, "Due nuove regole reali create");
            Check.True(added.Verification.IsFullyProtected, "Verifica completa dopo aggiunta");
            Check.Equal(8, (await backend.InspectAsync(group, [], CancellationToken.None)).Rules.Count, "Otto regole dopo aggiunta");

            var outboundRule = added.ExpectedRules.First(r => r.Direction == RuleDirection.Outbound);
            var disable = RunPowerShell($"Set-NetFirewallRule -Name '{outboundRule.Name}' -Enabled False");
            Check.Equal(0, disable.ExitCode, "Disattivazione di prova di una regola: " + disable.StdErr);
            var tampered = await service.VerifyAsync(scanAdded);
            Check.Equal(1, tampered.InvalidRuleCount, "Regola disattivata rilevata dalla verifica reale");
            Check.False(tampered.IsFullyProtected, "Protezione non conforme dopo manomissione");
            var repaired = await service.ActivateOrUpdateAsync(scanAdded);
            Check.Equal(1, repaired.Plan.Update.Count, "Una regola da ripristinare");
            Check.Equal(1, repaired.ApplyResult.Updated, "Una regola reale ripristinata");
            Check.True(repaired.Verification.IsFullyProtected, "Protezione ripristinata dopo manomissione");

            File.Delete(exe2);
            var scanRemoved = await scanner.ScanAsync(root);
            Check.Equal(3, scanRemoved.Executables.Count, "Scansione dopo eliminazione di un eseguibile");
            var removed = await service.ActivateOrUpdateAsync(scanRemoved);
            Check.Equal(2, removed.Plan.Remove.Count, "Due regole obsolete da rimuovere");
            Check.Equal(2, removed.ApplyResult.Removed, "Due regole reali rimosse");
            Check.True(removed.Verification.IsFullyProtected, "Verifica completa dopo rimozione regole obsolete");
            Check.Equal(6, (await backend.InspectAsync(group, [], CancellationToken.None)).Rules.Count, "Sei regole residue");

            var deactivate = await service.DeactivateAsync();
            Check.True(deactivate.Success, "Disattivazione reale riuscita");
            Check.Equal(6, deactivate.Removed, "Rimosse tutte e sole le sei regole dell'applicazione");
            var rawAfterRemove = await backend.InspectAsync(group, [], CancellationToken.None);
            Check.Equal(0, rawAfterRemove.Rules.Count, "Nessuna regola residua del gruppo di test");

            var fingerprintAfterRemove = await GetOtherRulesFingerprintAsync(group);
            Check.Equal(baselineFingerprint, fingerprintAfterRemove, "Dopo la rimozione tutte le regole estranee sono identiche a prima del test");

            logger.Success("Test di integrazione reale superato.");
            Console.WriteLine("       " + baselineFingerprint);
        }
        finally
        {
            try
            {
                var cleanup = await backend.RemoveGroupAsync(group);
                if (cleanup.Removed > 0)
                {
                    Console.WriteLine($"       Cleanup: rimosse {cleanup.Removed} regole residue del gruppo di test.");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"       ATTENZIONE cleanup regole di test non riuscito: {ex.Message}");
            }
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) RunPowerShell(string command)
    {
        var systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        var powershell = Path.Combine(systemRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        return ProcessHelper.Run(powershell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command], 120_000);
    }

    private static async Task<string> GetOtherRulesFingerprintAsync(string excludedGroup)
    {
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $exclude = '{{excludedGroup}}'
            $rules = @(Get-NetFirewallRule -ErrorAction Stop | Where-Object { [string]$_.Group -ne $exclude } | Sort-Object Name)
            $appMap = @{}
            $portMap = @{}
            try {
                foreach ($f in @(Get-NetFirewallApplicationFilter -ErrorAction Stop)) { $appMap[[string]$f.InstanceID] = [string]$f.Program }
            } catch { }
            try {
                foreach ($f in @(Get-NetFirewallPortFilter -ErrorAction Stop)) { $portMap[[string]$f.InstanceID] = [string]$f.Protocol }
            } catch { }
            $lines = New-Object System.Collections.Generic.List[string]
            foreach ($r in $rules) {
                $id = [string]$r.InstanceID
                $program = ''
                $protocol = ''
                if ($appMap.ContainsKey($id)) { $program = $appMap[$id] } else { try { $program = [string]($r | Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue).Program } catch { } }
                if ($portMap.ContainsKey($id)) { $protocol = $portMap[$id] } else { try { $protocol = [string]($r | Get-NetFirewallPortFilter -ErrorAction SilentlyContinue).Protocol } catch { } }
                $lines.Add([string]::Join('|', @([string]$r.Name, [string]$r.DisplayName, [string]$r.Group, [string]$r.Enabled, [string]$r.Direction, [string]$r.Action, [string]$r.Profile, $program, $protocol, [string]$r.Description)))
            }
            $payload = [string]::Join("`n", $lines)
            $sha = [System.Security.Cryptography.SHA256]::Create()
            $hash = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($payload))
            Write-Output ('FolderWall_OUTSIDE_COUNT=' + $rules.Count)
            Write-Output ('FolderWall_OUTSIDE_HASH=' + [System.BitConverter]::ToString($hash).Replace('-', ''))
            """;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var result = await Task.Run(() =>
        {
            var systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
            var powershell = Path.Combine(systemRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            return ProcessHelper.Run(powershell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encoded], 300_000);
        });
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException("Impossibile calcolare l'impronta delle regole estranee: " + result.StdErr + " " + result.StdOut);
        }
        var count = result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(l => l.StartsWith("FolderWall_OUTSIDE_COUNT=", StringComparison.Ordinal))?.Split('=')[1].Trim();
        var hash = result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(l => l.StartsWith("FolderWall_OUTSIDE_HASH=", StringComparison.Ordinal))?.Split('=')[1].Trim();
        if (string.IsNullOrWhiteSpace(count) || string.IsNullOrWhiteSpace(hash))
        {
            throw new InvalidOperationException("Risposta impronta regole non valida: " + result.StdOut);
        }
        return $"Regole estranee: {count}; impronta SHA-256: {hash}";
    }
}
