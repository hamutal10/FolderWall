using System.Security.Cryptography;
using System.Text;
using FolderWall.Core.Models;

namespace FolderWall.Core.Services;

public static class RuleCatalog
{
    public static string ShortHash(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text.ToUpperInvariant());
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash.AsSpan(0, 8));
    }

    public static IReadOnlyList<RuleSpec> BuildExpected(
        string rootPath,
        IEnumerable<string> executablePaths,
        string groupName = FirewallConstants.GroupName)
    {
        var root = NormalizeRoot(rootPath);
        var rootHash = ShortHash(root);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<RuleSpec>();

        foreach (var executablePath in executablePaths
                     .Where(p => !string.IsNullOrWhiteSpace(p))
                     .Select(p => p.Trim())
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (!seen.Add(executablePath))
            {
                continue;
            }

            var fileHash = ShortHash(executablePath);
            var fileName = Path.GetFileName(executablePath);

            foreach (var direction in new[] { RuleDirection.Inbound, RuleDirection.Outbound })
            {
                var suffix = direction == RuleDirection.Outbound ? "OUT" : "IN";
                var name = $"{FirewallConstants.RuleNamePrefix}_{rootHash}_{fileHash}_{suffix}";
                var displayName = $"{FirewallConstants.DisplayNamePrefix} {direction.ToString().ToUpperInvariant()} - {fileName}";
                if (displayName.Length > 200)
                {
                    displayName = displayName[..200];
                }
                var description = $"{FirewallConstants.ProductName} - {direction} - {executablePath}";
                result.Add(new RuleSpec(name, displayName, groupName, description, executablePath, direction));
            }
        }

        return result;
    }

    public static string NormalizeRoot(string rootPath)
    {
        var full = Path.GetFullPath(rootPath.Trim().Trim('"'));
        var pathRoot = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(pathRoot) && full.Length > pathRoot.Length)
        {
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        return full;
    }
}
