using System.Threading;
using System.Windows;
using System.Windows.Threading;
using FolderWall.Core.Services;

namespace FolderWall.App;

public partial class App : Application
{
    private AppLogger? _logger;
    private Mutex? _instanceMutex;

    public static AppOptions Options { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Options = AppOptions.Parse(e.Args);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        if (!TryAcquireSingleInstance())
        {
            MessageBox.Show(
                "L'applicazione è già in esecuzione (controllare l'icona nella tray).",
                Core.Models.FirewallConstants.ProductName,
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        try
        {
            var paths = AppPaths.CreateDefault();
            paths.EnsureDirectories();
            _logger = new AppLogger(paths.LogFilePath);
            _logger.Info($"Avvio di {Core.Models.FirewallConstants.ProductName} v1.0.0.");
            _logger.Info($"Dati applicazione: {paths.DataDirectory}");

            var store = new AppSettingsStore(paths.SettingsPath);
            var settings = store.Load();
            var backend = new PowerShellFirewallBackend(paths);
            var protection = new ProtectionService(backend);
            var window = new MainWindow(paths, _logger, store, settings, backend, protection, Options);
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            _logger?.Error($"Avvio non riuscito: {ex.Message}");
            MessageBox.Show(
                $"Impossibile avviare l'applicazione:\n\n{ex.Message}",
                Core.Models.FirewallConstants.ProductName,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private bool TryAcquireSingleInstance()
    {
        try
        {
            var mutex = new Mutex(false, @"Local\FolderWall.SingleInstance");
            try
            {
                // Attesa breve: dopo l'elevazione UAC la vecchia istanza si sta ancora chiudendo.
                if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
                {
                    mutex.Dispose();
                    return false;
                }
            }
            catch (AbandonedMutexException)
            {
                // L'istanza precedente è terminata senza rilasciarlo: ora è nostro.
            }
            _instanceMutex = mutex;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // Il mutex appartiene a un'istanza elevata.
            return false;
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            _logger?.Error($"Errore non gestito nell'interfaccia: {e.Exception}");
            MessageBox.Show(
                $"Si è verificato un errore imprevisto:\n\n{e.Exception.Message}\n\nL'errore è stato registrato nel log.",
                Core.Models.FirewallConstants.ProductName,
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            e.Handled = true;
        }
        catch
        {
            // Non gestire un errore con un altro errore.
        }
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        try
        {
            _logger?.Error($"Errore non gestito: {e.ExceptionObject}");
        }
        catch
        {
            // Ignora.
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _logger?.Info("Uscita applicazione.");
            _logger?.Dispose();
        }
        catch
        {
            // Ignora.
        }
        _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        _instanceMutex = null;
        base.OnExit(e);
    }
}
