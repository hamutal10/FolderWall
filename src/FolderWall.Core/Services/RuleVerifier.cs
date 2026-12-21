using FolderWall.Core.Models;

namespace FolderWall.Core.Services;

public static class RuleVerifier
{
    public static VerificationReport Evaluate(IReadOnlyList<RuleSpec> expected, FirewallSnapshot snapshot)
    {
        var byName = snapshot.Rules
            .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var expectedNames = new HashSet<string>(expected.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
        var results = new List<RuleVerificationResult>(expected.Count);

        foreach (var spec in expected)
        {
            if (!byName.TryGetValue(spec.Name, out var matches) || matches.Count == 0)
            {
                results.Add(new RuleVerificationResult
                {
                    Expected = spec,
                    Health = RuleHealth.Missing,
                    Issues = ["Regola mancante."]
                });
                continue;
            }

            if (matches.Count > 1)
            {
                results.Add(new RuleVerificationResult
                {
                    Expected = spec,
                    Health = RuleHealth.Invalid,
                    Issues = [$"Trovate {matches.Count} regole con lo stesso nome; ne e attesa una sola."],
                    ActualRule = matches[0]
                });
                continue;
            }

            var actual = matches[0];
            var issues = Validate(spec, actual);
            results.Add(new RuleVerificationResult
            {
                Expected = spec,
                Health = issues.Count == 0 ? RuleHealth.Active : RuleHealth.Invalid,
                Issues = issues,
                ActualRule = actual
            });
        }

        var extra = snapshot.Rules
            .Where(r => !expectedNames.Contains(r.Name))
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var globalIssues = new List<string>();
        if (snapshot.ReadErrors.Count > 0)
        {
            globalIssues.AddRange(snapshot.ReadErrors.Select(e => $"Lettura regole incompleta: {e}"));
        }

        if (!snapshot.ServiceRunning)
        {
            globalIssues.Add("Il servizio Windows Defender Firewall (mpssvc) non risulta in esecuzione.");
        }

        var allProfilesEnabled = snapshot.Profiles.Count > 0 && snapshot.Profiles.All(p => p.Enabled);
        if (snapshot.Profiles.Count == 0)
        {
            globalIssues.Add("Stato dei profili del firewall non disponibile.");
        }
        else
        {
            foreach (var profile in snapshot.Profiles.Where(p => !p.Enabled))
            {
                globalIssues.Add($"Windows Firewall e disattivato per il profilo {profile.Name}: le regole non vengono applicate su quel profilo.");
            }
        }

        return new VerificationReport
        {
            Timestamp = snapshot.Timestamp,
            Rules = results,
            ExtraAppRules = extra,
            ConflictingAllowRules = snapshot.ConflictingAllowRules,
            Profiles = snapshot.Profiles,
            GlobalIssues = globalIssues,
            ExpectedRuleCount = expected.Count,
            MissingRuleCount = results.Count(r => r.Health == RuleHealth.Missing),
            InvalidRuleCount = results.Count(r => r.Health == RuleHealth.Invalid),
            AllProfilesEnabled = allProfilesEnabled,
            ServiceRunning = snapshot.ServiceRunning
        };
    }

    public static ApplyPlan BuildPlan(IReadOnlyList<RuleSpec> expected, FirewallSnapshot snapshot)
    {
        var report = Evaluate(expected, snapshot);
        var create = new List<RuleSpec>();
        var update = new List<RuleSpec>();

        foreach (var result in report.Rules)
        {
            switch (result.Health)
            {
                case RuleHealth.Missing:
                    create.Add(result.Expected);
                    break;
                case RuleHealth.Invalid:
                    update.Add(result.Expected);
                    break;
            }
        }

        var remove = report.ExtraAppRules
            .Select(r => r.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ApplyPlan
        {
            Create = create,
            Update = update,
            Remove = remove
        };
    }

    private static List<string> Validate(RuleSpec expected, FirewallRuleInfo actual)
    {
        var issues = new List<string>();

        if (!actual.Enabled)
        {
            issues.Add("Enabled non e True.");
        }

        if (!string.Equals(actual.Action, "Block", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add($"Azione errata: attesa Block, trovata '{actual.Action}'.");
        }

        if (!string.Equals(actual.Direction, expected.Direction.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            issues.Add($"Direzione errata: attesa {expected.Direction}, trovata '{actual.Direction}'.");
        }

        if (!string.Equals(actual.Group, expected.Group, StringComparison.OrdinalIgnoreCase))
        {
            issues.Add($"Gruppo errato: atteso {expected.Group}, trovato '{actual.Group}'.");
        }

        if (!IsProfileAny(actual.Profile))
        {
            issues.Add($"Profilo errato: atteso Any, trovato '{actual.Profile}'.");
        }

        if (!IsProtocolAny(actual.Protocol))
        {
            issues.Add($"Protocollo errato: atteso Any, trovato '{actual.Protocol}'.");
        }

        if (!PathsEqual(actual.Program, expected.ProgramPath))
        {
            issues.Add($"Percorso programma errato: atteso '{expected.ProgramPath}', trovato '{actual.Program}'.");
        }

        return issues;
    }

    private static bool PathsEqual(string? left, string? right)
    {
        static string Clean(string? value) => (value ?? string.Empty).Trim().Trim('"');
        return string.Equals(Clean(left), Clean(right), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsProtocolAny(string? protocol)
    {
        var value = (protocol ?? string.Empty).Trim();
        return value.Equals("Any", StringComparison.OrdinalIgnoreCase) || value == "256";
    }

    private static bool IsProfileAny(string? profile)
    {
        var value = (profile ?? string.Empty).Trim();
        if (value.Equals("Any", StringComparison.OrdinalIgnoreCase) || value == "2147483647" ||
            value.Equals("0x7FFFFFFF", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        var set = new HashSet<string>(parts, StringComparer.OrdinalIgnoreCase);
        return set.Contains("Domain") && set.Contains("Private") && set.Contains("Public");
    }
}
