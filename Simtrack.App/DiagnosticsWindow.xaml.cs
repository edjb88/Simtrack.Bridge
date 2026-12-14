using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using IOPath = System.IO.Path;

namespace Simtrack.App;

/// <summary>
/// Diagnóstico con semáforos: sensor/driver, detección, profundidad, salida
/// FreeTrack y registro de TrackIR/NPClient, leyendo el log del host y el
/// estado en vivo del puente.
/// </summary>
public partial class DiagnosticsWindow : Window
{
    private static readonly SolidColorBrush Green = new(Color.FromRgb(0x39, 0xD9, 0x8A));
    private static readonly SolidColorBrush Amber = new(Color.FromRgb(0xE0, 0xB5, 0x52));
    private static readonly SolidColorBrush Red = new(Color.FromRgb(0xE0, 0x52, 0x52));

    private readonly BridgeService _bridge;
    private readonly StringBuilder _summary = new();

    public DiagnosticsWindow(BridgeService bridge)
    {
        InitializeComponent();

        _bridge = bridge;
        Refresh();
    }

    private void AddCheck(string title, SolidColorBrush color, string detail)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var dot = new Ellipse
        {
            Width = 11,
            Height = 11,
            Fill = color,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 0, 0)
        };

        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13 });
        text.Children.Add(new TextBlock { Text = detail, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x91, 0xA0, 0xB5)), TextWrapping = TextWrapping.Wrap });

        Grid.SetColumn(text, 1);
        row.Children.Add(dot);
        row.Children.Add(text);
        ChecksPanel.Children.Add(row);

        _summary.AppendLine($"{(color == Green ? "OK" : color == Amber ? "AVISO" : "FALLO")}  {title}: {detail}");
    }

    private static List<string> ReadTail(string path, int lines)
    {
        var result = new List<string>();

        try
        {
            if (File.Exists(path))
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);

                var all = new List<string>();
                string? line;

                while ((line = reader.ReadLine()) is not null)
                    all.Add(line);

                result.AddRange(all.TakeLast(lines));
            }
        }
        catch
        {
        }

        return result;
    }

    private void Refresh()
    {
        ChecksPanel.Children.Clear();
        _summary.Clear();

        bool kinectFresh = _bridge.KinectFresh;
        bool anyFresh = kinectFresh || _bridge.ExternalFresh;

        // 1. Puente del Kinect
        if (_bridge.KinectPackets > 20 && kinectFresh)
            AddCheck("Puente del Kinect", Green, $"Recibiendo pose ({_bridge.KinectPackets:N0} paquetes, ~{_bridge.WriteRateHz:F0} Hz de salida).");
        else if (_bridge.KinectPackets > 0)
            AddCheck("Puente del Kinect", Amber, $"Ha llegado alguna pose ({_bridge.KinectPackets:N0}) pero no está fresca; ¿cara fuera de cuadro?");
        else
            AddCheck("Puente del Kinect", Red, "No llega ninguna pose. Revisa el sensor y el driver (abajo).");

        // 2. Log del host: sensor, driver, profundidad, USB
        string logPath = SimtrackPaths.LogPath("kinect.log");
        List<string> tail = ReadTail(logPath, 60);
        string joined = string.Join("\n", tail);

        if (joined.Contains("Freenect: dispositivos=") && !joined.Contains("Freenect: dispositivos=0"))
            AddCheck("Sensor y driver (libfreenect)", Green, "Kinect detectado con libusbK.");
        else if (joined.Contains("dispositivos=0") || joined.Contains("No hay ningun sensor Kinect conectado"))
            AddCheck("Sensor y driver (libfreenect)", Red, "No se ve el sensor. Usa Zadig (administrador) y pon el driver libusbK a \"Xbox NUI Camera\". Después vuelve a abrir la app.");
        else if (tail.Count == 0)
            AddCheck("Sensor y driver (libfreenect)", Amber, "Todavía no hay log del host (" + logPath + ").");
        else
            AddCheck("Sensor y driver (libfreenect)", Amber, "El log no confirma el sensor; mira las últimas líneas.");

        // 3. Detección
        if (kinectFresh)
            AddCheck("Cara detectada", Green, "Hay pose de la cara (yaw/pitch/roll en marcha).");
        else if (_bridge.ExternalFresh)
            AddCheck("Cara detectada", Amber, "Usando tracker externo (Kinect sin pose).");
        else
            AddCheck("Cara detectada", Red, "Sin pose. Colócate a 1-1,5 m, con la cara en el encuadre y buena luz.");

        Simtrack.Communication.HostTelemetry? host = _bridge.LastHostTelemetry;

        if (host is not null && _bridge.HostTelemetryFresh)
        {
            double dist = host.DistanceCm;

            if (dist >= 80 && dist <= 150)
                AddCheck("Distancia al sensor", Green, $"{dist:F0} cm (rango óptimo 80-150 cm).");
            else if (dist > 0)
                AddCheck("Distancia al sensor", Amber, $"{dist:F0} cm: " + (dist < 80 ? "demasiado cerca, aléjate." : "demasiado lejos, acércate (óptimo 80-150 cm)."));
            else
                AddCheck("Distancia al sensor", Amber, "Sin dato de profundidad.");
        }
        else
        {
            AddCheck("Distancia al sensor", Amber, "Sin telemetría del host.");
        }

        // 4. Profundidad / USB
        string lastReport = tail.LastOrDefault(l => l.Contains("freenect frames=")) ?? string.Empty;

        if (lastReport.Contains("prof=ok"))
            AddCheck("Profundidad (USB)", Green, "Profundidad estable.");
        else if (lastReport.Contains("prof=inestable"))
            AddCheck("Profundidad (USB)", Amber, "Profundidad inestable: prueba un puerto USB 2.0 y evita hubs.");
        else
            AddCheck("Profundidad (USB)", Amber, "Sin dato reciente de profundidad.");

        // 5. Salida FreeTrack
        if (_bridge.FreeTrackOpen && _bridge.WriteRateHz > 50)
            AddCheck("Salida FreeTrack 2.0", Green, $"FT_SharedMem abierta, escribiendo a ~{_bridge.WriteRateHz:F0} Hz.");
        else if (_bridge.FreeTrackOpen)
            AddCheck("Salida FreeTrack 2.0", Amber, "Abierta pero sin tasa de escritura; esperando pose.");
        else
            AddCheck("Salida FreeTrack 2.0", Red, "FT_SharedMem cerrada: el motor está detenido o no arrancó.");

        // 6. Registro TrackIR/NPClient
        TrackIRInstaller.Status trackIr = TrackIRInstaller.GetStatus();

        if (trackIr.Installed)
            AddCheck("TrackIR / NPClient", Green, trackIr.Detail);
        else
            AddCheck("TrackIR / NPClient", Amber, trackIr.Detail + ". Pulsa INSTALAR TRACKIR en la ventana principal.");

        // 7. Datos: informativo; verde si ya hay ajustes guardados y la
        // carpeta de datos existe, ámbar solo en el primer arranque.
        bool settingsSaved = File.Exists(SimtrackPaths.SettingsPath);
        AddCheck("Ajustes y logs", settingsSaved ? Green : Amber,
            (settingsSaved ? "" : "Aún sin ajustes guardados (se crean al guardar en AJUSTES).\n")
            + "Ajustes: " + SimtrackPaths.SettingsPath
            + "\nLog del Kinect: " + logPath
            + "\nPerfiles: " + _bridge.ProfilesDirectory);

        SummaryText.Text = anyFresh
            ? "Tracking activo. Copia este diagnóstico si algo no cuadra con un juego."
            : "Resumen: " + _summary.ToString().Replace("\r", "").Replace("\n", " | ");
    }

    private void RecheckButton_Click(object sender, RoutedEventArgs e)
    {
        Refresh();
    }

    private void ZadigButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // Buscar zadig.exe en sitios habituales o junto a la app.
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
                SummaryText.Text = "Zadig abierto. Elige \"Xbox NUI Camera\", driver libusbK y Replace Driver. Para volver al driver de Microsoft: Administrador de dispositivos, desinstalar el dispositivo (marcar borrar software) y Buscar cambios de hardware.";
                return;
            }

            // Si no esta, abrir la web oficial de Zadig.
            Process.Start(new ProcessStartInfo("https://zadig.akeo.ie/") { UseShellExecute = true });
            SummaryText.Text = "No encontre zadig.exe en este PC; se abrio la web oficial para descargarlo. Instalalo y vuelve a pulsar ZADIG.";
        }
        catch (Exception ex)
        {
            SummaryText.Text = "No se pudo abrir Zadig: " + ex.Message;
        }
    }

    private void DevicesButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private void FolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string dir = IOPath.GetDirectoryName(SimtrackPaths.SettingsPath) ?? SimtrackPaths.DataDirectory;
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_summary.ToString());
            SummaryText.Text = "Diagnóstico copiado al portapapeles.";
        }
        catch
        {
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
