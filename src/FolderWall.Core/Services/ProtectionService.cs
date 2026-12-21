using FolderWall.Core.Models;

namespace FolderWall.Core.Services;

public sealed class ProtectionService
{
    private readonly IFirewallBackend _backend;
    private readonly string _groupName;

    public ProtectionService(IFirewallBackend backend, string groupName = FirewallConstants.GroupName)
    {
        _backend = backend;
        _groupName = groupName;
    }

    public string GroupName => _groupName;

    public IReadOnlyList<RuleSpec> BuildExpected(ScanResult scan) =>
        RuleCatalog.BuildExpected(scan.RootPath, scan.Executables.Select(e => e.FullPath), _groupName);

    public async Task<VerificationReport> VerifyAsync(
        ScanResult scan,
        bool includeAllowConflicts = true,
        CancellationToken cancellationToken = default)
    {
        var expected = BuildExpected(scan);
        var programs = includeAllowConflicts
            ? expected.Select(r => r.ProgramPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : [];
        var snapshot = await _backend
            .InspectAsync(_groupName, programs, cancellationToken)
            .ConfigureAwait(false);
        return RuleVerifier.Evaluate(expected, snapshot);
    }

    public async Task<ProtectionUpdateResult> ActivateOrUpdateAsync(
        ScanResult scan,
        IProgress<BackendProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var expected = BuildExpected(scan);
        var before = await _backend.InspectAsync(_groupName, [], cancellationToken).ConfigureAwait(false);
        var plan = RuleVerifier.BuildPlan(expected, before);

        ApplyPlanResult applyResult;
        if (plan.IsEmpty)
        {
            applyResult = new ApplyPlanResult { Success = true };
        }
        else
        {
            applyResult = await _backend.ApplyPlanAsync(_groupName, plan, progress, cancellationToken).ConfigureAwait(false);
        }

        var after = await _backend.InspectAsync(_groupName, [], cancellationToken).ConfigureAwait(false);
        var verification = RuleVerifier.Evaluate(expected, after);
        return new ProtectionUpdateResult
        {
            ExpectedRules = expected,
            Plan = plan,
            ApplyResult = applyResult,
            SnapshotAfter = after,
            Verification = verification
        };
    }

    public Task<RemoveGroupResult> DeactivateAsync(
        IProgress<BackendProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        _backend.RemoveGroupAsync(_groupName, progress, cancellationToken);
}
