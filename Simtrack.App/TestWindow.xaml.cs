using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Simtrack.Core.Tracking;

namespace Simtrack.App;

/// <summary>
/// Modo de configuración y prueba: enseña la pose en vivo y permite ajustar
/// ganancias, suavizado e inversiones sin depender de ningún juego.
/// </summary>
public partial class TestWindow : Window
{
    private static readonly SolidColorBrush GreenBrush = new(Color.FromRgb(0x39, 0xD9, 0x8A));
    private static readonly SolidColorBrush AmberBrush = new(Color.FromRgb(0xE0, 0xB5, 0x52));

    private readonly BridgeService _bridge;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private bool _loading = true;

    public TestWindow(BridgeService bridge)
    {
        InitializeComponent();

        _bridge = bridge;
        LoadFromSettings();

        _timer.Tick += (_, _) => Refresh();
        _timer.Start();

        Closed += (_, _) => _timer.Stop();
    }

    private void LoadFromSettings()
    {
        _loading = true;

        PoseSettings s = _bridge.Settings;

        GainYawSlider.Value = Clamp(s.GainYaw, 0.2, 3.0);
        GainPitchSlider.Value = Clamp(s.GainPitch, 0.2, 3.0);
        GainRollSlider.Value = Clamp(s.GainRoll, 0.2, 3.0);
        RotationSmoothingSlider.Value = Clamp(s.RotationSmoothing, 0.0, 0.95);
        PositionSmoothingSlider.Value = Clamp(s.PositionSmoothing, 0.0, 0.95);

        InvertYawCheck.IsChecked = s.InvertYaw;
        InvertPitchCheck.IsChecked = s.InvertPitch;
        InvertRollCheck.IsChecked = s.InvertRoll;
        InvertXCheck.IsChecked = s.InvertX;
        InvertYCheck.IsChecked = s.InvertY;
        InvertZCheck.IsChecked = s.InvertZ;

        CurveYawSlider.Value = Clamp(s.CurveYaw, 0.3, 3.0);
        CurvePitchSlider.Value = Clamp(s.CurvePitch, 0.3, 3.0);
        CurveRollSlider.Value = Clamp(s.CurveRoll, 0.3, 3.0);
        DzYawSlider.Value = Clamp(s.DeadzoneYawDeg, 0.0, 3.0);
        DzPitchSlider.Value = Clamp(s.DeadzonePitchDeg, 0.0, 3.0);
        DzRollSlider.Value = Clamp(s.DeadzoneRollDeg, 0.0, 3.0);
        PredictionSlider.Value = Clamp(s.PredictionMs, 0.0, 120.0);
        FocalSlider.Value = Clamp(s.FocalPx, 400.0, 800.0);
        FocalAutoCheck.IsChecked = s.FocalAuto;
        AdvancedCheck.IsChecked = s.AdvancedMode;
        AdvancedPanel.Visibility = s.AdvancedMode ? Visibility.Visible : Visibility.Collapsed;
        MinQualitySlider.Value = Clamp(s.MinQuality * 100.0, 0.0, 100.0);
        UdpOutputCheck.IsChecked = s.UdpOutputEnabled;
        UdpPortBox.Text = s.UdpOutputPort.ToString();

        LoadProfiles();

        ExternalPosCombo.SelectedIndex = string.Equals(s.ExternalPositionUnit, "cm", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        ExternalAngCombo.SelectedIndex = string.Equals(s.ExternalAngleUnit, "deg", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        _loading = false;

        UpdateLabels();
    }

    private static double Clamp(double value, double min, double max)
    {
        return value < min ? min : (value > max ? max : value);
    }

    private void UpdateLabels()
    {
        GainYawText.Text = GainYawSlider.Value.ToString("F2");
        GainPitchText.Text = GainPitchSlider.Value.ToString("F2");
        GainRollText.Text = GainRollSlider.Value.ToString("F2");
        RotationSmoothingText.Text = RotationSmoothingSlider.Value.ToString("F2");
        PositionSmoothingText.Text = PositionSmoothingSlider.Value.ToString("F2");
        CurveYawText.Text = CurveYawSlider.Value.ToString("F2");
        CurvePitchText.Text = CurvePitchSlider.Value.ToString("F2");
        CurveRollText.Text = CurveRollSlider.Value.ToString("F2");
        DzYawText.Text = DzYawSlider.Value.ToString("F2");
        DzPitchText.Text = DzPitchSlider.Value.ToString("F2");
        DzRollText.Text = DzRollSlider.Value.ToString("F2");
        PredictionText.Text = PredictionSlider.Value.ToString("F0");
        FocalText.Text = FocalSlider.Value.ToString("F0");
        MinQualityText.Text = MinQualitySlider.Value.ToString("F0") + " %";
    }

    private void GainSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading)
            return;

        PoseSettings s = _bridge.Settings;

        s.GainYaw = Math.Round(GainYawSlider.Value, 2);
        s.GainPitch = Math.Round(GainPitchSlider.Value, 2);
        s.GainRoll = Math.Round(GainRollSlider.Value, 2);

        _bridge.ApplySettingsLive();
        UpdateLabels();
        StatusText.Text = "Ganancias aplicadas (pulsa GUARDAR para conservarlas).";
    }

    private void SmoothingSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading)
            return;

        PoseSettings s = _bridge.Settings;

        s.RotationSmoothing = Math.Round(RotationSmoothingSlider.Value, 3);
        s.PositionSmoothing = Math.Round(PositionSmoothingSlider.Value, 3);

        _bridge.ApplySettingsLive();
        UpdateLabels();
        StatusText.Text = "Suavizado aplicado (pulsa GUARDAR para conservarlo).";
    }

    private void InvertCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        PoseSettings s = _bridge.Settings;

        s.InvertYaw = InvertYawCheck.IsChecked == true;
        s.InvertPitch = InvertPitchCheck.IsChecked == true;
        s.InvertRoll = InvertRollCheck.IsChecked == true;
        s.InvertX = InvertXCheck.IsChecked == true;
        s.InvertY = InvertYCheck.IsChecked == true;
        s.InvertZ = InvertZCheck.IsChecked == true;

        _bridge.ApplySettingsLive();
        StatusText.Text = "Inversiones aplicadas (pulsa GUARDAR para conservarlas).";
    }

    private void TuningSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading)
            return;

        PoseSettings s = _bridge.Settings;

        s.CurveYaw = Math.Round(CurveYawSlider.Value, 2);
        s.CurvePitch = Math.Round(CurvePitchSlider.Value, 2);
        s.CurveRoll = Math.Round(CurveRollSlider.Value, 2);
        s.DeadzoneYawDeg = Math.Round(DzYawSlider.Value, 2);
        s.DeadzonePitchDeg = Math.Round(DzPitchSlider.Value, 2);
        s.DeadzoneRollDeg = Math.Round(DzRollSlider.Value, 2);
        s.PredictionMs = Math.Round(PredictionSlider.Value, 0);

        _bridge.ApplySettingsLive();
        UpdateLabels();
        StatusText.Text = "Curvas/zona muerta/predicción aplicadas (pulsa GUARDAR para conservarlas).";
    }

    private void LoadProfiles()
    {
        ProfilesCombo.ItemsSource = _bridge.ListProfiles();
    }

    private void SaveProfileButton_Click(object sender, RoutedEventArgs e)
    {
        string name = ProfileNameBox.Text;

        if (string.IsNullOrWhiteSpace(name) && ProfilesCombo.SelectedItem is string selected)
            name = selected;

        StatusText.Text = _bridge.SaveProfile(name);
        LoadProfiles();

        if (ProfilesCombo.Items.Count > 0 && string.IsNullOrEmpty(ProfileNameBox.Text))
            ProfilesCombo.SelectedItem = name;
    }

    private void LoadProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesCombo.SelectedItem is not string name)
        {
            StatusText.Text = "Elige un perfil de la lista.";
            return;
        }

        StatusText.Text = _bridge.LoadProfile(name);
        LoadFromSettings();
    }

    private void ExportProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesCombo.SelectedItem is not string name)
        {
            StatusText.Text = "Elige un perfil en la lista para exportarlo.";
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Exportar perfil",
            FileName = name + ".json",
            Filter = "Perfil Simtrack (*.json)|*.json",
            DefaultExt = ".json"
        };

        if (dialog.ShowDialog() != true)
            return;

        StatusText.Text = _bridge.ExportProfile(name, dialog.FileName);
    }

    private void ImportProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Importar perfil",
            Filter = "Perfil Simtrack (*.json)|*.json"
        };

        if (dialog.ShowDialog() != true)
            return;

        string message = _bridge.ImportProfile(dialog.FileName);
        StatusText.Text = message;

        if (message.StartsWith("Perfil importado: ", StringComparison.OrdinalIgnoreCase))
        {
            LoadProfiles();
            ProfilesCombo.SelectedItem = message.Substring("Perfil importado: ".Length).Trim();
        }
    }

    private void FocalSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading)
            return;

        _bridge.Settings.FocalPx = Math.Round(FocalSlider.Value, 0);
        _bridge.ApplySettingsLive();
        FocalText.Text = FocalSlider.Value.ToString("F0");
        StatusText.Text = "Focal guardada; pulsa REINICIAR KINECT para aplicarla.";
    }

    private void PresetSoothing_Click(object sender, RoutedEventArgs e) => ApplyPreset(PresetKind.Suave, "Suave");
    private void PresetBalanced_Click(object sender, RoutedEventArgs e) => ApplyPreset(PresetKind.Equilibrado, "Equilibrado");
    private void PresetAgile_Click(object sender, RoutedEventArgs e) => ApplyPreset(PresetKind.Agil, "Ágil");
    private void PresetSimracing_Click(object sender, RoutedEventArgs e) => ApplyPreset(PresetKind.Simracing, "Simracing");

    private void ApplyPreset(PresetKind kind, string label)
    {
        PresetLibrary.Apply(_bridge.Settings, kind);
        _bridge.ApplySettings();
        LoadFromSettings();
        StatusText.Text = $"Preset {label} aplicado y guardado (los perfiles no cambian).";
    }

    private void AdvancedCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        bool on = AdvancedCheck.IsChecked == true;
        _bridge.Settings.AdvancedMode = on;
        AdvancedPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _bridge.ApplySettingsLive();
    }

    private void FocalAutoCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        _bridge.Settings.FocalAuto = FocalAutoCheck.IsChecked == true;
        _bridge.ApplySettingsLive();
        StatusText.Text = "Focal automática guardada; pulsa REINICIAR KINECT para aplicarla.";
    }

    private void RestartKinectButton_Click(object sender, RoutedEventArgs e)
    {
        _bridge.ApplySettings();
        _bridge.RestartKinectHost();
        StatusText.Text = "Kinect reiniciado con la focal nueva.";
    }

    private void ExternalUnit_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;

        PoseSettings s = _bridge.Settings;

        s.ExternalPositionUnit = ExternalPosCombo.SelectedIndex == 1 ? "cm" : "m";
        s.ExternalAngleUnit = ExternalAngCombo.SelectedIndex == 1 ? "deg" : "rad";

        _bridge.ApplySettingsLive();
        StatusText.Text = "Unidades del tracker externo aplicadas (pulsa GUARDAR para conservarlas).";
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        _bridge.ApplySettings();
        StatusText.Text = "Ajustes guardados en simtrack.settings.json.";
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        PoseSettings s = _bridge.Settings;

        s.GainX = s.GainY = s.GainZ = 1.0;
        s.GainYaw = s.GainPitch = s.GainRoll = 1.0;
        s.RotationSmoothing = 0.15;
        s.PositionSmoothing = 0.25;
        s.InvertX = true;
        s.InvertY = s.InvertZ = false;
        s.InvertYaw = s.InvertPitch = s.InvertRoll = false;
        s.CurveYaw = s.CurvePitch = s.CurveRoll = 1.0;
        s.DeadzoneYawDeg = s.DeadzonePitchDeg = s.DeadzoneRollDeg = 0.0;
        s.PredictionMs = 0.0;
        s.FocalAuto = true;
        s.MinQuality = 0.0;
        s.UdpOutputEnabled = false;
        s.UdpOutputPort = 4252;

        _bridge.ApplySettings();
        LoadFromSettings();
        StatusText.Text = "Valores por defecto restaurados y guardados.";
    }

    private void RecenterButton_Click(object sender, RoutedEventArgs e)
    {
        _bridge.Recenter("Prueba");
        StatusText.Text = "Recentrado promediado durante ~0,5 s.";
    }

    private void RecenterPositionButton_Click(object sender, RoutedEventArgs e)
    {
        _bridge.Recenter("Prueba (posición)", true, false);
        StatusText.Text = "Posición recentrada (giro intacto).";
    }

    private void RecenterRotationButton_Click(object sender, RoutedEventArgs e)
    {
        _bridge.Recenter("Prueba (giro)", false, true);
        StatusText.Text = "Giro recentrado (posición intacta).";
    }

    private void MinQualitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading)
            return;

        _bridge.Settings.MinQuality = Math.Round(MinQualitySlider.Value / 100.0, 2);
        _bridge.ApplySettingsLive();
        UpdateLabels();
        StatusText.Text = "Confianza mínima aplicada (pulsa GUARDAR para conservarla).";
    }

    private void UdpOutputCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;

        _bridge.Settings.UdpOutputEnabled = UdpOutputCheck.IsChecked == true;
        _bridge.ApplySettingsLive();
        StatusText.Text = "Salida UDP guardada hacia " + _bridge.Settings.UdpOutputHost + ":" +
            _bridge.Settings.UdpOutputPort + " (pulsa GUARDAR para conservarla).";
    }

    private void UdpPortBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading)
            return;

        if (int.TryParse(UdpPortBox.Text, out int port) && port >= 1024 && port <= 65535)
        {
            _bridge.Settings.UdpOutputPort = port;
            _bridge.ApplySettingsLive();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void Refresh()
    {
        PoseSample pose = _bridge.CurrentPose;

        double yaw = pose.Yaw * 180 / Math.PI;
        double pitch = pose.Pitch * 180 / Math.PI;
        double roll = pose.Roll * 180 / Math.PI;

        ReadoutText.Text = string.Format(
            "X {0,7:F2} cm   Y {1,7:F2} cm   Z {2,7:F2} cm\nYaw {3,7:F2}°   Pitch {4,7:F2}°   Roll {5,7:F2}°",
            pose.X, pose.Y, pose.Z, yaw, pitch, roll);

        bool fresh = _bridge.KinectFresh || _bridge.ExternalFresh;
        SourceText.Text = $"Fuente: {_bridge.ActiveSource} · salida {_bridge.WriteRateHz:F0} Hz · "
                          + $"calidad {_bridge.CurrentQuality * 100.0:F0}% (y {_bridge.CurrentQualityYaw * 100.0:F0} p {_bridge.CurrentQualityPitch * 100.0:F0} r {_bridge.CurrentQualityRoll * 100.0:F0}) · "
                          + (_bridge.CurrentLatencyMs >= 0 ? $"latencia {_bridge.CurrentLatencyMs:F0} ms · " : "")
                          + (fresh ? "tracking activo" : "sin datos");
        SourceText.Foreground = fresh ? GreenBrush : AmberBrush;

        Simtrack.Communication.HostTelemetry? host = _bridge.LastHostTelemetry;

        if (host is not null && _bridge.HostTelemetryFresh)
        {
            TelemetryText.Text =
                $"Host {host.Mode}: {host.Fps:F0} fps · det {host.DetectP50Ms:F1}/{host.DetectP95Ms:F1} ms · " +
                $"LBF {host.LbfP50Ms:F1}/{host.LbfP95Ms:F1} ms · PnP {host.PnpP50Ms:F2}/{host.PnpP95Ms:F2} ms · " +
                $"filtro {host.FilterP50Ms:F2}/{host.FilterP95Ms:F2} ms · edad {host.AgeP50Ms:F1}/{host.AgeP95Ms:F1} ms · " +
                $"distancia {host.DistanceCm:F0} cm · focal {host.FocalPx:F0} ± {host.FocalSpreadPx:F1} px" +
                (host.DistanceCm > 0 && host.DistanceCm < 80 ? " (demasiado cerca: aléjate)" : host.DistanceCm > 150 ? " (demasiado lejos: acércate)" : "") + "\n" +
                $"Aceptadas {host.Accepted:F0} · sin cara {host.NoFace:F0} · error {host.Err:F0} · gate {host.Gate:F0} · " +
                $"rango {host.Range:F0} · pico {host.Spike:F0}\n" +
                $"App: {_bridge.KinectPoseHz:F1} poses/s · filtro {_bridge.AppFilterP50Ms:F2}/{_bridge.AppFilterP95Ms:F2} ms · " +
                $"salida {_bridge.WriteRateHz:F0} Hz";
        }
        else
        {
            TelemetryText.Text =
                $"App: {_bridge.KinectPoseHz:F1} poses/s · filtro {_bridge.AppFilterP50Ms:F2}/{_bridge.AppFilterP95Ms:F2} ms · " +
                $"salida {_bridge.WriteRateHz:F0} Hz (sin telemetria del host)";
        }

        // El punto sigue la cabeza: yaw a izquierda/derecha, pitch arriba/abajo,
        // roll inclina el óvalo.
        double nx = Clamp(yaw, -45, 45) / 45.0;
        double ny = Clamp(pitch, -35, 35) / 35.0;

        HeadTranslate.X = nx * 160;
        HeadTranslate.Y = -ny * 110;
        HeadRotate.Angle = roll;

        // La cara se aplasta un poco al girarla (efecto de perspectiva).
        double squash = 1.0 - Math.Abs(nx) * 0.25;
        HeadScale.ScaleX = squash;
    }
}
