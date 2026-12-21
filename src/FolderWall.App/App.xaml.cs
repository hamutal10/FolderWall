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
                "The application is already running. Check the notification area.",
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
            _logger.Info($"Starting {Core.Models.FirewallConstants.ProductName} v1.0.3.");
            _logger.Info($"Application data: {paths.DataDirectory}");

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
            _logger?.Error($"Startup failed: {ex.Message}");
            MessageBox.Show(
                $"Unable to start application:\n\n{ex.Message}",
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
            _logger?.Error($"Unhandled interface error: {e.Exception}");
            MessageBox.Show(
                $"An unexpected error occurred:\n\n{e.Exception.Message}\n\nThe error was recorded in the log.",
                Core.Models.FirewallConstants.ProductName,
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            e.Handled = true;
        }
        catch
        {
            // Non gestire un error con un altro error.
        }
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        try
        {
            _logger?.Error($"Unhandled error: {e.ExceptionObject}");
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
            _logger?.Info("Application exiting.");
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
