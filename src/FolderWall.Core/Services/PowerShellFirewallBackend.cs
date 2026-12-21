using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FolderWall.Core.Models;

namespace FolderWall.Core.Services;

public sealed class FirewallBackendException : Exception
{
    public FirewallBackendException(string message) : base(message)
    {
    }
}

public sealed class PowerShellFirewallBackend : IFirewallBackend
{
    private const string EventPrefix = "FolderWall_EVENT:";
    private const string ResultPrefix = "FolderWall_RESULT:";
    private readonly AppPaths _paths;
    private readonly string _scriptPath;
    private readonly string _requestDirectory;
    private readonly string _powerShellPath;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public PowerShellFirewallBackend(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        paths.EnsureBackendScript();
        _paths = paths;
        _scriptPath = paths.EngineScriptPath;
        _requestDirectory = paths.RequestDirectory;

        var systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        _powerShellPath = Path.Combine(systemRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(_powerShellPath))
        {
            throw new FileNotFoundException("Windows PowerShell 5.1 non trovato.", _powerShellPath);
        }
    }

    public async Task<FirewallSnapshot> InspectAsync(
        string groupName,
        IReadOnlyCollection<string> protectedPrograms,
        CancellationToken cancellationToken = default)
    {
        var programs = protectedPrograms
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var response = await ExecuteAsync<InspectResponse>(
            new
            {
                Action = "Inspect",
                Group = groupName,
                IncludeAllowConflicts = programs.Length > 0,
                Programs = programs
            },
            onProgress: null,
            cancellationToken).ConfigureAwait(false);

        if (!response.Success)
        {
            throw new FirewallBackendException(response.Error ?? "Ispezione del firewall non riuscita.");
        }

        return new FirewallSnapshot
        {
            Rules = (response.Rules ?? []).Select(r => new FirewallRuleInfo
            {
                Name = r.Name ?? string.Empty,
                DisplayName = r.DisplayName ?? string.Empty,
                Description = r.Description ?? string.Empty,
                Group = r.Group ?? string.Empty,
                Enabled = r.Enabled,
                Direction = r.Direction ?? string.Empty,
                Action = r.Action ?? string.Empty,
                Profile = r.Profile ?? string.Empty,
                Program = r.Program ?? string.Empty,
                Protocol = r.Protocol ?? string.Empty
            }).ToArray(),
            Profiles = (response.Profiles ?? []).Select(p => new FirewallProfileInfo
            {
                Name = p.Name ?? string.Empty,
                Enabled = p.Enabled
            }).ToArray(),
            ConflictingAllowRules = (response.ConflictingAllowRules ?? []).Select(r => new FirewallRuleInfo
            {
                Name = r.Name ?? string.Empty,
                DisplayName = r.DisplayName ?? string.Empty,
                Description = r.Description ?? string.Empty,
                Group = r.Group ?? string.Empty,
                Enabled = r.Enabled,
                Direction = r.Direction ?? string.Empty,
                Action = r.Action ?? string.Empty,
                Profile = r.Profile ?? string.Empty,
                Program = r.Program ?? string.Empty,
                Protocol = r.Protocol ?? string.Empty
            }).ToArray(),
            ReadErrors = response.ReadErrors ?? [],
            ServiceRunning = response.ServiceRunning,
            Timestamp = DateTimeOffset.Now
        };
    }

    public async Task<ApplyPlanResult> ApplyPlanAsync(
        string groupName,
        ApplyPlan plan,
        IProgress<BackendProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var response = await ExecuteAsync<ApplyPlanResponse>(
            new
            {
                Action = "ApplyPlan",
                Group = groupName,
                Create = plan.Create.Select(ToWire).ToArray(),
                Update = plan.Update.Select(ToWire).ToArray(),
                Remove = plan.Remove.ToArray()
            },
            progress is null ? null : p => progress.Report(p),
            cancellationToken).ConfigureAwait(false);

        if (!response.Success && (response.Errors is null || response.Errors.Count == 0))
        {
            throw new FirewallBackendException(response.Error ?? "Applicazione del piano firewall non riuscita.");
        }

        return new ApplyPlanResult
        {
            Success = response.Success,
            Created = response.Created,
            Updated = response.Updated,
            Removed = response.Removed,
            Errors = response.Errors ?? []
        };
    }

    public async Task<RemoveGroupResult> RemoveGroupAsync(
        string groupName,
        IProgress<BackendProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var response = await ExecuteAsync<RemoveGroupResponse>(
            new { Action = "RemoveGroup", Group = groupName },
            progress is null ? null : p => progress.Report(p),
            cancellationToken).ConfigureAwait(false);

        if (!response.Success && (response.Errors is null || response.Errors.Count == 0))
        {
            throw new FirewallBackendException(response.Error ?? "Rimozione delle regole firewall non riuscita.");
        }

        return new RemoveGroupResult
        {
            Success = response.Success,
            Removed = response.Removed,
            Errors = response.Errors ?? []
        };
    }

    private static object ToWire(RuleSpec spec) => new
    {
        Name = spec.Name,
        DisplayName = spec.DisplayName,
        Description = spec.Description,
        Program = spec.ProgramPath,
        Direction = spec.Direction.ToString()
    };

    private async Task<T> ExecuteAsync<T>(
        object request,
        Action<BackendProgress>? onProgress,
        CancellationToken cancellationToken) where T : BackendResponseBase
    {
        Directory.CreateDirectory(_requestDirectory);
        var requestPath = Path.Combine(_requestDirectory, $"request-{Guid.NewGuid():N}.json");
        var diagnostics = new ConcurrentQueue<string>();
        string? finalJson = null;
        var startInfo = new ProcessStartInfo
        {
            FileName = _powerShellPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = _requestDirectory
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(_scriptPath);
        startInfo.ArgumentList.Add("-RequestPath");
        startInfo.ArgumentList.Add(requestPath);

        try
        {
            await File.WriteAllTextAsync(
                requestPath,
                JsonSerializer.Serialize(request, JsonOptions),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken).ConfigureAwait(false);

            // Tenuto aperto fino al termine di PowerShell.
            using var scriptLock = _paths.LockBackendScript();
            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
            {
                throw new FirewallBackendException("Impossibile avviare il processo del backend PowerShell.");
            }

            using var cancellationRegistration = cancellationToken.Register(() =>
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Il processo potrebbe essere gia terminato.
                }
            });

            var stdoutTask = Task.Run(async () =>
            {
                while (true)
                {
                    var line = await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (line is null)
                    {
                        break;
                    }

                    if (line.StartsWith(EventPrefix, StringComparison.Ordinal))
                    {
                        try
                        {
                            var evt = JsonSerializer.Deserialize<BackendEventDto>(line[EventPrefix.Length..], JsonOptions);
                            if (evt is not null && string.Equals(evt.Type, "Progress", StringComparison.OrdinalIgnoreCase))
                            {
                                onProgress?.Invoke(new BackendProgress
                                {
                                    Phase = evt.Phase ?? string.Empty,
                                    Operation = evt.Operation ?? string.Empty,
                                    Done = evt.Done,
                                    Total = evt.Total,
                                    Target = evt.Target ?? string.Empty
                                });
                            }
                        }
                        catch (JsonException)
                        {
                            diagnostics.Enqueue("Evento di avanzamento non valido.");
                        }
                    }
                    else if (line.StartsWith(ResultPrefix, StringComparison.Ordinal))
                    {
                        finalJson = line[ResultPrefix.Length..];
                    }
                    else if (!string.IsNullOrWhiteSpace(line))
                    {
                        diagnostics.Enqueue(line);
                    }
                }
            }, cancellationToken);

            var stderrTask = Task.Run(async () =>
            {
                while (true)
                {
                    var line = await process.StandardError.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (line is null)
                    {
                        break;
                    }
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        diagnostics.Enqueue(line);
                    }
                }
            }, cancellationToken);

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);

            if (finalJson is null)
            {
                var details = string.Join(" | ", diagnostics.TakeLast(8));
                throw new FirewallBackendException(
                    $"Il backend PowerShell non ha restituito un risultato (codice {process.ExitCode}). {details}".Trim());
            }

            T? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<T>(finalJson, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new FirewallBackendException($"Risposta JSON del backend non valida: {ex.Message}");
            }

            if (parsed is null)
            {
                throw new FirewallBackendException("Risposta vuota dal backend PowerShell.");
            }

            return parsed;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FirewallBackendException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var details = string.Join(" | ", diagnostics.TakeLast(5));
            throw new FirewallBackendException($"Errore di esecuzione del backend firewall: {ex.Message} {details}".Trim());
        }
        finally
        {
            try
            {
                if (File.Exists(requestPath))
                {
                    File.Delete(requestPath);
                }
            }
            catch
            {
                // File temporaneo non eliminato: verra ignorato.
            }
        }
    }

    private abstract class BackendResponseBase
    {
        public bool Success { get; set; }
        public string? Error { get; set; }
    }

    private sealed class InspectResponse : BackendResponseBase
    {
        public List<RuleDto>? Rules { get; set; }
        public List<ProfileDto>? Profiles { get; set; }
        public List<RuleDto>? ConflictingAllowRules { get; set; }
        public List<string>? ReadErrors { get; set; }
        public bool ServiceRunning { get; set; }
    }

    private sealed class ApplyPlanResponse : BackendResponseBase
    {
        public int Created { get; set; }
        public int Updated { get; set; }
        public int Removed { get; set; }
        public List<FirewallOperationError>? Errors { get; set; }
    }

    private sealed class RemoveGroupResponse : BackendResponseBase
    {
        public int Removed { get; set; }
        public List<FirewallOperationError>? Errors { get; set; }
    }

    private sealed class RuleDto
    {
        public string? Name { get; set; }
        public string? DisplayName { get; set; }
        public string? Description { get; set; }
        public string? Group { get; set; }
        public bool Enabled { get; set; }
        public string? Direction { get; set; }
        public string? Action { get; set; }
        public string? Profile { get; set; }
        public string? Program { get; set; }
        public string? Protocol { get; set; }
    }

    private sealed class ProfileDto
    {
        public string? Name { get; set; }
        public bool Enabled { get; set; }
    }

    private sealed class BackendEventDto
    {
        public string? Type { get; set; }
        public string? Phase { get; set; }
        public string? Operation { get; set; }
        public int Done { get; set; }
        public int Total { get; set; }
        public string? Target { get; set; }
    }
}
