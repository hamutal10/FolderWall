using System.Text;

namespace FolderWall.Core.Services;

public sealed class AppPaths
{
    public string DataDirectory { get; }
    public string LogDirectory => Path.Combine(DataDirectory, "logs");
    public string LogFilePath { get; }
    public string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public string EngineDirectory => Path.Combine(DataDirectory, "engine");
    public string EngineScriptPath => Path.Combine(EngineDirectory, "FirewallBackend.ps1");
    public string RequestDirectory => Path.Combine(DataDirectory, "requests");
    public string ExportDirectory => Path.Combine(DataDirectory, "exports");

    private AppPaths(string dataDirectory)
    {
        DataDirectory = dataDirectory;
        LogFilePath = Path.Combine(LogDirectory, "FolderWall.log");
    }

    public static AppPaths CreateDefault()
    {
        var overrideDir = Environment.GetEnvironmentVariable("FolderWall_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDir))
        {
            return new AppPaths(Path.GetFullPath(overrideDir));
        }

        var exeDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (File.Exists(Path.Combine(exeDir, "portable.flag")))
        {
            return new AppPaths(Path.Combine(exeDir, "data"));
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new AppPaths(Path.Combine(local, "FolderWall"));
    }

    public static AppPaths ForDirectory(string dataDirectory) => new(Path.GetFullPath(dataDirectory));

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogDirectory);
        Directory.CreateDirectory(EngineDirectory);
        Directory.CreateDirectory(RequestDirectory);
        Directory.CreateDirectory(ExportDirectory);
    }

    public void EnsureBackendScript()
    {
        EnsureDirectories();
        File.WriteAllText(EngineScriptPath, ReadEmbeddedScript(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string ReadEmbeddedScript()
    {
        var assembly = typeof(AppPaths).Assembly;
        const string resourceName = "FolderWall.Core.Scripts.FirewallBackend.ps1";
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Risorsa incorporata mancante: {resourceName}");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Apre lo script in sola condivisione di lettura (su Windows impedisce modifiche finché
    /// lo stream resta aperto) e verifica che coincida con la risorsa incorporata.
    /// </summary>
    public FileStream LockBackendScript()
    {
        var expected = ReadEmbeddedScript();
        for (var attempt = 0; ; attempt++)
        {
            if (File.Exists(EngineScriptPath))
            {
                var stream = new FileStream(EngineScriptPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using (var reader = new StreamReader(stream, Encoding.UTF8, true, 4096, leaveOpen: true))
                {
                    if (reader.ReadToEnd() == expected)
                    {
                        return stream;
                    }
                }
                stream.Dispose();
            }

            if (attempt > 0)
            {
                throw new InvalidOperationException("Lo script del backend risulta alterato: operazione annullata.");
            }
            EnsureBackendScript();
        }
    }
}
