using FolderWall.Core.Models;
using FolderWall.Core.Services;

namespace FolderWall.Tests;

internal sealed class InMemoryFirewallBackend : IFirewallBackend
{
    public List<FirewallRuleInfo> Rules { get; } = new();
    public List<FirewallRuleInfo> AllowConflicts { get; } = new();
    public List<FirewallProfileInfo> Profiles { get; } = new()
    {
        new FirewallProfileInfo { Name = "Domain", Enabled = true },
        new FirewallProfileInfo { Name = "Private", Enabled = true },
        new FirewallProfileInfo { Name = "Public", Enabled = true }
    };

    public bool ServiceRunning { get; set; } = true;
    public bool SimulateReadError { get; set; }
    public int ApplyCalls { get; private set; }
    public int RemoveCalls { get; private set; }
    public int InspectCalls { get; private set; }
    public List<BackendProgress> ProgressEvents { get; } = new();

    public Task<FirewallSnapshot> InspectAsync(
        string groupName,
        IReadOnlyCollection<string> protectedPrograms,
        CancellationToken cancellationToken = default)
    {
        InspectCalls++;
        var protectedSet = new HashSet<string>(protectedPrograms, StringComparer.OrdinalIgnoreCase);
        var result = new FirewallSnapshot
        {
            Rules = Rules
                .Where(r => string.Equals(r.Group, groupName, StringComparison.OrdinalIgnoreCase))
                .Select(Clone)
                .ToList(),
            Profiles = Profiles.Select(p => new FirewallProfileInfo { Name = p.Name, Enabled = p.Enabled }).ToList(),
            ConflictingAllowRules = AllowConflicts
                .Where(r => protectedSet.Contains(r.Program))
                .Select(Clone)
                .ToList(),
            ReadErrors = SimulateReadError ? ["Errore di lettura simulato."] : [],
            ServiceRunning = ServiceRunning,
            Timestamp = DateTimeOffset.Now
        };
        return Task.FromResult(result);
    }

    public Task<ApplyPlanResult> ApplyPlanAsync(
        string groupName,
        ApplyPlan plan,
        IProgress<BackendProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ApplyCalls++;
        var created = 0;
        var updated = 0;
        var removed = 0;
        var total = plan.TotalOperations;
        var done = 0;

        foreach (var spec in plan.Update)
        {
            var existing = Rules.FirstOrDefault(r =>
                string.Equals(r.Name, spec.Name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.Group, groupName, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                Rules.Add(FromSpec(spec));
                created++;
            }
            else
            {
                existing.DisplayName = spec.DisplayName;
                existing.Description = spec.Description;
                existing.Group = spec.Group;
                existing.Enabled = true;
                existing.Direction = spec.Direction.ToString();
                existing.Action = "Block";
                existing.Profile = "Any";
                existing.Protocol = "Any";
                existing.Program = spec.ProgramPath;
                updated++;
            }
            done++;
            progress?.Report(new BackendProgress { Phase = "Apply", Operation = "Update", Done = done, Total = total, Target = spec.Name });
        }

        foreach (var spec in plan.Create)
        {
            if (Rules.Any(r => string.Equals(r.Name, spec.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"Regola duplicata simulata: {spec.Name}");
            }
            Rules.Add(FromSpec(spec));
            created++;
            done++;
            progress?.Report(new BackendProgress { Phase = "Apply", Operation = "Create", Done = done, Total = total, Target = spec.Name });
        }

        foreach (var name in plan.Remove)
        {
            var existing = Rules.FirstOrDefault(r =>
                string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.Group, groupName, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                Rules.Remove(existing);
                removed++;
            }
            done++;
            progress?.Report(new BackendProgress { Phase = "Apply", Operation = "Remove", Done = done, Total = total, Target = name });
        }

        return Task.FromResult(new ApplyPlanResult
        {
            Success = true,
            Created = created,
            Updated = updated,
            Removed = removed,
            Errors = []
        });
    }

    public Task<RemoveGroupResult> RemoveGroupAsync(
        string groupName,
        IProgress<BackendProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        RemoveCalls++;
        var targets = Rules.Where(r => string.Equals(r.Group, groupName, StringComparison.OrdinalIgnoreCase)).ToList();
        var removed = 0;
        foreach (var rule in targets)
        {
            Rules.Remove(rule);
            removed++;
            progress?.Report(new BackendProgress { Phase = "Remove", Operation = "Remove", Done = removed, Total = targets.Count, Target = rule.Name });
        }
        return Task.FromResult(new RemoveGroupResult { Success = true, Removed = removed, Errors = [] });
    }

    public void SeedRule(
        string group,
        string name,
        string program,
        RuleDirection direction,
        string action = "Block",
        bool enabled = true,
        string profile = "Any",
        string protocol = "Any")
    {
        Rules.Add(new FirewallRuleInfo
        {
            Group = group,
            Name = name,
            DisplayName = name,
            Description = "Voce di test",
            Program = program,
            Direction = direction.ToString(),
            Action = action,
            Enabled = enabled,
            Profile = profile,
            Protocol = protocol
        });
    }

    public void ResetCounters()
    {
        ApplyCalls = 0;
        RemoveCalls = 0;
        InspectCalls = 0;
        ProgressEvents.Clear();
    }

    private static FirewallRuleInfo FromSpec(RuleSpec spec) => new()
    {
        Name = spec.Name,
        DisplayName = spec.DisplayName,
        Description = spec.Description,
        Group = spec.Group,
        Enabled = true,
        Direction = spec.Direction.ToString(),
        Action = "Block",
        Profile = "Any",
        Protocol = "Any",
        Program = spec.ProgramPath
    };

    private static FirewallRuleInfo Clone(FirewallRuleInfo r) => new()
    {
        Name = r.Name,
        DisplayName = r.DisplayName,
        Description = r.Description,
        Group = r.Group,
        Enabled = r.Enabled,
        Direction = r.Direction,
        Action = r.Action,
        Profile = r.Profile,
        Program = r.Program,
        Protocol = r.Protocol
    };
}
