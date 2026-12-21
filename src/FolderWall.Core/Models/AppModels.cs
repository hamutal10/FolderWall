namespace FolderWall.Core.Models;

public sealed class AppSettings
{
    public string ProtectedFolder { get; set; } = FirewallConstants.DefaultProtectedFolder;
    public bool ProtectionRequested { get; set; }
    public bool AutoStartRequested { get; set; }
    public int PeriodicScanSeconds { get; set; } = 300;
}

public enum LogLevel
{
    Info,
    Success,
    Warning,
    Error
}

public sealed record LogEntry(DateTimeOffset Timestamp, LogLevel Level, string Message)
{
    public string LevelText => Level switch
    {
        LogLevel.Info => "INFO",
        LogLevel.Success => "OK",
        LogLevel.Warning => "AVVISO",
        LogLevel.Error => "ERRORE",
        _ => "INFO"
    };
}
