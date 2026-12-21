using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FolderWall.Core.Models;
using FolderWall.Core.Services;
using DrawingIcon = System.Drawing.Icon;
using Forms = System.Windows.Forms;

namespace FolderWall.App;

public partial class MainWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;

    private readonly AppPaths _paths;
    private readonly AppLogger _logger;
    private readonly AppSettingsStore _settingsStore;
    private readonly IFirewallBackend _backend;
    private readonly ProtectionService _protection;
    private readonly AppOptions _options;
    private readonly ExecutableScanner _scanner = new();
    private readonly FolderMonitor _monitor = new();
    private readonly AutoStartService _autoStart;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly DispatcherTimer _periodicTimer;

    private AppSettings _settings;
    private ScanResult? _lastScan;
    private VerificationReport? _lastReport;
    private int _firewallErrorCount;
    private bool _isElevated;
    private bool _isBusy;
    private bool _isInitialized;
    private bool _isClosingForExit;
    private bool _isHidingToTray;
    private bool _suppressAutoStartEvents;
    private bool _trayHintShown;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ContextMenuStrip? _trayMenu;

    public ObservableCollection<ExecutableRow> Rows { get; } = new();

    public MainWindow(
        AppPaths paths,
        AppLogger logger,
        AppSettingsStore settingsStore,
        AppSettings settings,
        IFirewallBackend backend,
        ProtectionService protection,
        AppOptions options)
    {
        _paths = paths;
        _logger = logger;
        _settingsStore = settingsStore;
        _settings = settings;
        _backend = backend;
        _protection = protection;
        _options = options;

        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            executablePath = Process.GetCurrentProcess().MainModule?.FileName ?? "FolderWall.exe";
        }
        _autoStart = new AutoStartService(executablePath);
        _isElevated = IsAdministrator();

        InitializeComponent();
        ExecutablesGrid.ItemsSource = Rows;

        SourceInitialized += MainWindow_SourceInitialized;
        _logger.EntryWritten += MainWindow_LogEntryWritten;
        _monitor.ChangeDetected += FolderMonitor_ChangeDetected;
        _monitor.WatcherError += FolderMonitor_WatcherError;

        _periodicTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(Math.Max(30, _settings.PeriodicScanSeconds))
        };
        _periodicTimer.Tick += PeriodicTimer_Tick;

        _suppressAutoStartEvents = true;
        ChkAutoStart.IsChecked = _settings.AutoStartRequested;
        _suppressAutoStartEvents = false;

        TxtFolder.Text = _settings.ProtectedFolder;
        TxtAdminMode.Text = _isElevated
            ? "ADMINISTRATOR · elevated privileges"
            : "STANDARD USER · elevation on demand";
        TxtAdminMode.Foreground = _isElevated ? AccentTextBrush : WarningTextBrush;
        UpdateUiState();
    }

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_isInitialized)
        {
            return;
        }
        _isInitialized = true;

        try
        {
            _logger.Info($"Interface started. Administrator privileges: {(_isElevated ? "yes" : "no")}. Folder: {_settings.ProtectedFolder}");
            SetupTrayIcon();
            if (!string.IsNullOrWhiteSpace(_settings.ProtectedFolder))
            {
                TryStartMonitor();
                _periodicTimer.Start();
                await InitialScanAndStateAsync();
            }
            else
            {
                _settings.ProtectionRequested = false;
                UpdateUiState();
            }

            if (_isElevated && !string.IsNullOrWhiteSpace(_options.PendingAction))
            {
                await ExecutePendingActionAsync(_options.PendingAction!);
            }

            if (!string.IsNullOrWhiteSpace(_options.ScreenshotPath))
            {
                await Task.Delay(250);
                CaptureWindowToPng(_options.ScreenshotPath!);
                _logger.Info($"Diagnostic screenshot saved: {_options.ScreenshotPath}");
                _isClosingForExit = true;
                _periodicTimer.Stop();
                _monitor.Dispose();
                DisposeTrayIcon();
                Application.Current.Shutdown();
                return;
            }

            if (_options.StartMinimized && _trayIcon is not null)
            {
                _ = Dispatcher.BeginInvoke(new Action(HideToTray), DispatcherPriority.ApplicationIdle);
            }
        }
        catch (Exception ex)
        {
            _firewallErrorCount++;
            _logger.Error($"Interface startup failed: {ex.Message}");
            ShowNotification($"Startup error: {ex.Message}", NotificationKind.Error);
            UpdateUiState();
        }
    }

    private void CaptureWindowToPng(string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            UpdateLayout();
            var width = Math.Max(1, (int)Math.Ceiling(ActualWidth));
            var height = Math.Max(1, (int)Math.Ceiling(ActualHeight));
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                width, height, 96, 96, PixelFormats.Pbgra32);
            var background = new DrawingVisual();
            using (var dc = background.RenderOpen())
            {
                dc.DrawRectangle(Background, null, new Rect(0, 0, width, height));
            }
            bitmap.Render(background);
            bitmap.Render(this);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
            encoder.Save(stream);
        }
        catch (Exception ex)
        {
            _logger.Warning($"Unable to save diagnostic screenshot: {ex.Message}");
        }
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            var enabled = 1;
            if (DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeBefore20H1, ref enabled, sizeof(int));
            }
        }
        catch
        {
            // La barra del titolo chiara non impedisce il funzionamento dell'app.
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int attributeValue, int attributeSize);

    private void SetupTrayIcon()
    {
        try
        {
            var executablePath = Environment.ProcessPath;
            var icon = string.IsNullOrWhiteSpace(executablePath)
                ? null
                : DrawingIcon.ExtractAssociatedIcon(executablePath);
            icon ??= System.Drawing.SystemIcons.Shield;

            _trayMenu = new Forms.ContextMenuStrip();
            var openItem = new Forms.ToolStripMenuItem("Open window");
            openItem.Font = new System.Drawing.Font(openItem.Font, System.Drawing.FontStyle.Bold);
            openItem.Click += (_, _) => Dispatcher.BeginInvoke(new Action(RestoreFromTray));
            var exitItem = new Forms.ToolStripMenuItem("Exit");
            exitItem.Click += (_, _) => Dispatcher.BeginInvoke(new Action(() => _ = RequestExitAsync()));
            _trayMenu.Items.Add(openItem);
            _trayMenu.Items.Add(new Forms.ToolStripSeparator());
            _trayMenu.Items.Add(exitItem);

            _trayIcon = new Forms.NotifyIcon
            {
                Icon = icon,
                Text = "FolderWall",
                ContextMenuStrip = _trayMenu,
                Visible = true
            };
            _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(RestoreFromTray));
        }
        catch (Exception ex)
        {
            _logger.Warning($"Unable to create notification area icon: {ex.Message}");
            DisposeTrayIcon();
        }
    }

    private void DisposeTrayIcon()
    {
        try
        {
            if (_trayIcon is not null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            _trayMenu?.Dispose();
            _trayMenu = null;
        }
        catch
        {
            // Ignora.
        }
    }

    private bool TryStartMonitor()
    {
        try
        {
            _monitor.Start(_settings.ProtectedFolder);
            _logger.Info($"Folder monitoring active (FileSystemWatcher): {_settings.ProtectedFolder}");
            return true;
        }
        catch (Exception ex)
        {
            _logger.Warning($"Real-time monitoring unavailable: {ex.Message} Periodic scanning remains active.");
            ShowNotification($"Real-time monitoring unavailable: {ex.Message}", NotificationKind.Warning);
            return false;
        }
    }

    private void RestartMonitor()
    {
        _monitor.Stop();
        if (TryStartMonitor())
        {
            UpdateMonitorIndicator();
        }
    }

    private void HideToTray()
    {
        if (_isClosingForExit || _isHidingToTray || _trayIcon is null)
        {
            return;
        }

        _isHidingToTray = true;
        try
        {
            WindowState = WindowState.Minimized;
            Hide();
            ShowInTaskbar = false;
            if (!_trayHintShown)
            {
                _trayIcon.ShowBalloonTip(
                    3500,
                    "FolderWall",
                    "The application is still running in the notification area. Double-click its icon to reopen it.",
                    Forms.ToolTipIcon.Info);
                _trayHintShown = true;
            }
        }
        finally
        {
            _isHidingToTray = false;
        }
    }

    private void RestoreFromTray()
    {
        if (_isClosingForExit)
        {
            return;
        }

        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        Focus();
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && !_isHidingToTray && !_isClosingForExit)
        {
            Dispatcher.BeginInvoke(new Action(HideToTray), DispatcherPriority.Background);
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_isClosingForExit)
        {
            _periodicTimer.Stop();
            _monitor.Dispose();
            DisposeTrayIcon();
            return;
        }

        if (_trayIcon is not null)
        {
            e.Cancel = true;
            HideToTray();
        }
    }

    private async Task RequestExitAsync()
    {
        if (_isBusy)
        {
            RestoreFromTray();
            ShowNotification("Wait for the current operation to finish before exiting.", NotificationKind.Warning);
            return;
        }

        RestoreFromTray();
        var hasRules = _settings.ProtectionRequested || (_lastReport?.ActiveRuleCount ?? 0) > 0;
        if (hasRules)
        {
            var answer = MessageBox.Show(
                "Exit the application?\n\nNetwork blocking rules remain active in Windows Firewall. Automatic monitoring stops until the next launch.",
                "FolderWall",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
        }

        var gateTaken = false;
        try
        {
            await _operationGate.WaitAsync();
            gateTaken = true;
            if (_isBusy)
            {
                return;
            }

            _isClosingForExit = true;
            _logger.Info("Exit requested by user. Firewall rules are unchanged.");
            _periodicTimer.Stop();
            _monitor.Dispose();
            DisposeTrayIcon();
            Close();
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            _logger.Error($"Shutdown error: {ex.Message}");
        }
        finally
        {
            if (gateTaken)
            {
                _operationGate.Release();
            }
        }
    }

    private void FolderMonitor_ChangeDetected(string reason)
    {
        if (_isClosingForExit)
        {
            return;
        }

        _logger.Info($"Change detected in protected folder: {reason}");
        Dispatcher.BeginInvoke(new Action(() => _ = AutoRefreshAsync("folder monitoring")));
    }

    private void FolderMonitor_WatcherError(Exception exception)
    {
        _logger.Warning($"FileSystemWatcher error: {exception.Message}");
    }

    private void PeriodicTimer_Tick(object? sender, EventArgs e)
    {
        if (_isClosingForExit)
        {
            return;
        }
        _ = AutoRefreshAsync("periodic verification scan");
    }
}
