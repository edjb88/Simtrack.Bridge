using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Simtrack.Core;
using Simtrack.Core.Tracking;

namespace Simtrack.App;

public partial class MainWindow : Window
{
    private static readonly SolidColorBrush GreenBrush = new(Color.FromRgb(0x39, 0xD9, 0x8A));
    private static readonly SolidColorBrush AmberBrush = new(Color.FromRgb(0xE0, 0xB5, 0x52));
    private static readonly SolidColorBrush RedBrush = new(Color.FromRgb(0xE0, 0x52, 0x52));

    private readonly BridgeService _bridge = new();
    private readonly ObservableCollection<string> _log = new();
    private readonly DispatcherTimer _uiTimer = new();

    private const int MaxLogLines = 400;
    private const int RecenterHotkeyId = 0x534D;
    private HwndSource? _source;
    private WinForms.NotifyIcon? _tray;
    private DateTime _lastShimCheck = DateTime.MinValue;
    private string _shimState = "";
    private string _shimDetail = "";

    public MainWindow()
    {
        InitializeComponent();

        // Version visible = la del ensamblado (la misma que usa el instalador).
        Version version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 3, 1);
        string versionLabel = $"{version.Major}.{version.Minor}.{version.Build}";
        Title = $"Simtrack Bridge {versionLabel}";
        VersionText.Text = $"Windows Tracking Engine · v{versionLabel}";

        LogList.ItemsSource = _log;

        _bridge.LogReceived += OnBridgeLog;
        _bridge.CommandReceived += OnBridgeCommand;

        InitTray();
        StateChanged += OnWindowStateChanged;

        _uiTimer.Interval = TimeSpan.FromMilliseconds(120);
        _uiTimer.Tick += (_, _) => RefreshUi();
        _uiTimer.Start();

        Loaded += OnLoaded;

        SourceInitialized += (_, _) =>
        {
            _source = PresentationSource.FromVisual(this) as HwndSource;

            if (_source is not null)
            {
                _source.AddHook(WndProc);

                // F12 = recentrar, tambien con el juego en primer plano.
                RegisterHotKey(_source.Handle, RecenterHotkeyId, 0x4000 /* MOD_NOREPEAT */, 0x7B /* VK_F12 */);
            }
        };

        Closing += (_, _) =>
        {
            _uiTimer.Stop();

            if (_source is not null)
            {
                UnregisterHotKey(_source.Handle, RecenterHotkeyId);
                _source.RemoveHook(WndProc);
                _source = null;
            }

            _tray?.Dispose();
            _tray = null;

            _bridge.Dispose();
        };
    }

    /// <summary>Icono en la bandeja: abrir, recentrar o salir sin ventana.</summary>
    private void InitTray()
    {
        try
        {
            var menu = new WinForms.ContextMenuStrip();

            var open = new WinForms.ToolStripMenuItem("Abrir Simtrack");
            open.Click += (_, _) => RestoreWindow();

            var recenter = new WinForms.ToolStripMenuItem("Recentrar (F12)");
            recenter.Click += (_, _) => _bridge.Recenter("Bandeja");

            var exit = new WinForms.ToolStripMenuItem("Salir");
            exit.Click += (_, _) => Close();

            menu.Items.Add(open);
            menu.Items.Add(recenter);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(exit);

            _tray = new WinForms.NotifyIcon
            {
                Icon = Drawing.SystemIcons.Application,
                Text = "Simtrack Bridge",
                Visible = true,
                ContextMenuStrip = menu
            };

            _tray.DoubleClick += (_, _) => RestoreWindow();
        }
        catch
        {
        }
    }

    private void RestoreWindow()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        // Minimizar = a la bandeja (si hay icono).
        if (WindowState == WindowState.Minimized && _tray is not null)
            Hide();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Deja el puente TrackIR/NPClient registrado para el usuario actual
        // (sin UAC). Asi cualquier juego que use el SDK de NaturalPoint lo ve.
        string shim = TrackIRInstaller.EnsureUserInstall();

        if (!shim.StartsWith("error", StringComparison.OrdinalIgnoreCase))
            Log("TrackIR/NPClient instalado para este usuario: " + shim);

        // Arranca solo: si algo falla se queda el botón en INICIAR y el log
        // explica el motivo (puerto ocupado, etc.).
        try
        {
            _bridge.Start();
            ToggleButton.Content = "DETENER";

            // Primer arranque: asistente guiado (sensor, colocación, prueba, TrackIR).
            if (FirstRunWindow.IsPending())
                new FirstRunWindow(_bridge) { Owner = this }.Show();
        }
        catch (Exception ex)
        {
            ToggleButton.Content = "INICIAR";
            Log($"No se pudo arrancar automáticamente: {ex.Message}");
        }

        _ = CheckForUpdatesAsync();
    }

    /// <summary>
    /// Avisa en el log si hay una release más nueva en GitHub. Sin bloquear
    /// el arranque y en silencio si no hay red: es un aviso, no un requisito.
    /// </summary>
    private async Task CheckForUpdatesAsync()
    {
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Simtrack.Bridge");
            string json = await http.GetStringAsync(UpdateCheck.LatestReleaseApiUrl);
            string? tag = UpdateCheck.ExtractLatestTag(json);
            Version current = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version
                              ?? new Version(0, 0, 0);

            if (UpdateCheck.IsNewer(tag, current))
                Log($"Hay una versión nueva ({tag}): https://github.com/edjb88/Simtrack.Bridge/releases/latest");
        }
        catch
        {
            // Sin red o API caída: no molestar.
        }
    }

    private void ToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bridge.IsRunning)
        {
            _bridge.Stop();
            ToggleButton.Content = "INICIAR";
        }
        else
        {
            try
            {
                _bridge.Start();
                ToggleButton.Content = "DETENER";
            }
            catch (Exception ex)
            {
                Log($"No se pudo arrancar: {ex.Message}");
            }
        }
    }

    private void PreviewButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new PreviewWindow { Owner = this };
        window.Show();
    }

    private void TestButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new TestWindow(_bridge) { Owner = this };
        window.Show();
    }

    private void DiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new DiagnosticsWindow(_bridge) { Owner = this };
        window.Show();
    }

    private void InstallButton_Click(object sender, RoutedEventArgs e)
    {
        string result = TrackIRInstaller.Install();
        Log("TrackIR: " + result);
        _lastShimCheck = DateTime.MinValue;
        RefreshUi();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(_bridge) { Owner = this };
        window.ShowDialog();
    }

    private void RecenterButton_Click(object sender, RoutedEventArgs e)
    {
        _bridge.Recenter();
    }

    private void OnBridgeLog(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnBridgeLog(message));
            return;
        }

        _log.Add(message);

        while (_log.Count > MaxLogLines)
            _log.RemoveAt(0);

        if (_log.Count > 0)
            LogList.ScrollIntoView(_log[^1]);
    }

    private void OnBridgeCommand(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnBridgeCommand(message));
            return;
        }

        CommandStatus.Text = message;
        CommandStatus.Foreground = GreenBrush;
    }

    private void Log(string message)
    {
        OnBridgeLog($"{DateTime.Now:HH:mm:ss}  {message}");
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312 && wParam.ToInt32() == RecenterHotkeyId)
        {
            _bridge.Recenter("Hotkey F12");
            handled = true;
        }

        return IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private void RefreshUi()
    {
        PoseSample pose = _bridge.CurrentPose;
        bool kinectFresh = _bridge.KinectFresh;
        bool externalFresh = _bridge.ExternalFresh;
        bool fresh = kinectFresh || externalFresh;
        bool running = _bridge.IsRunning;

        ValueX.Text = $"{pose.X,6:F2} cm";
        ValueY.Text = $"{pose.Y,6:F2} cm";
        ValueZ.Text = $"{pose.Z,6:F2} cm";
        ValueYaw.Text = $"{pose.Yaw * 180 / Math.PI,6:F2}°";
        ValuePitch.Text = $"{pose.Pitch * 180 / Math.PI,6:F2}°";
        ValueRoll.Text = $"{pose.Roll * 180 / Math.PI,6:F2}°";

        if (!running)
        {
            ConnectionIndicator.Fill = RedBrush;
            ConnectionText.Text = "DETENIDO";
        }
        else if (fresh)
        {
            ConnectionIndicator.Fill = GreenBrush;
            ConnectionText.Text = externalFresh ? "TRACKER EXTERNO" : "KINECT CONECTADO";
        }
        else
        {
            ConnectionIndicator.Fill = AmberBrush;
            ConnectionText.Text = "ESPERANDO SENSOR";
        }

        KinectStatus.Text = kinectFresh ? "Recibiendo pose" : (running ? "Sin datos" : "Detenido");
        KinectDetail.Text = $"Kinect v1 · UDP 4246 · {_bridge.KinectPackets:N0} paquetes";

        PacketCount.Text = _bridge.KinectPackets.ToString("N0");

        bool waitingTooLong = running &&
                              _bridge.KinectPackets == 0 &&
                              DateTime.UtcNow - _bridge.StartedAt > TimeSpan.FromSeconds(8);

        if (waitingTooLong)
        {
            PacketDetail.Text = "Sin paquetes del Kinect: revisa el puente y el sensor";
            PacketDetail.Foreground = AmberBrush;
        }
        else
        {
            PacketDetail.Text = $"Kinect {_bridge.KinectPackets:N0} · externo {(externalFresh ? "activo" : "—")}";
            PacketDetail.Foreground = (Brush)FindResource("MutedBrush");
        }

        FusionStatus.Text = _bridge.ActiveSource switch
        {
            "OpenTrack" => "Tracker externo (OpenTrack / UDP 4247)",
            "Kinect" => "Kinect v1 · prioridad",
            _ => "Sin fuente de tracking"
        };
        FusionStatus.Foreground = _bridge.ActiveSource == "ninguna" ? AmberBrush : GreenBrush;

        if (_bridge.FreeTrackOpen)
        {
            OutputStatus.Text = "Escribiendo en FT_SharedMem";
            OutputStatus.Foreground = fresh ? GreenBrush : AmberBrush;
            WriteRateText.Text = $"{_bridge.WriteRateHz:F0} Hz · 108 bytes · DataID 1";
        }
        else
        {
            OutputStatus.Text = "FT_SharedMem cerrada";
            OutputStatus.Foreground = RedBrush;
            WriteRateText.Text = "0 Hz";
        }

        if ((DateTime.UtcNow - _lastShimCheck).TotalSeconds >= 1.0)
        {
            _lastShimCheck = DateTime.UtcNow;
            TrackIRInstaller.Status status = TrackIRInstaller.GetStatus();
            _shimState = status.Installed ? "Instalado" : "No instalado";
            _shimDetail = status.Detail;
            ShimStatus.Text = _shimState;
            ShimStatus.Foreground = status.Installed ? GreenBrush : AmberBrush;
            ShimDetail.Text = _shimDetail;
        }
    }
}
