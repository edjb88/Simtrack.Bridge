using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Simtrack.Communication;
using Simtrack.Core.Tracking;

namespace Simtrack.App;

/// <summary>
/// Asistente de primer arranque (5.1): sensor/driver, colocación, prueba de ejes,
/// TrackIR y resumen. Se abre cuando se crean los ajustes por primera vez y se
/// puede relanzar desde AJUSTES → ABRIR ASISTENTE.
/// </summary>
public partial class FirstRunWindow : Window
{
    private const int TotalSteps = 5;

    private readonly BridgeService _bridge;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    private int _step;
    private bool _rangeReady;
    private double _minYaw, _maxYaw, _minPitch, _maxPitch, _minRoll, _maxRoll;
    private DateTime _lastTrackirCheck = DateTime.MinValue;
    private TrackIRInstaller.Status _trackir = new();

    private static readonly Brush Green = new SolidColorBrush(Color.FromRgb(0x39, 0xD9, 0x8A));
    private static readonly Brush Amber = new SolidColorBrush(Color.FromRgb(0xE0, 0xB5, 0x52));
    private static readonly Brush Red = new SolidColorBrush(Color.FromRgb(0xE0, 0x52, 0x52));

    public FirstRunWindow(BridgeService bridge)
    {
        InitializeComponent();
        _bridge = bridge;

        Loaded += (_, _) =>
        {
            ShowStep(0);
            _timer.Start();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            MarkDone();
        };
        _timer.Tick += (_, _) => Refresh();
    }

    private static string PendingPath => SimtrackPaths.LogPath("wizard.pending");
    private static string DonePath => SimtrackPaths.LogPath("wizard.done");

    /// <summary>True mientras el asistente del primer arranque esté pendiente.</summary>
    public static bool IsPending()
    {
        try { return File.Exists(PendingPath); }
        catch { return false; }
    }

    private static void MarkDone()
    {
        try
        {
            if (File.Exists(PendingPath))
                File.Delete(PendingPath);

            File.WriteAllText(DonePath, DateTime.Now.ToString("s"));
        }
        catch
        {
        }
    }

    private void ShowStep(int index)
    {
        _step = index;

        SensorPanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PlacementPanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        TestPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        TrackirPanel.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
        SummaryPanel.Visibility = index == 4 ? Visibility.Visible : Visibility.Collapsed;

        StepCounterText.Text = $"Paso {index + 1} de {TotalSteps}";
        BackButton.IsEnabled = index > 0;
        NextButton.Content = index == TotalSteps - 1 ? "TERMINAR" : "SIGUIENTE";

        if (index == 2)
        {
            _rangeReady = false;
            PoseSettings s = _bridge.Settings;
            InvertYawCheck.IsChecked = s.InvertYaw;
            InvertPitchCheck.IsChecked = s.InvertPitch;
            InvertRollCheck.IsChecked = s.InvertRoll;
        }

        if (index == 3)
            _lastTrackirCheck = DateTime.MinValue;

        Refresh();
    }

    private void Refresh()
    {
        switch (_step)
        {
            case 0: RefreshSensor(); break;
            case 1: RefreshPlacement(); break;
            case 2: RefreshTest(); break;
            case 3: RefreshTrackIr(); break;
            case 4: RefreshSummary(); break;
        }
    }

    private void RefreshSensor()
    {
        if (_bridge.ExternalFresh)
        {
            SetStatus(SensorStatusText, Green, "Tracker externo activo (OpenTrack / UDP 4247): puedes saltar la parte del Kinect.");
            return;
        }

        if (_bridge.HostTelemetryFresh)
        {
            HostTelemetry? host = _bridge.LastHostTelemetry;
            double fps = host?.Fps ?? 0.0;
            SetStatus(SensorStatusText, Green, $"Sensor OK: el puente responde (modo {host?.Mode}, {fps:F0} fps).");
            return;
        }

        if (!_bridge.IsRunning)
        {
            SetStatus(SensorStatusText, Red, "El motor está detenido. Pulsa INICIAR en la ventana principal y vuelve aquí.");
            return;
        }

        SetStatus(SensorStatusText, Amber, "Esperando al sensor… Si no aparece en unos segundos, revisa el cable y el driver libusbK (Zadig).");
    }

    private void RefreshPlacement()
    {
        if (_bridge.ExternalFresh)
        {
            SetStatus(PlacementStatusText, Green, "Tracker externo activo: la colocación del Kinect no aplica.");
            return;
        }

        HostTelemetry? host = _bridge.LastHostTelemetry;

        if (_bridge.HostTelemetryFresh && host is not null)
        {
            double dist = host.DistanceCm;

            if (_bridge.KinectFresh)
            {
                bool inRange = dist >= 80 && dist <= 150;
                string extra = dist < 80 ? " Estás algo cerca: lo ideal son 80-150 cm."
                    : dist > 150 ? " Estás algo lejos: acércate (80-150 cm es lo ideal)."
                    : " Distancia correcta.";
                SetStatus(PlacementStatusText, inRange ? Green : Amber, $"Cara detectada a {dist:F0} cm.{extra}");
            }
            else
            {
                SetStatus(PlacementStatusText, Amber, "No se ve la cara. Colócate de frente al sensor, a 80-150 cm, con la cara despejada.");
            }

            return;
        }

        if (!_bridge.IsRunning)
        {
            SetStatus(PlacementStatusText, Red, "El motor está detenido. Pulsa INICIAR en la ventana principal.");
            return;
        }

        SetStatus(PlacementStatusText, Amber, "Esperando datos del sensor…");
    }

    private void RefreshTest()
    {
        if (!_bridge.IsRunning)
        {
            ReadoutText.Text = "Yaw —   Pitch —   Roll —";
            SetStatus(MotionText, Red, "El motor está detenido.");
            return;
        }

        if (!_bridge.KinectFresh && !_bridge.ExternalFresh)
        {
            ReadoutText.Text = "Yaw —   Pitch —   Roll —";
            _rangeReady = false;
            SetStatus(MotionText, Amber, "Sin pose: revisa la colocación (paso 2).");
            return;
        }

        PoseSample pose = _bridge.CurrentPose;
        double yaw = pose.Yaw * 180.0 / Math.PI;
        double pitch = pose.Pitch * 180.0 / Math.PI;
        double roll = pose.Roll * 180.0 / Math.PI;

        ReadoutText.Text = $"Yaw {yaw,6:F1}°   Pitch {pitch,6:F1}°   Roll {roll,6:F1}°";

        if (!_rangeReady)
        {
            _minYaw = _maxYaw = yaw;
            _minPitch = _maxPitch = pitch;
            _minRoll = _maxRoll = roll;
            _rangeReady = true;
        }
        else
        {
            _minYaw = Math.Min(_minYaw, yaw); _maxYaw = Math.Max(_maxYaw, yaw);
            _minPitch = Math.Min(_minPitch, pitch); _maxPitch = Math.Max(_maxPitch, pitch);
            _minRoll = Math.Min(_minRoll, roll); _maxRoll = Math.Max(_maxRoll, roll);
        }

        double rangeYaw = _maxYaw - _minYaw;
        double rangePitch = _maxPitch - _minPitch;
        double rangeRoll = _maxRoll - _minRoll;

        if (rangeYaw > 2.5 || rangePitch > 2.5 || rangeRoll > 2.5)
            SetStatus(MotionText, Green, $"Movimiento detectado (amplitud yaw {rangeYaw:F0}°, pitch {rangePitch:F0}°, roll {rangeRoll:F0}°).");
        else
            SetStatus(MotionText, Amber, "Mueve la cabeza a los lados, arriba/abajo y ladéala; aún no se detecta movimiento.");
    }

    private TrackIRInstaller.Status TrackirStatus()
    {
        if ((DateTime.UtcNow - _lastTrackirCheck).TotalSeconds >= 1.5)
        {
            _lastTrackirCheck = DateTime.UtcNow;
            _trackir = TrackIRInstaller.GetStatus();
        }

        return _trackir;
    }

    private void RefreshTrackIr()
    {
        TrackIRInstaller.Status status = TrackirStatus();
        TrackIrStatusText.Foreground = status.Installed ? Green : Amber;
        TrackIrStatusText.Text = status.Installed ? "Instalado: " + status.Detail : "Pendiente: " + status.Detail;
    }

    private void RefreshSummary()
    {
        string sensor = _bridge.ExternalFresh ? "Tracker externo activo"
            : _bridge.HostTelemetryFresh ? "Kinect respondiendo"
            : _bridge.IsRunning ? "Esperando al sensor"
            : "Motor detenido";

        TrackIRInstaller.Status status = TrackirStatus();
        string trackir = status.Installed ? "TrackIR/NPClient instalado" : "TrackIR/NPClient pendiente (puedes instalarlo más tarde)";
        string freeTrack = _bridge.FreeTrackOpen ? "Salida FreeTrack abierta" : "Salida FreeTrack cerrada";

        SummaryStatusText.Text = $"Sensor: {sensor}\n{trackir}\n{freeTrack}";
        SummaryStatusText.Foreground = (_bridge.ExternalFresh || _bridge.HostTelemetryFresh) && status.Installed ? Green : Amber;
    }

    private static void SetStatus(TextBlock target, Brush color, string text)
    {
        target.Foreground = color;
        target.Text = text;
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_step > 0)
            ShowStep(_step - 1);
    }

    private void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (_step < TotalSteps - 1)
            ShowStep(_step + 1);
        else
            Close();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void InvertCheck_Click(object sender, RoutedEventArgs e)
    {
        PoseSettings s = _bridge.Settings;
        s.InvertYaw = InvertYawCheck.IsChecked == true;
        s.InvertPitch = InvertPitchCheck.IsChecked == true;
        s.InvertRoll = InvertRollCheck.IsChecked == true;
        _bridge.ApplySettings();
    }

    private void RecenterButton_Click(object sender, RoutedEventArgs e)
    {
        _bridge.Recenter("Asistente");
        _rangeReady = false;
    }

    private void OpenTestButton_Click(object sender, RoutedEventArgs e)
    {
        new TestWindow(_bridge) { Owner = this }.Show();
    }

    private void DiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        new DiagnosticsWindow(_bridge) { Owner = this }.Show();
    }

    private void InstallTrackIrButton_Click(object sender, RoutedEventArgs e)
    {
        string result = TrackIRInstaller.Install();
        TrackIrHintText.Text = result;
        _lastTrackirCheck = DateTime.MinValue;
        Refresh();
    }

    private void ZadigButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // Igual que en DIAGNÓSTICO: buscar zadig.exe en sitios habituales.
            var candidates = new[]
            {
                System.IO.Path.Combine(AppContext.BaseDirectory, "zadig.exe"),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "zadig.exe"),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "zadig.exe")
            };

            string? found = candidates.FirstOrDefault(File.Exists);

            if (found is not null)
            {
                Process.Start(new ProcessStartInfo(found) { UseShellExecute = true });
                SensorHintText.Text = "Zadig abierto. Elige «Xbox NUI Camera», driver libusbK y Replace Driver. Después pulsa REINICIAR en la ventana principal.";
                return;
            }

            Process.Start(new ProcessStartInfo("https://zadig.akeo.ie/") { UseShellExecute = true });
            SensorHintText.Text = "No encontré zadig.exe en este PC; se abrió la web oficial. Descárgalo, instálalo y vuelve a pulsar ABRIR ZADIG.";
        }
        catch (Exception ex)
        {
            SensorHintText.Text = "No se pudo abrir Zadig: " + ex.Message;
        }
    }
}
