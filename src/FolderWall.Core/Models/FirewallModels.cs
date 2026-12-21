namespace FolderWall.Core.Models;

public static class FirewallConstants
{
    public const string DefaultProtectedFolder = "";
    public const string GroupName = "FolderWall";
    public const string RuleNamePrefix = "FolderWall";
    public const string DisplayNamePrefix = "FolderWall";
    public const string AutoStartTaskName = "FolderWall-AutoStart";
    public const string ProductName = "FolderWall";

    public static readonly string[] ExecutableExtensions = [".exe", ".com", ".scr"];
}

public enum RuleDirection
{
    Inbound,
    Outbound
}

public enum RuleHealth
{
    Unknown,
    Active,
    Missing,
    Invalid,
    Error
}

public sealed record ExecutableEntry(string FullPath, string FileName);

public enum ScanIssueSeverity
{
    Info,
    Warning,
    Error
}

public sealed record ScanIssue(string Path, string Message, ScanIssueSeverity Severity);

public sealed class ScanProgress
{
    public long ItemsSeen { get; init; }
    public int ExecutablesFound { get; init; }
    public string CurrentDirectory { get; init; } = string.Empty;
}

public sealed class ScanResult
{
    public required string RootPath { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
    public required IReadOnlyList<ExecutableEntry> Executables { get; init; }
    public required IReadOnlyList<ScanIssue> Issues { get; init; }
    public long ItemsSeen { get; init; }
    public TimeSpan Duration { get; init; }

    public int ErrorCount => Issues.Count(i => i.Severity == ScanIssueSeverity.Error);
    public int WarningCount => Issues.Count(i => i.Severity == ScanIssueSeverity.Warning);
    public bool IsComplete => ErrorCount == 0;
}

public sealed record RuleSpec(
    string Name,
    string DisplayName,
    string Group,
    string Description,
    string ProgramPath,
    RuleDirection Direction);

public sealed class FirewallRuleInfo
{
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public string Direction { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Profile { get; set; } = string.Empty;
    public string Program { get; set; } = string.Empty;
    public string Protocol { get; set; } = string.Empty;
}

public sealed class FirewallProfileInfo
{
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; }
}

public sealed class FirewallSnapshot
{
    public IReadOnlyList<FirewallRuleInfo> Rules { get; init; } = [];
    public IReadOnlyList<FirewallProfileInfo> Profiles { get; init; } = [];
    public IReadOnlyList<FirewallRuleInfo> ConflictingAllowRules { get; init; } = [];
    public IReadOnlyList<string> ReadErrors { get; init; } = [];
    public bool ServiceRunning { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
}

public sealed class RuleVerificationResult
{
    public required RuleSpec Expected { get; init; }
    public RuleHealth Health { get; init; }
    public IReadOnlyList<string> Issues { get; init; } = [];
    public FirewallRuleInfo? ActualRule { get; init; }
}

public sealed class VerificationReport
{
    public DateTimeOffset Timestamp { get; init; }
    public IReadOnlyList<RuleVerificationResult> Rules { get; init; } = [];
    public IReadOnlyList<FirewallRuleInfo> ExtraAppRules { get; init; } = [];
    public IReadOnlyList<FirewallRuleInfo> ConflictingAllowRules { get; init; } = [];
    public IReadOnlyList<FirewallProfileInfo> Profiles { get; init; } = [];
    public IReadOnlyList<string> GlobalIssues { get; init; } = [];
    public int ExpectedRuleCount { get; init; }
    public int MissingRuleCount { get; init; }
    public int InvalidRuleCount { get; init; }
    public bool AllProfilesEnabled { get; init; }
    public bool ServiceRunning { get; init; }

    public int ActiveRuleCount => Rules.Count(r => r.Health == RuleHealth.Active);
    public int ExtraAppRuleCount => ExtraAppRules.Count;
    public int ConflictingAllowRuleCount => ConflictingAllowRules.Count;

    public bool IsFullyProtected =>
        ExpectedRuleCount > 0 &&
        MissingRuleCount == 0 &&
        InvalidRuleCount == 0 &&
        ExtraAppRuleCount == 0 &&
        AllProfilesEnabled &&
        ServiceRunning &&
        GlobalIssues.Count == 0;
}

public sealed class ApplyPlan
{
    public IReadOnlyList<RuleSpec> Create { get; init; } = [];
    public IReadOnlyList<RuleSpec> Update { get; init; } = [];
    public IReadOnlyList<string> Remove { get; init; } = [];

    public int TotalOperations => Create.Count + Update.Count + Remove.Count;
    public bool IsEmpty => TotalOperations == 0;
}

public sealed class FirewallOperationError
{
    public string Operation { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public sealed class ApplyPlanResult
{
    public bool Success { get; init; }
    public int Created { get; init; }
    public int Updated { get; init; }
    public int Removed { get; init; }
    public IReadOnlyList<FirewallOperationError> Errors { get; init; } = [];
}

public sealed class RemoveGroupResult
{
    public bool Success { get; init; }
    public int Removed { get; init; }
    public IReadOnlyList<FirewallOperationError> Errors { get; init; } = [];
}

public sealed class BackendProgress
{
    public string Phase { get; init; } = string.Empty;
    public int Done { get; init; }
    public int Total { get; init; }
    public string Target { get; init; } = string.Empty;
    public string Operation { get; init; } = string.Empty;
}

public sealed class ProtectionUpdateResult
{
    public required IReadOnlyList<RuleSpec> ExpectedRules { get; init; }
    public required ApplyPlan Plan { get; init; }
    public required ApplyPlanResult ApplyResult { get; init; }
    public required FirewallSnapshot SnapshotAfter { get; init; }
    public required VerificationReport Verification { get; init; }
}
