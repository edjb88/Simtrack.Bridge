using System.Windows;

namespace Simtrack.App;

public partial class SettingsWindow : Window
{
    private readonly BridgeService _bridge;

    public SettingsWindow(BridgeService bridge)
    {
        InitializeComponent();
        _bridge = bridge;

        StatusText.Text = $"Fuente activa: {DescribeSource()}";

        Closed += (_, _) => { };
    }

    private string DescribeSource()
    {
        return _bridge.ActiveSource switch
        {
            "Kinect+iPhone" => "Kinect (posición) + iPhone (rotación)",
            "Kinect" => "Kinect v1 (esqueleto)",
            "OpenTrack" => "OpenTrack / KinectCam (IR)",
            "iPhone" => "iPhone TrueDepth",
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

        if (!_bridge.IphoneFresh && !_bridge.KinectFresh && !_bridge.ExternalFresh)
        {
            StatusText.Text = "No hay datos de tracking. Colócate frente al sensor (o abre la app del iPhone) y vuelve a intentarlo.";
            return;
        }

        var window = new CalibrationWindow(_bridge) { Owner = this };
        window.ShowDialog();

        StatusText.Text = window.ResultMessage ?? "Calibración cerrada.";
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

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
