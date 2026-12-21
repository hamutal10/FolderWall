using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using FolderWall.Core.Models;

namespace FolderWall.Core.Services;

public sealed class AutoStartResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed class AutoStartService
{
    private readonly string _executablePath;
    private readonly string _taskName;
    private readonly string _arguments;
    private readonly string _powerShellPath;

    public AutoStartService(
        string executablePath,
        string taskName = FirewallConstants.AutoStartTaskName,
        string arguments = "--autostart --minimized")
    {
        _executablePath = Path.GetFullPath(executablePath);
        _taskName = taskName;
        _arguments = arguments;
        var systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        _powerShellPath = Path.Combine(systemRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
    }

    public Task<AutoStartResult> EnableAsync(CancellationToken cancellationToken = default) =>
        RunAsync(BuildEnableScript(), cancellationToken);

    public Task<AutoStartResult> DisableAsync(CancellationToken cancellationToken = default) =>
        RunAsync(BuildDisableScript(), cancellationToken);

    public async Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(BuildQueryScript(), cancellationToken).ConfigureAwait(false);
        return result.Success && result.Message.Contains("FolderWall_AUTOSTART=ENABLED", StringComparison.Ordinal);
    }

    private async Task<AutoStartResult> RunAsync(string script, CancellationToken cancellationToken)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var startInfo = new ProcessStartInfo
        {
            FileName = _powerShellPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(encoded);
        startInfo.Environment["FolderWall_AUTOSTART_TASK"] = _taskName;
        startInfo.Environment["FolderWall_AUTOSTART_EXE"] = _executablePath;
        startInfo.Environment["FolderWall_AUTOSTART_ARGS"] = _arguments;

        try
        {
            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
            {
                return new AutoStartResult { Success = false, Message = "Impossibile avviare PowerShell per l'avvio automatico." };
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
                    // Ignora.
                }
            });

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var stdout = (await stdoutTask.ConfigureAwait(false)).Trim();
            var stderr = (await stderrTask.ConfigureAwait(false)).Trim();

            if (process.ExitCode == 0)
            {
                return new AutoStartResult { Success = true, Message = string.IsNullOrWhiteSpace(stdout) ? "Operazione completata." : stdout };
            }

            var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            detail = CleanErrorOutput(detail);
            return new AutoStartResult
            {
                Success = false,
                Message = string.IsNullOrWhiteSpace(detail) ? $"Operazione non riuscita (codice {process.ExitCode})." : detail
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new AutoStartResult { Success = false, Message = ex.Message };
        }
    }

    private static string CleanErrorOutput(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "Operazione non riuscita.";
        }
        if (!text.Contains("#< CLIXML", StringComparison.Ordinal))
        {
            return text;
        }
        try
        {
            var start = text.IndexOf("<Objs", StringComparison.Ordinal);
            if (start >= 0)
            {
                var xml = XDocument.Parse(text[start..]);
                var messages = xml.Descendants()
                    .Where(e => e.Name.LocalName == "S" && (string?)e.Attribute("S") == "Error")
                    .Select(e => e.Value.Replace("_x000D__x000A_", " ").Trim())
                    .Where(v => v.Length > 0)
                    .ToArray();
                if (messages.Length > 0)
                {
                    return string.Join(" ", messages);
                }
            }
        }
        catch
        {
            // Se il CLIXML non è interpretabile, restituisce il testo originale.
        }
        return text;
    }

    private static string BuildEnableScript() => """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        $taskName = $env:FolderWall_AUTOSTART_TASK
        $exe = $env:FolderWall_AUTOSTART_EXE
        $arguments = $env:FolderWall_AUTOSTART_ARGS
        $user = "$env:USERDOMAIN\$env:USERNAME"
        $workDir = [System.IO.Path]::GetDirectoryName($exe)
        $action = New-ScheduledTaskAction -Execute $exe -Argument $arguments -WorkingDirectory $workDir
        $trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
        $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Seconds 0) -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
        Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Description 'Avvia FolderWall con Windows e mantiene il monitoraggio della cartella protetta.' -Force | Out-Null
        Write-Output 'FolderWall_AUTOSTART=ENABLED'
        """;

    private static string BuildDisableScript() => """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        $taskName = $env:FolderWall_AUTOSTART_TASK
        $task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
        if ($null -ne $task) {
            Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
        }
        Write-Output 'FolderWall_AUTOSTART=DISABLED'
        """;

    private static string BuildQueryScript() => """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        $taskName = $env:FolderWall_AUTOSTART_TASK
        $task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
        if ($null -eq $task) {
            Write-Output 'FolderWall_AUTOSTART=DISABLED'
        } else {
            Write-Output 'FolderWall_AUTOSTART=ENABLED'
        }
        """;
}
