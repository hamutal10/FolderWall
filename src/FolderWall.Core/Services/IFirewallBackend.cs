using FolderWall.Core.Models;

namespace FolderWall.Core.Services;

public interface IFirewallBackend
{
    Task<FirewallSnapshot> InspectAsync(
        string groupName,
        IReadOnlyCollection<string> protectedPrograms,
        CancellationToken cancellationToken = default);

    Task<ApplyPlanResult> ApplyPlanAsync(
        string groupName,
        ApplyPlan plan,
        IProgress<BackendProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<RemoveGroupResult> RemoveGroupAsync(
        string groupName,
        IProgress<BackendProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
