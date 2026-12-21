using System.Text;
using FolderWall.Core.Models;

namespace FolderWall.Core.Services;

public sealed class AppLogger : IDisposable
{
    private readonly object _gate = new();
    private readonly string _logPath;
    private StreamWriter? _writer;
    private bool _disposed;

    public event Action<LogEntry>? EntryWritten;

    public string LogFilePath => _logPath;

    public AppLogger(string logFilePath)
    {
        _logPath = logFilePath;
        try
        {
            var dir = Path.GetDirectoryName(logFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (File.Exists(logFilePath) && new FileInfo(logFilePath).Length > 5 * 1024 * 1024)
            {
                File.Move(logFilePath, logFilePath + ".old", overwrite: true);
            }

            var stream = new FileStream(logFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            };
        }
        catch
        {
            // Il log su disco è best-effort: la GUI continua a funzionare anche se non è scrivibile.
            _writer = null;
        }
    }

    public void Info(string message) => Write(LogLevel.Info, message);
    public void Success(string message) => Write(LogLevel.Success, message);
    public void Warning(string message) => Write(LogLevel.Warning, message);
    public void Error(string message) => Write(LogLevel.Error, message);

    public void Write(LogLevel level, string message)
    {
        var clean = (message ?? string.Empty).Replace("\r\n", " | ").Replace("\n", " | ").Replace("\r", " | ");
        var entry = new LogEntry(DateTimeOffset.Now, level, clean);

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                _writer?.WriteLine(FormatFile(entry));
                _writer?.Flush();
            }
            catch
            {
                // Non propagare errori di I/O del log.
            }
        }

        try
        {
            EntryWritten?.Invoke(entry);
        }
        catch
        {
            // Un sottoscrittore GUI non deve mai interrompere l'operazione.
        }
    }

    public void ExportTo(string destinationPath)
    {
        lock (_gate)
        {
            _writer?.Flush();
            if (File.Exists(_logPath))
            {
                using var source = new FileStream(
                    _logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var destination = new FileStream(
                    destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
                source.CopyTo(destination);
            }
            else
            {
                File.WriteAllText(destinationPath, string.Empty);
            }
        }
    }

    public static string FormatFile(LogEntry entry) =>
        $"{entry.Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{entry.LevelText}] {entry.Message}";

    public static string FormatUi(LogEntry entry) =>
        $"[{entry.Timestamp:HH:mm:ss}] {entry.LevelText,-6} {entry.Message}";

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            try
            {
                _writer?.Dispose();
            }
            catch
            {
                // Ignora.
            }
            _writer = null;
        }
    }
}
