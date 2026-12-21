using FolderWall.Core.Models;

namespace FolderWall.App;

public sealed class ExecutableRow
{
    public required string FileName { get; init; }
    public required string FullPath { get; init; }
    public required string Directory { get; init; }
    public RuleHealth InboundHealth { get; init; } = RuleHealth.Unknown;
    public RuleHealth OutboundHealth { get; init; } = RuleHealth.Unknown;
}
