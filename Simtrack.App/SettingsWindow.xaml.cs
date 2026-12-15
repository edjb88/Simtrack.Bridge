using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace Simtrack.App;

public partial class SettingsWindow : Window
{
    private readonly BridgeService _bridge;

    public SettingsWindow(BridgeService bridge)
    {
        InitializeComponent();
        _bridge = bridge;

        StatusText.Text = $"Fuente activa: {DescribeSource()}";
        AutostartCheck.IsChecked = IsAutostart();

        // Herramientas de desarrollo: solo visibles con devtools.flag presente,
        // junto a la app O en %LocalAppData%\Simtrack (como dice la documentación).
        if (File.Exists(SimtrackPaths.LogPath("devtools.flag")) ||
            File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "devtools.flag")))
        {
            DevSeparator.Visibility = Visibility.Visible;
            DevHeader.Visibility = Visibility.Visible;
            DevText.Visibility = Visibility.Visible;
            ReferenceCaptureButton.Visibility = Visibility.Visible;
        }

        Closed += (_, _) => { };
    }

    private string DescribeSource()
    {
        return _bridge.ActiveSource switch
        {
            "Kinect" => "Kinect v1",
            "OpenTrack" => "Tracker externo (OpenTrack / UDP 4247)",
            _ => "sin datos de tracking"
        };
    }

    private void CalibrateButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_bridge.IsRunning)
        {
            StatusText.Text = "El motor está detenido: pulsa INICIAR en la ventana principal.";
            return;
        }

        if (!_bridge.KinectFresh && !_bridge.ExternalFresh)
        {
            StatusText.Text = "No hay datos de tracking. Colócate frente al sensor y vuelve a intentarlo.";
            return;
        }

        var window = new CalibrationWindow(_bridge) { Owner = this };
        window.ShowDialog();

        StatusText.Text = window.ResultMessage ?? "Calibración cerrada.";
    }

    private void ReferenceCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_bridge.IsRunning)
        {
            StatusText.Text = "El motor está detenido: pulsa INICIAR en la ventana principal.";
            return;
        }

        var window = new ReferenceCaptureWindow(_bridge) { Owner = this };
        window.ShowDialog();

        StatusText.Text = window.ResultMessage ?? "Captura de referencia cerrada.";
    }

    private void CameraUpButton_Click(object sender, RoutedEventArgs e)
    {
        AdjustCamera(5);
    }

    private void CameraDownButton_Click(object sender, RoutedEventArgs e)
    {
        AdjustCamera(-5);
    }

    private void AdjustCamera(int delta)
    {
        CameraStatusText.Text = "Moviendo el motor…";
        string reply = _bridge.SetKinectAngle(delta);
        CameraStatusText.Text = reply.StartsWith("angle=")
            ? $"Motor a {reply.Substring("angle=".Length)}°."
            : "No se pudo mover el motor: " + reply;
    }

    private void RestoreTrackIRButton_Click(object sender, RoutedEventArgs e)
    {
        TrackIRStatusText.Text = TrackIRInstaller.RestorePrevious();
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "SimtrackBridge";

    private static bool IsAutostart()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string value && value.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private void AutostartCheck_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);

            if (AutostartCheck.IsChecked == true)
            {
                string exe = Environment.ProcessPath ?? System.Reflection.Assembly.GetEntryAssembly()?.Location ?? string.Empty;
                key.SetValue(RunValue, "\"" + exe + "\"");
                AutostartNote.Text = "Se iniciara con Windows: " + exe;
            }
            else
            {
                key.DeleteValue(RunValue, false);
                AutostartNote.Text = "Ya no se inicia con Windows.";
            }
        }
        catch (Exception ex)
        {
            AutostartNote.Text = "No se pudo cambiar: " + ex.Message;
        }
    }

    private void WizardButton_Click(object sender, RoutedEventArgs e)
    {
        Window? owner = Owner;
        Close();
        new FirstRunWindow(_bridge) { Owner = owner }.Show();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
