using System.ComponentModel.Composition;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using Amethyst.Plugins.Contract;

namespace plugin_SimtrackBridge;

/// <summary>
/// Servicio de Amethyst (K2VR) que reenvía la pose de la cabeza al
/// <c>ExternalPoseReceiver</c> de Simtrack.Bridge por UDP, en el formato
/// OpenTrack: 6 doubles little-endian (x, y, z en metros; yaw, pitch y roll
/// en radianes). Con eso, cualquier dispositivo que alimente a Amethyst
/// (Kinect v2/360, owoTrack, PSMove...) puede usar el emulador TrackIR de
/// Simtrack.Bridge sin cambios en esta aplicación.
///
/// Convenciones: Amethyst/OpenVR usa +X derecha, +Y arriba, -Z adelantado;
/// Simtrack espera +Z adelantado, así que la Z se envía negada. Los ejes se
/// pueden invertir desde los ajustes de Simtrack.Bridge si hiciera falta.
/// </summary>
[Export(typeof(IServiceEndpoint))]
[ExportMetadata("Name", "Simtrack Bridge")]
[ExportMetadata("Guid", "EDJB88-SIMTRACK-AME2-SNDP-SIMTRACKBRIDGE")]
[ExportMetadata("Publisher", "edjb88")]
[ExportMetadata("Version", "1.0.0")]
[ExportMetadata("Website", "https://github.com/edjb88/Simtrack.Bridge")]
public class SimtrackBridgeEndpoint : IServiceEndpoint
{
    private const int DefaultPort = 4247;
    private const string DefaultHost = "127.0.0.1";

    private UdpClient? _udp;
    private string _targetHost = DefaultHost;
    private int _targetPort = DefaultPort;
    private long _sent;
    private long _errors;
    private bool _noListenerWarned;

    [Import(typeof(IAmethystHost))]
    private IAmethystHost Host { get; set; } = null!;

    // ---- Miembros triviales del contrato (sin UI ni atajos de teclado) ----

    public Task ProcessKeyInput(IKeyInputAction action, object? data, TrackerType? receiver, CancellationToken? token = null)
        => Task.CompletedTask;

    public bool IsSettingsDaemonSupported => false;

#pragma warning disable CS8603 // el contrato permite un root nulo cuando no hay UI
    public object SettingsInterfaceRoot => null!;
#pragma warning restore CS8603

    public int ServiceStatus => _udp is null ? -1 : 0;

    public string ServiceStatusString => _udp is null
        ? "Simtrack Bridge: sin iniciar"
        : $"Simtrack Bridge: enviando a {_targetHost}:{_targetPort} ({_sent} paquetes)";

    public Uri ErrorDocsUri => new("https://github.com/edjb88/Simtrack.Bridge/tree/master/amethyst");

    public Dictionary<TrackerType, SortedSet<IKeyInputAction>> SupportedInputActions { get; } = new();

    public SortedSet<TrackerType> AdditionalSupportedTrackerTypes { get; } = new();

    public bool AutoStartAmethyst { get => false; set { } }

    public bool AutoCloseAmethyst { get => false; set { } }

    public InputActions ControllerInputActions { get => null!; set { } }

    public bool CanAutoStartAmethyst => false;

    public bool IsRestartOnChangesNeeded => false;

    public bool IsAmethystVisible => true;

    public string TrackingSystemName => "Simtrack Bridge";

    public (Vector3 Position, Quaternion Orientation)? HeadsetPose => null;

    public void DisplayToast((string Title, string Text) message)
        => Host?.Log($"Simtrack Bridge toast: {message.Title} — {message.Text}");

    public bool? RequestServiceRestart(string reason, bool wantReply = false)
        => wantReply ? false : null;

    public TrackerBase GetTrackerPose(string contains, bool canBeFromAmethyst = true) => null!;

    public Task<(int Status, string StatusMessage, long PingTime)> TestConnection()
        => Task.FromResult((_udp is null ? -1 : 0, _udp is null ? "Sin iniciar" : "OK", 0L));

    public Task<IEnumerable<(TrackerBase Tracker, bool Success)>> SetTrackerStates(
        IEnumerable<TrackerBase> trackerBases, bool wantReply = true)
        => Task.FromResult(trackerBases.Select(t => (t, true)));

    // ---- Ciclo de vida ----

    public int Initialize()
    {
        try
        {
            LoadSettings();

            _udp?.Dispose();
            _udp = new UdpClient(AddressFamily.InterNetwork);
            _noListenerWarned = false;

            Host?.Log($"Simtrack Bridge: enviando la cabeza a {_targetHost}:{_targetPort} (UDP, formato OpenTrack).");
            return 0;
        }
        catch (Exception ex)
        {
            Host?.Log($"Simtrack Bridge: error al iniciar: {ex.Message}", LogSeverity.Fatal);
            return -1;
        }
    }

    public void OnLoad()
    {
        // Sin interfaz de ajustes: destino fijo 127.0.0.1:4247 (ajustable en
        // Simtrack.Bridge). La configuración por clave se lee igualmente.
        LoadSettings();
    }

    public void Shutdown()
    {
        _udp?.Dispose();
        _udp = null;
        Host?.Log("Simtrack Bridge: detenido.");
    }

    // ---- Datos ----

    /// <summary>
    /// Llamado por Amethyst en cada iteración de tracking: envía la pose de la
    /// cabeza (joint "hook") en el formato de 6 doubles de OpenTrack.
    /// </summary>
    public void Heartbeat()
    {
        try
        {
            if (_udp is null) return;
            if (Host is null) return;
            if (!Host.IsTrackedJointValid(TrackedJointType.JointHead)) return;

            // GetHookJointPose devuelve la tupla (Position, Orientation) ya
            // validada por IsTrackedJointValid.
            (Vector3 Position, Quaternion Orientation) head = Host.GetHookJointPose();
            SendHeadPose(head.Position, head.Orientation);
        }
        catch (Exception ex)
        {
            _errors++;
            Host?.Log($"Simtrack Bridge: error en Heartbeat: {ex.Message}", LogSeverity.Warning);
        }
    }

    public Task<IEnumerable<(TrackerBase Tracker, bool Success)>> UpdateTrackerPoses(
        IEnumerable<TrackerBase> trackerBases, bool wantReply = true, CancellationToken? token = null)
    {
        // La cabeza viaja por GetHookJointPose (como en el plugin OSC de
        // Amethyst); la lista de trackers no se usa, pero se acusa recibo.
        Heartbeat();
        return Task.FromResult(trackerBases.Select(t => (t, true)));
    }

    private void SendHeadPose(Vector3 position, Quaternion orientation)
    {
        // OpenVR: +X derecha, +Y arriba, -Z adelantado. Simtrack espera
        // +Z adelantado, así que la Z se envía negada.
        double x = position.X;
        double y = position.Y;
        double z = -position.Z;

        // Cuaternión -> Euler (misma descomposición que el plugin OSC de
        // Amethyst: X=roll, Y=pitch, Z=yaw), en radianes.
        EulerAngles(orientation, out double roll, out double pitch, out double yaw);

        byte[] packet = new byte[48];
        WriteDouble(packet, 0, x);
        WriteDouble(packet, 8, y);
        WriteDouble(packet, 16, z);
        WriteDouble(packet, 24, yaw);
        WriteDouble(packet, 32, pitch);
        WriteDouble(packet, 40, roll);

        try
        {
            _udp!.Send(packet, new IPEndPoint(IPAddress.Parse(_targetHost), _targetPort));
            _sent++;
        }
        catch (SocketException)
        {
            // Sin listener (Simtrack.Bridge cerrado): no es un error fatal.
            _errors++;

            if (!_noListenerWarned)
            {
                _noListenerWarned = true;
                Host?.Log($"Simtrack Bridge: no hay nada escuchando en {_targetHost}:{_targetPort}; ¿está Simtrack.Bridge abierto con el tracker externo activado?", LogSeverity.Warning);
            }
        }
    }

    private static void EulerAngles(Quaternion q, out double roll, out double pitch, out double yaw)
    {
        // roll / X
        double sinrCosp = 2.0 * (q.W * q.X + q.Y * q.Z);
        double cosrCosp = 1.0 - 2.0 * (q.X * q.X + q.Y * q.Y);
        roll = Math.Atan2(sinrCosp, cosrCosp);

        // pitch / Y
        double sinp = 2.0 * (q.W * q.Y - q.Z * q.X);
        pitch = Math.Abs(sinp) >= 1.0
            ? Math.CopySign(Math.PI / 2, sinp)
            : Math.Asin(sinp);

        // yaw / Z
        double sinyCosp = 2.0 * (q.W * q.Z + q.X * q.Y);
        double cosyCosp = 1.0 - 2.0 * (q.Y * q.Y + q.Z * q.Z);
        yaw = Math.Atan2(sinyCosp, cosyCosp);
    }

    private static void WriteDouble(byte[] buffer, int offset, double value)
    {
        long bits = BitConverter.DoubleToInt64Bits(value);
        for (int i = 0; i < 8; i++)
            buffer[offset + i] = (byte)(bits >> (8 * i));
    }

    private void LoadSettings()
    {
        try
        {
            IPluginSettings? settings = Host?.PluginSettings;
            _targetHost = settings?.GetSetting("host", DefaultHost) ?? DefaultHost;
            _targetPort = settings?.GetSetting("port", DefaultPort) ?? DefaultPort;

            if (_targetPort <= 0 || _targetPort > 65535) _targetPort = DefaultPort;
        }
        catch
        {
            _targetHost = DefaultHost;
            _targetPort = DefaultPort;
        }
    }
}
