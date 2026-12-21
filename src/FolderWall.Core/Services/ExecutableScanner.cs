using System.Diagnostics;
using System.Security;
using FolderWall.Core.Models;

namespace FolderWall.Core.Services;

public class ExecutableScanner
{
    private static readonly HashSet<string> TargetExtensions = new(
        FirewallConstants.ExecutableExtensions,
        StringComparer.OrdinalIgnoreCase);

    public Task<ScanResult> ScanAsync(
        string folderPath,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Scan(folderPath, progress, cancellationToken), cancellationToken);

    public ScanResult Scan(
        string folderPath,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            throw new ArgumentException("Percorso cartella mancante.", nameof(folderPath));
        }

        var fullRoot = Path.GetFullPath(folderPath.Trim().Trim('"'));
        var extendedRoot = ToExtendedPath(fullRoot);
        if (!Directory.Exists(extendedRoot))
        {
            throw new DirectoryNotFoundException($"Cartella non trovata: {FromExtendedPath(fullRoot)}");
        }

        var started = Stopwatch.StartNew();
        var reportClock = Stopwatch.StartNew();
        var lastReported = TimeSpan.Zero;
        var executables = new List<ExecutableEntry>();
        var issues = new List<ScanIssue>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(extendedRoot);

        long itemsSeen = 0;
        var currentDirectory = FromExtendedPath(fullRoot);

        void ReportProgress(bool force)
        {
            if (progress is null)
            {
                return;
            }

            if (!force && reportClock.Elapsed - lastReported < TimeSpan.FromMilliseconds(150))
            {
                return;
            }

            lastReported = reportClock.Elapsed;
            progress.Report(new ScanProgress
            {
                ItemsSeen = Interlocked.Read(ref itemsSeen),
                ExecutablesFound = executables.Count,
                CurrentDirectory = currentDirectory
            });
        }

        try
        {
            ReportProgress(force: true);

            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = pending.Pop();
                if (!seenDirectories.Add(directory))
                {
                    continue;
                }

                currentDirectory = FromExtendedPath(directory);

                try
                {
                    foreach (var entry in EnumerateFileSystemEntries(directory))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Interlocked.Increment(ref itemsSeen);

                        FileAttributes attributes;
                        try
                        {
                            attributes = GetAttributes(entry);
                        }
                        catch (Exception ex) when (IsRecoverable(ex))
                        {
                            issues.Add(new ScanIssue(
                                FromExtendedPath(entry),
                                $"Impossibile leggere gli attributi: {ex.Message}",
                                ScanIssueSeverity.Error));
                            continue;
                        }

                        var isDirectory = (attributes & FileAttributes.Directory) != 0;

                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            // Non seguiamo collegamenti simbolici o giunzioni: evita loop e
                            // impedisce di attribuire alla cartella eseguibili che vivono altrove.
                            issues.Add(new ScanIssue(
                                FromExtendedPath(entry),
                                isDirectory
                                    ? "Collegamento simbolico o giunzione di directory ignorato per evitare loop."
                                    : "Collegamento simbolico di file ignorato: il file di destinazione potrebbe essere fuori dalla cartella.",
                                ScanIssueSeverity.Warning));
                            continue;
                        }

                        if (isDirectory)
                        {
                            pending.Push(entry);
                            continue;
                        }

                        if (!TargetExtensions.Contains(Path.GetExtension(entry)))
                        {
                            continue;
                        }

                        var displayPath = FromExtendedPath(entry);
                        if (!seenFiles.Add(displayPath))
                        {
                            continue;
                        }

                        executables.Add(new ExecutableEntry(displayPath, Path.GetFileName(displayPath)));
                    }
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    issues.Add(new ScanIssue(
                        currentDirectory,
                        $"Cartella non leggibile o accesso negato: {ex.Message}",
                        ScanIssueSeverity.Error));
                }

                ReportProgress(force: false);
            }

            executables.Sort((left, right) =>
                StringComparer.OrdinalIgnoreCase.Compare(left.FullPath, right.FullPath));
            started.Stop();
            ReportProgress(force: true);

            return new ScanResult
            {
                RootPath = FromExtendedPath(fullRoot),
                Timestamp = DateTimeOffset.Now,
                Executables = executables,
                Issues = issues,
                ItemsSeen = Interlocked.Read(ref itemsSeen),
                Duration = started.Elapsed
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            issues.Add(new ScanIssue(FromExtendedPath(fullRoot), $"Scansione interrotta: {ex.Message}", ScanIssueSeverity.Error));
            started.Stop();
            return new ScanResult
            {
                RootPath = FromExtendedPath(fullRoot),
                Timestamp = DateTimeOffset.Now,
                Executables = executables,
                Issues = issues,
                ItemsSeen = Interlocked.Read(ref itemsSeen),
                Duration = started.Elapsed
            };
        }
        finally
        {
            ReportProgress(force: true);
        }
    }

    private static bool IsRecoverable(Exception ex) =>
        ex is UnauthorizedAccessException or IOException or PathTooLongException
            or SecurityException or NotSupportedException;

    protected virtual IEnumerable<string> EnumerateFileSystemEntries(string path) =>
        Directory.EnumerateFileSystemEntries(path);

    protected virtual FileAttributes GetAttributes(string path) =>
        File.GetAttributes(path);

    private static string ToExtendedPath(string fullPath)
    {
        if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return fullPath;
        }

        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + fullPath[2..];
        }

        return @"\\?\" + fullPath;
    }

    private static string FromExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[8..];
        }

        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path[4..];
        }

        return path;
    }
}
