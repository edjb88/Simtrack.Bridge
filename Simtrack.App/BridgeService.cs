using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using Simtrack.Communication;
using Simtrack.Core.Models;
using Simtrack.Core.Tracking;
using Simtrack.Output;

namespace Simtrack.App;

/// <summary>
/// Une todas las piezas: recibe la pose del Kinect (o de un tracker externo),
/// la normaliza y la escribe en FreeTrack 2.0 a 250 Hz.
/// </summary>
public sealed class BridgeService : IDisposable
{
    private readonly object _gate = new();

    private readonly KinectReceiver _kinect = new();
    private readonly ExternalPoseReceiver _external = new();
    private readonly PoseFusion _fusionKinect = new();
    private readonly PoseFusion _fusionExternal = new();
    private readonly FreeTrackWriter _writer = new();

    private CancellationTokenSource? _cancellation;
    private Task? _loopTask;

    private long _writeCounter;
    private double _writeRateHz;
    private DateTime _rateWindowStart = DateTime.UtcNow;
    private long _rateWindowCount;

    private string _activeSource = "ninguna";
    private HeadPose? _externalPose;
    private DateTime _externalAt = DateTime.MinValue;
    private bool _externalLogged;
    private string _kinectCamera = "ir";
    private bool _logCsv;
    private StreamWriter? _csv;
    private readonly object _csvLock = new();
    private string _loggedSource = "ninguna";
    private double _latencySum;
    private long _latencyCount;
    private DateTime _lastLatencyLog = DateTime.MinValue;
    private double _writeLatencySum;
    private long _writeLatencyCount;
    private DateTime _lastWriteLatencyLog = DateTime.MinValue;
    private bool _kinectConnectedLogged;
    private System.Diagnostics.Process? _kinectProcess;
    private DateTime _lastKinectWatchdog = DateTime.MinValue;
    private DateTime _kinectProcessStartAt = DateTime.MinValue;
    private DateTime _lastKinectStallRestart = DateTime.MinValue;
    private int _csvRowsSinceCheck;

    // Telemetria (4.1): host por UDP 4251 y metricas propias de la app.
    private readonly TelemetryReceiver _telemetry = new();
    private readonly object _telemetryGate = new();
    private readonly List<double> _appFilterMs = new();
    private double _kinectPoseHz;
    private long _poseRateCount;
    private DateTime _poseRateWindowStart = DateTime.UtcNow;
    private PoseSample _lastEmittedPose;

    // Salida UDP opcional (paquete de 48 B, cm y grados), 4.5.
    private UdpPoseSender? _udpOutput;
    private string? _udpOutputHost;
    private int _udpOutputPort;
    private DateTime _lastUdpOutput = DateTime.MinValue;
    private bool _udpOutputErrorLogged;


    public BridgeService()
    {
        LoadSettings();
        _telemetry.Start();
    }

    public event Action<string>? LogReceived;

    /// <summary>Avisa de una orden ejecutada para la interfaz.</summary>
    public event Action<string>? CommandReceived;

    public DateTime StartedAt { get; private set; }

    public PoseFusion Fusion => ActiveFusion;
    public bool IsRunning => _loopTask is { IsCompleted: false };

    /// <summary>True si la app arranca sin ajustes previos (primer inicio).</summary>
    public bool IsFirstRun { get; private set; }
    public bool FreeTrackOpen => _writer.IsOpen;

    public long KinectPackets => _kinect.PacketsReceived;
    public double WriteRateHz { get { lock (_gate) { return _writeRateHz; } } }
    public PoseSample CurrentPose => ActiveFusion.CurrentPose;
    public bool KinectFresh => _fusionKinect.HasFreshPose;

    /// <summary>Ultima telemetria del host del Kinect (UDP 4251) y metricas propias.</summary>
    public HostTelemetry? LastHostTelemetry => _telemetry.Last;

    public bool HostTelemetryFresh => LastHostTelemetry is not null && (DateTime.UtcNow - _telemetry.LastAt).TotalMilliseconds < 3000;

    public double KinectPoseHz => _kinectPoseHz;

    public double AppFilterP50Ms => AppFilterPercentile(0.5);

    public double AppFilterP95Ms => AppFilterPercentile(0.95);

    public double CurrentQuality => ActiveFusion.CurrentQuality;
    public double CurrentQualityYaw => ActiveFusion.CurrentQualityYaw;
    public double CurrentQualityPitch => ActiveFusion.CurrentQualityPitch;
    public double CurrentQualityRoll => ActiveFusion.CurrentQualityRoll;

    /// <summary>Latencia captura -> ahora (ms), o -1 si la fuente no manda instante.</summary>
    public double CurrentLatencyMs
    {
        get
        {
            PoseSample pose = ActiveFusion.CurrentPose;

            if (pose.CaptureAt is DateTime captured)
            {
                double ms = (DateTime.UtcNow - captured).TotalMilliseconds;

                if (ms >= 0 && ms < 1000)
                    return ms;
            }

            return -1;
        }
    }
    public bool ExternalFresh => _fusionExternal.HasFreshPose;

    public bool HasKinectBridge => FindKinectHostExe() != null;

    public bool KinectPacketsFresh => _kinect.PacketsReceived > 0 && (DateTime.UtcNow - _kinect.LastPacketAt).TotalMilliseconds < 1500;

    public string ActiveSource
    {
        get { lock (_gate) { return _activeSource; } }
    }

    public DateTime LastWriteAt => _writer.LastWriteAt;

    /// <summary>Ajustes en uso.</summary>
    public PoseSettings Settings => _fusionKinect.Settings;

    /// <summary>Copia los ajustes a todas las fuentes y los guarda en disco.</summary>
    /// <summary>Mueve el motor de la camara del Kinect (grados, + arriba / - abajo).</summary>
    public string SetKinectAngle(int delta)
    {
        try
        {
            using var client = new System.Net.Sockets.UdpClient();
            client.Client.ReceiveTimeout = 1500;

            byte[] data = System.Text.Encoding.UTF8.GetBytes("angle " + delta.ToString());
            client.Send(data, data.Length, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 4248));

            var remote = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
            byte[] reply = client.Receive(ref remote);

            return System.Text.Encoding.UTF8.GetString(reply).Trim();
        }
        catch (Exception ex)
        {
            return "error: " + ex.Message;
        }
    }
    public void ApplyCalibration()
    {
        CopySettings(_fusionKinect.Settings, _fusionExternal.Settings, external: true);
        ApplyExternalUnits();
        SaveSettingsToDisk();
        Log("Calibracion aplicada: " + JsonSerializer.Serialize(_fusionKinect.Settings));
    }

    /// <summary>Reaplica y guarda los ajustes (lo usa el modo de prueba).</summary>
    public void ApplySettings()
    {
        CopySettings(_fusionKinect.Settings, _fusionExternal.Settings, external: true);
        SaveSettingsToDisk();
    }

    /// <summary>Carpeta de perfiles (un JSON por perfil/juego).</summary>
    public string ProfilesDirectory
    {
        get
        {
            string dir = Path.Combine(SimtrackPaths.DataDirectory, "profiles");
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }
    }

    public string[] ListProfiles()
    {
        try
        {
            return Directory.GetFiles(ProfilesDirectory, "*.json")
                .Select(Path.GetFileNameWithoutExtension)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .OrderBy(n => n)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static string SanitizeProfileName(string name)
    {
        var sb = new System.Text.StringBuilder();

        foreach (char c in name)
        {
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == ' ')
                sb.Append(c);
        }

        return sb.ToString().Trim();
    }

    public string SaveProfile(string name)
    {
        try
        {
            string safe = SanitizeProfileName(name ?? string.Empty);

            if (safe.Length == 0)
                return "Escribe un nombre para el perfil.";

            string path = Path.Combine(ProfilesDirectory, safe + ".json");
            File.WriteAllText(path, JsonSerializer.Serialize(_fusionKinect.Settings, new JsonSerializerOptions { WriteIndented = true }));
            Log("Perfil guardado: " + safe);
            return "Perfil guardado: " + safe;
        }
        catch (Exception ex)
        {
            return "Error guardando perfil: " + ex.Message;
        }
    }

    public string LoadProfile(string name)
    {
        try
        {
            string safe = SanitizeProfileName(name ?? string.Empty);
            string path = Path.Combine(ProfilesDirectory, safe + ".json");

            if (!File.Exists(path))
                return "No existe el perfil " + safe;

            PoseSettings? loaded = JsonSerializer.Deserialize<PoseSettings>(File.ReadAllText(path));

            if (loaded is null)
                return "Perfil vacio o invalido.";

            CopySettings(loaded, _fusionKinect.Settings);
            ApplySettingsLive();
            SaveSettingsToDisk();
            Log("Perfil cargado: " + safe);
            return "Perfil cargado: " + safe;
        }
        catch (Exception ex)
        {
            return "Error cargando perfil: " + ex.Message;
        }
    }

    /// <summary>Copia un perfil guardado a un fichero elegido (para compartirlo).</summary>
    public string ExportProfile(string name, string targetPath)
    {
        try
        {
            string safe = SanitizeProfileName(name ?? string.Empty);
            string path = Path.Combine(ProfilesDirectory, safe + ".json");

            if (safe.Length == 0 || !File.Exists(path))
                return "No existe el perfil " + safe;

            File.Copy(path, targetPath, true);
            string message = "Perfil exportado: " + safe + " -> " + targetPath;
            Log(message);
            return message;
        }
        catch (Exception ex)
        {
            return "Error exportando perfil: " + ex.Message;
        }
    }

    /// <summary>
    /// Importa un perfil JSON a la carpeta de perfiles (no lo aplica). Si el nombre
    /// ya existe, anade -2, -3... en vez de sobrescribir.
    /// </summary>
    public string ImportProfile(string sourcePath)
    {
        try
        {
            if (!File.Exists(sourcePath))
                return "No existe el fichero " + sourcePath;

            string json = File.ReadAllText(sourcePath);

            if (!ProfileFile.TryParse(json, out _))
                return "El fichero no es un perfil valido de Simtrack.";

            string baseName = SanitizeProfileName(Path.GetFileNameWithoutExtension(sourcePath));
            if (baseName.Length == 0)
                baseName = "importado";

            string target = Path.Combine(ProfilesDirectory, baseName + ".json");

            if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                return "El perfil ya esta en tu carpeta de perfiles: " + baseName;

            int n = 2;

            while (File.Exists(target))
            {
                target = Path.Combine(ProfilesDirectory, baseName + "-" + n + ".json");
                n++;
            }

            File.Copy(sourcePath, target);
            string imported = Path.GetFileNameWithoutExtension(target);
            string message = "Perfil importado: " + imported;
            Log(message);
            return message;
        }
        catch (Exception ex)
        {
            return "Error importando perfil: " + ex.Message;
        }
    }

    /// <summary>Reaplica en vivo sin escribir el archivo (sliders del modo prueba).</summary>
    public void ApplySettingsLive()
    {
        CopySettings(_fusionKinect.Settings, _fusionExternal.Settings, external: true);
        ApplyExternalUnits();
    }

    /// <summary>Pasa las unidades configuradas al receptor del tracker externo.</summary>
    private void ApplyExternalUnits()
    {
        _external.PositionUnit = _fusionKinect.Settings.ExternalPositionUnit;
        _external.AngleUnit = _fusionKinect.Settings.ExternalAngleUnit;
    }

    private void SaveSettingsToDisk()
    {
        try
        {
            string path = SimtrackPaths.SettingsPath;
            File.WriteAllText(path, JsonSerializer.Serialize(_fusionKinect.Settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Log($"No se pudieron guardar los ajustes: {ex.Message}");
        }
    }

    /// <summary>El tracker externo (OpenTrack) manda; si no, el Kinect.</summary>
    private PoseFusion ActiveFusion =>
        _fusionExternal.HasFreshPose ? _fusionExternal : _fusionKinect;

    public void Start()
    {
        if (IsRunning)
            return;

        _kinect.LogReceived += OnReceiverLog;
        _kinect.PoseReceived += OnKinectPoseReceived;

        _external.LogReceived += OnReceiverLog;
        _external.PoseReceived += OnExternalPoseReceived;

        if (_logCsv)
            OpenCsv();

        try
        {
            _writer.Open();

            if (_writer.ExistedBeforeOpen)
                Log("AVISO: FT_SharedMem ya existia antes de abrirla; puede haber otro programa (OpenTrack, antiguo Simtrack...) escribiendo la misma salida.");

            Log($"Memoria compartida {FreeTrackLayout.SharedMemoryName} abierta " +
                $"({FreeTrackLayout.HeapSize} bytes, FTData {FreeTrackLayout.DataSize} bytes).");

            _kinect.Start();
            _external.Start();

            TryStartKinectHost();
        }
        catch (Exception ex)
        {
            Log($"ERROR al arrancar: {ex.Message}");

            _kinect.Stop();
            _writer.Close();
            DetachHandlers();

            throw;
        }

        _cancellation = new CancellationTokenSource();
        _loopTask = Task.Run(() => WriteLoop(_cancellation.Token));

        StartedAt = DateTime.UtcNow;

        Log("Motor de salida iniciado (objetivo 250 Hz).");
    }

    public void Stop()
    {
        CancellationTokenSource? cancellation = _cancellation;
        Task? loop = _loopTask;

        _cancellation = null;
        _loopTask = null;

        cancellation?.Cancel();

        try
        {
            loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        cancellation?.Dispose();

        DetachHandlers();
        _kinect.Stop();
        _external.Stop();

        try { _csv?.Dispose(); } catch { }
        _csv = null;
        StopKinectHost();

        _writer.Close();

        Log("Motor de salida detenido.");
    }

    public void Recenter(string origin = "Windows", bool position = true, bool rotation = true)
    {
        // Recentrado completo o rapido por grupo (posicion / giro).
        if (position && rotation)
        {
            _fusionKinect.Recenter();
            _fusionExternal.Recenter();
        }
        else if (position)
        {
            _fusionKinect.RecenterPosition();
            _fusionExternal.RecenterPosition();
        }
        else if (rotation)
        {
            _fusionKinect.RecenterRotation();
            _fusionExternal.RecenterRotation();
        }

        PoseSample pose = ActiveFusion.CurrentPose;
        string what = position && rotation ? "" : position ? " (posición)" : " (giro)";
        CommandReceived?.Invoke($"Recentrado{what} desde {origin} · {DateTime.Now:HH:mm:ss}");
        Log($"Recentrado{what} ({origin}): " +
            $"X {pose.X:F1} cm, Y {pose.Y:F1} cm, Z {pose.Z:F1} cm, " +
            $"Yaw {pose.Yaw * 180 / Math.PI:F1}°, " +
            $"Pitch {pose.Pitch * 180 / Math.PI:F1}°, " +
            $"Roll {pose.Roll * 180 / Math.PI:F1}°.");
    }

    private void DetachHandlers()
    {
        _kinect.LogReceived -= OnReceiverLog;
        _kinect.PoseReceived -= OnKinectPoseReceived;
        _external.LogReceived -= OnReceiverLog;
        _external.PoseReceived -= OnExternalPoseReceived;
    }

    private static string? FindKinectHostExe()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "Simtrack.KinectHost.exe"),
            Path.Combine(AppContext.BaseDirectory, "Kinect", "Simtrack.KinectHost.exe")
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Reinicia el puente del Kinect (aplica cambios como la focal).</summary>
    public void RestartKinectHost()
    {
        if (_recordingReference)
        {
            Log("Kinect: reinicio ignorado; hay una grabación de referencia en curso.");
            return;
        }

        StopKinectHost();
        Thread.Sleep(400);
        TryStartKinectHost();
    }

    private bool _recordingReference;

    /// <summary>True mientras el puente corre con --record (sesión de referencia).</summary>
    public bool IsRecordingReference => _recordingReference;

    /// <summary>True si el proceso del puente del Kinect está vivo.</summary>
    public bool KinectHostRunning => _kinectProcess is { HasExited: false };

    /// <summary>
    /// Inicia una sesión de grabación de referencia: reinicia el puente con
    /// --record para que TODOS los frames (RGB + profundidad) queden escritos
    /// en un .skrec. El tracking sigue funcionando con normalidad: el puente
    /// continúa enviando la pose por UDP.
    /// </summary>
    public void BeginReferenceRecording(string recordPath)
    {
        _recordingReference = true;

        // Reset total antes de grabar (PRUEBAS §25): el estado del filtro
        // (suavizado, baseline, recentrado, velocidad) arrastra error entre
        // sesiones, así que la sesión de referencia parte de cero. El puente
        // también se reinicia (proceso nuevo) y fuerza --auto-focal.
        _fusionKinect.Reset();

        StopKinectHost();
        Thread.Sleep(400);
        TryStartKinectHost(recordPath);
        Log("Kinect: grabación de referencia iniciada -> " + recordPath);
    }

    /// <summary>
    /// Termina la sesión de grabación de referencia. El cierre limpio del
    /// puente finaliza el .skrec; después se restaura el puente normal.
    /// </summary>
    public void EndReferenceRecording()
    {
        if (!_recordingReference)
            return;

        _recordingReference = false;
        StopKinectHost();
        Thread.Sleep(400);
        TryStartKinectHost();
        Log("Kinect: grabación de referencia terminada; puente normal restaurado.");
    }

    /// <summary>Arranca el puente del Kinect si está junto al ejecutable.</summary>
    /// <param name="recordPath">Si no es null, el puente graba todos los frames
    /// crudos a ese .skrec (sesión de referencia; ver ReferenceCaptureWindow).</param>
    private void TryStartKinectHost(string? recordPath = null)
    {
        try
        {
            string? exe = FindKinectHostExe();

            if (exe is null)
            {
                Log("Kinect: puente no instalado; no hay fuente de tracking.");
                return;
            }

            if (System.Diagnostics.Process.GetProcessesByName("Simtrack.KinectHost").Length > 0)
            {
                Log("Kinect: el puente ya estaba en marcha.");
                return;
            }

            string logPath = SimtrackPaths.LogPath("kinect.log");
            // El puente siempre corre con libfreenect; necesita color/IR y
            // profundidad.
            string arguments = "--quiet --log=" + (logPath.Contains(" ") ? "\"" + logPath + "\"" : logPath);
            arguments += " --preview";

            if (_kinectCamera == "rgb")
                arguments += " --color";

            if (recordPath != null || _fusionKinect.Settings.FocalAuto)
            {
                // Las grabaciones de referencia fuerzan --auto-focal: la focal
                // persistida arrastra error entre sesiones y el resultado debe
                // depender solo de la grabación (PRUEBAS §25).
                arguments += " --auto-focal";
            }
            else
            {
                double focal = _fusionKinect.Settings.FocalPx;
                if (focal > 200 && focal < 2000)
                    arguments += " --focal=" + focal.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            if (recordPath != null)
            {
                arguments += " --record=" + (recordPath.Contains(" ") ? "\"" + recordPath + "\"" : recordPath);
            }

            _kinectProcess = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            });
            _kinectProcessStartAt = DateTime.UtcNow;

            Log(recordPath != null
                ? "Kinect: puente iniciado grabando a " + recordPath + "."
                : "Kinect: puente iniciado.");
        }
        catch (Exception ex)
        {
            Log($"Kinect: no se pudo iniciar el puente ({ex.Message}).");
        }
    }

    private void EnsureKinectHostAlive()
    {
        try
        {
            if (_kinectProcess != null && _kinectProcess.HasExited)
            {
                if (_recordingReference)
                {
                    // No reiniciar automáticamente durante la grabación: el
                    // proceso nuevo no llevaría --record y la sesión se
                    // perdería. La ventana de captura detecta la caída y aborta.
                    Log("Kinect: el puente se cerró durante la grabación; no se reinicia.");
                    _kinectProcess.Dispose();
                    _kinectProcess = null;
                    return;
                }

                Log("Kinect: el puente se ha cerrado; reiniciando.");
                _kinectProcess.Dispose();
                _kinectProcess = null;
                TryStartKinectHost();

                // El host nuevo arranca su propia referencia de rotacion: se
                // recentra para no heredar el offset del host anterior.
                _fusionKinect.Recenter();
                Log("Kinect: recentrado automatico tras reiniciar el puente.");
                return;
            }

            // El proceso sigue vivo pero puede estar colgado (USB, libfreenect,
            // suspender el equipo...). La telemetria llega cada segundo aunque no
            // haya cara; si deja de llegar, se reinicia el puente (con espera).
            if (!_recordingReference
                && _kinectProcess != null && !_kinectProcess.HasExited && _telemetry.PacketsReceived > 0
                && (DateTime.UtcNow - _kinectProcessStartAt).TotalSeconds > 15.0
                && _telemetry.LastAt != DateTime.MinValue
                && (DateTime.UtcNow - _telemetry.LastAt).TotalSeconds > 10.0
                && (DateTime.UtcNow - _lastKinectStallRestart).TotalSeconds > 60.0)
            {
                _lastKinectStallRestart = DateTime.UtcNow;
                Log("Kinect: el puente no responde (sin telemetria mas de 10 s); reiniciando.");
                StopKinectHost();
                Thread.Sleep(400);
                TryStartKinectHost();
                _fusionKinect.Recenter();
                Log("Kinect: recentrado automatico tras reiniciar el puente.");
            }
        }
        catch
        {
        }
    }

    private void StopKinectHost()
    {
        try
        {
            System.Diagnostics.Process? proc = _kinectProcess;

            if (proc is { HasExited: false })
            {
                // Orden de cierre limpia por UDP 4248: el host cierra
                // libfreenect y el sensor. Si no contesta en 2,5 s, se mata.
                try
                {
                    using var client = new System.Net.Sockets.UdpClient();
                    byte[] data = System.Text.Encoding.UTF8.GetBytes("quit");
                    client.Send(data, data.Length, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 4248));
                }
                catch
                {
                }

                if (!proc.WaitForExit(2500))
                    proc.Kill();
            }

            _kinectProcess?.Dispose();
            _kinectProcess = null;
        }
        catch
        {
            _kinectProcess = null;
        }
    }

    private void OnReceiverLog(string message)
    {
        Log(message);
    }

    private void OnKinectPoseReceived(HeadPose pose)
    {
        double latencia = pose.LatencyMs;

        if (!double.IsNaN(latencia) && latencia >= 0 && latencia < 1000)
        {
            _latencySum += latencia;
            _latencyCount++;

            DateTime ahora = DateTime.UtcNow;

            if ((ahora - _lastLatencyLog).TotalSeconds >= 5 && _latencyCount > 0)
            {
                Log($"Latencia Kinect (captura -> recepcion): {_latencySum / _latencyCount:F1} ms " +
                    $"({_latencyCount} muestras).");
                _lastLatencyLog = ahora;
                _latencySum = 0;
                _latencyCount = 0;
            }
        }
        var swFilter = System.Diagnostics.Stopwatch.StartNew();
        _fusionKinect.ApplySourcePose(pose);
        AddAppFilterMs(swFilter.Elapsed.TotalMilliseconds);

        PoseSample fused = _fusionKinect.CurrentPose;
        LogPoseCsv("kinect", pose, fused, _lastEmittedPose);

        _poseRateCount++;
        DateTime rateNow = DateTime.UtcNow;
        double rateSeconds = (rateNow - _poseRateWindowStart).TotalSeconds;

        if (rateSeconds >= 1.0)
        {
            _kinectPoseHz = _poseRateCount / rateSeconds;
            _poseRateCount = 0;
            _poseRateWindowStart = rateNow;
        }

        if (!_kinectConnectedLogged)
        {
            _kinectConnectedLogged = true;
            Log("Kinect conectado: enviando pose por UDP 4246.");
        }
    }

    private void OnExternalPoseReceived(HeadPose pose)
    {
        _fusionExternal.ApplySourcePose(pose);
        LogPoseCsv("external", pose, _fusionExternal.CurrentPose, null);

        lock (_gate)
        {
            _externalPose = pose;
            _externalAt = pose.ReceivedAt;
        }

        if (!_externalLogged)
        {
            _externalLogged = true;
            Log("Tracker externo conectado (OpenTrack/KinectCam).");
        }
    }

    private void WriteLoop(CancellationToken cancellationToken)
    {
        // Windows usa por defecto una resolución de temporizador de ~15,6 ms,
        // insuficiente para 250 Hz. Con timeBeginPeriod(1) Thread.Sleep(4)
        // duerme ~4 ms en lugar de ~15,6 ms.
        timeBeginPeriod(1);

        try
        {
            const int periodMs = 4;

            while (!cancellationToken.IsCancellationRequested)
            {
                bool externalFresh = _fusionExternal.HasFreshPose;
                bool kinectFresh = _fusionKinect.HasFreshPose;

                string source;

                if (externalFresh)
                    source = "OpenTrack";
                else
                    source = kinectFresh ? "Kinect" : "ninguna";

                lock (_gate)
                {
                    _activeSource = source;
                }

                if (source != _loggedSource && source != "ninguna")
                {
                    _loggedSource = source;
                    Log($"Fuente de tracking activa: {source}.");
                }
                else if (source == "ninguna")
                {
                    _loggedSource = source;
                }

                PoseSample kinectPose = _fusionKinect.CurrentPose;
                PoseSample externalPose = _fusionExternal.CurrentPose;

                PoseSample pose = source == "OpenTrack" ? externalPose : kinectPose;

                _writer.Write(pose, ActiveFusion.RawPose);
                _lastEmittedPose = pose;
                SendUdpOutput(pose);

                // Latencia de punta a punta: captura del frame -> memoria de FreeTrack.
                if (pose.CaptureAt is DateTime capturaPose)
                {
                    double total = (DateTime.UtcNow - capturaPose).TotalMilliseconds;

                    if (total >= 0 && total < 1000)
                    {
                        _writeLatencySum += total;
                        _writeLatencyCount++;
                    }

                    if ((DateTime.UtcNow - _lastWriteLatencyLog).TotalSeconds >= 5 && _writeLatencyCount > 0)
                    {
                        double media = _writeLatencySum / _writeLatencyCount;

                        Log($"Latencia captura -> FreeTrack: {media:F1} ms ({_writeLatencyCount} escrituras).");

                        // Se deja tambien en disco para poder analizarlo sin la UI.
                        try
                        {
                            string latencyPath = SimtrackPaths.LogPath("latency.log");

                            // Rotacion: a 1 MB pasa a latency.log.old.
                            if (File.Exists(latencyPath) && new FileInfo(latencyPath).Length > 1024 * 1024)
                            {
                                string latencyOld = latencyPath + ".old";
                                if (File.Exists(latencyOld))
                                    File.Delete(latencyOld);
                                File.Move(latencyPath, latencyOld);
                            }

                            File.AppendAllText(
                                latencyPath,
                                string.Format(System.Globalization.CultureInfo.InvariantCulture,
                                    "{0:HH:mm:ss};{1:F1};{2}\r\n", DateTime.UtcNow, media, _writeLatencyCount));
                        }
                        catch
                        {
                        }

                        _lastWriteLatencyLog = DateTime.UtcNow;
                        _writeLatencySum = 0;
                        _writeLatencyCount = 0;
                    }
                }

                Interlocked.Increment(ref _writeCounter);
                Interlocked.Increment(ref _rateWindowCount);

                DateTime now = DateTime.UtcNow;

                if ((now - _rateWindowStart).TotalSeconds >= 1.0)
                {
                    double seconds = (now - _rateWindowStart).TotalSeconds;
                    long count = Interlocked.Exchange(ref _rateWindowCount, 0);

                    lock (_gate)
                    {
                        _writeRateHz = count / seconds;
                    }

                    _rateWindowStart = now;
                }

                if ((now - _lastKinectWatchdog).TotalSeconds >= 5)
                {
                    _lastKinectWatchdog = now;
                    EnsureKinectHostAlive();
                }

                Thread.Sleep(periodMs);
            }
        }
        catch (Exception ex)
        {
            Log($"ERROR en el bucle de salida: {ex.Message}");
        }
        finally
        {
            timeEndPeriod(1);
        }
    }

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint milliseconds);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint milliseconds);

    private static void timeBeginPeriod(uint milliseconds) => TimeBeginPeriod(milliseconds);

    private static void timeEndPeriod(uint milliseconds) => TimeEndPeriod(milliseconds);

    /// <summary>
    /// Ajustes de ejes/suavizado en simtrack.settings.json.
    /// Si el archivo no existe se genera uno con los valores por defecto.
    /// </summary>
    private void LoadSettings()
    {
        string path = SimtrackPaths.SettingsPath;

        try
        {
            PoseSettings template = new();

            if (!File.Exists(path))
            {
                IsFirstRun = true;
                File.WriteAllText(
                    path,
                    JsonSerializer.Serialize(template, new JsonSerializerOptions { WriteIndented = true }));

                // Marca de asistente de primer arranque pendiente (5.1): MainWindow
                // lo abre y se borra al cerrarlo.
                try
                {
                    File.WriteAllText(SimtrackPaths.LogPath("wizard.pending"), DateTime.Now.ToString("s"));
                }
                catch
                {
                }
            }
            else
            {
                PoseSettings? loaded = JsonSerializer.Deserialize<PoseSettings>(File.ReadAllText(path));

                if (loaded is not null)
                    CopySettings(loaded, template);
            }

            CopySettings(template, _fusionKinect.Settings);
            CopySettings(template, _fusionExternal.Settings);
            ApplyExternalUnits();
            _kinectCamera = template.KinectCamera ?? "ir";
            _logCsv = template.LogCsv;
        }
        catch (Exception ex)
        {
            Log($"No se pudo leer simtrack.settings.json: {ex.Message}");
        }
    }

    private void SendUdpOutput(PoseSample pose)
    {
        PoseSettings s = Settings;

        if (!s.UdpOutputEnabled)
            return;

        DateTime now = DateTime.UtcNow;

        // El bucle escribe a ~220 Hz; la salida UDP se limita a ~120 Hz.
        if ((now - _lastUdpOutput).TotalMilliseconds < 8.0)
            return;

        _lastUdpOutput = now;

        try
        {
            if (_udpOutput is null || _udpOutputHost != s.UdpOutputHost || _udpOutputPort != s.UdpOutputPort)
            {
                _udpOutput?.Dispose();
                if (s.UdpOutputHost != "127.0.0.1" && s.UdpOutputHost != "localhost" && s.UdpOutputHost != "::1")
                    Log("Salida UDP: destino no local (" + s.UdpOutputHost + "); la pose sale de esta maquina.");
                _udpOutput = new UdpPoseSender(s.UdpOutputHost, s.UdpOutputPort);
                _udpOutputHost = s.UdpOutputHost;
                _udpOutputPort = s.UdpOutputPort;
                _udpOutputErrorLogged = false;
            }

            _udpOutput.Send(pose.X, pose.Y, pose.Z,
                pose.Yaw * 180.0 / Math.PI, pose.Pitch * 180.0 / Math.PI, pose.Roll * 180.0 / Math.PI);
        }
        catch (Exception ex)
        {
            if (!_udpOutputErrorLogged)
            {
                _udpOutputErrorLogged = true;
                Log("Salida UDP: " + ex.Message);
            }

            _udpOutput?.Dispose();
            _udpOutput = null;
        }
    }

    private static void CopySettings(PoseSettings from, PoseSettings to, bool external = false)
    {
        to.InvertX = from.InvertX;
        to.InvertY = from.InvertY;
        to.InvertZ = from.InvertZ;
        to.InvertYaw = from.InvertYaw;
        to.InvertPitch = from.InvertPitch;
        to.InvertRoll = from.InvertRoll;
        to.GainX = from.GainX;
        to.GainY = from.GainY;
        to.GainZ = from.GainZ;
        to.GainYaw = from.GainYaw;
        to.GainPitch = from.GainPitch;
        to.GainRoll = from.GainRoll;
        to.RotationSmoothing = from.RotationSmoothing;
        to.PositionSmoothing = from.PositionSmoothing;
        to.CurveYaw = from.CurveYaw;
        to.CurvePitch = from.CurvePitch;
        to.CurveRoll = from.CurveRoll;
        to.DeadzoneYawDeg = from.DeadzoneYawDeg;
        to.DeadzonePitchDeg = from.DeadzonePitchDeg;
        to.DeadzoneRollDeg = from.DeadzoneRollDeg;
        to.PredictionMs = from.PredictionMs;
        to.FocalPx = from.FocalPx;
        to.FocalAuto = from.FocalAuto;
        to.AdvancedMode = from.AdvancedMode;
        // El umbral de confianza es de la calidad del Kinect; el tracker
        // externo no manda calidad y quedaria congelado con umbral > 0.
        to.MinQuality = external ? 0.0 : from.MinQuality;
        to.UdpOutputEnabled = from.UdpOutputEnabled;
        to.UdpOutputHost = from.UdpOutputHost;
        to.UdpOutputPort = from.UdpOutputPort;
        to.ExternalPositionUnit = from.ExternalPositionUnit;
        to.ExternalAngleUnit = from.ExternalAngleUnit;
        to.KinectCamera = from.KinectCamera;
        to.LogCsv = from.LogCsv;
    }

private void OpenCsv()
    {
        try
        {
            string path = SimtrackPaths.LogPath("poses.csv");

            // Rotacion: si el CSV pasa de 10 MB se guarda como poses.csv.old.
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length > 10 * 1024 * 1024)
                {
                    string old = path + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(path, old);
                }
            }
            catch
            {
            }

            const string header = "utc;ms;source;x_cm;y_cm;z_cm;yaw_deg;pitch_deg;roll_deg;latency_ms;" +
                                  "fused_x_cm;fused_y_cm;fused_z_cm;fused_yaw_deg;fused_pitch_deg;fused_roll_deg;" +
                                  "emitted_x_cm;emitted_y_cm;emitted_z_cm;emitted_yaw_deg;emitted_pitch_deg;emitted_roll_deg";

            // Un poses.csv de una version anterior tiene otra cabecera (10
            // columnas): se rota a .old para no mezclar filas de 22 columnas
            // bajo una cabecera que no las describe.
            if (File.Exists(path) && new FileInfo(path).Length > 0)
            {
                string firstLine;
                using (var reader = new StreamReader(path))
                    firstLine = reader.ReadLine() ?? "";
                if (firstLine != header)
                {
                    string old = path + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(path, old);
                }
            }

            bool exists = File.Exists(path) && new FileInfo(path).Length > 0;
            _csv = new StreamWriter(path, true) { AutoFlush = true };

            if (!exists)
                _csv.WriteLine(header);
        }
        catch (Exception ex)
        {
            Log("CSV no disponible: " + ex.Message);
        }
    }

    private static string CsvPose(PoseSample? pose)
    {
        if (pose is null)
            return ";;;;;;";

        PoseSample p = pose.Value;

        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "{0:F2};{1:F2};{2:F2};{3:F2};{4:F2};{5:F2}",
            p.X, p.Y, p.Z,
            p.Yaw * 180.0 / Math.PI, p.Pitch * 180.0 / Math.PI, p.Roll * 180.0 / Math.PI);
    }

    private void LogPoseCsv(string source, HeadPose pose, PoseSample? fused = null, PoseSample? emitted = null)
    {
        if (!_logCsv || _csv is null)
            return;

        lock (_csvLock)
        {
            try
            {
                string row = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0:yyyy-MM-dd HH:mm:ss.fff};{1:yyyyMMddHHmmssfff};{2};{3:F2};{4:F2};{5:F2};{6:F2};{7:F2};{8:F2};{9}",
                    DateTime.UtcNow,
                    DateTime.UtcNow,
                    source,
                    pose.X, pose.Y, pose.Z,
                    pose.YawDeg, pose.PitchDeg, pose.RollDeg,
                    double.IsNaN(pose.LatencyMs) ? "" : pose.LatencyMs.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));

                _csv.WriteLine(row + ";" + CsvPose(fused) + ";" + CsvPose(emitted));

                // Rotacion en caliente: el CSV abierto tambien pasa a .old a 10 MB.
                if (++_csvRowsSinceCheck >= 500)
                {
                    _csvRowsSinceCheck = 0;

                    if (_csv.BaseStream.Length > 10L * 1024 * 1024)
                    {
                        _csv.Dispose();
                        _csv = null;

                        string path = SimtrackPaths.LogPath("poses.csv");
                        string old = path + ".old";

                        if (File.Exists(old))
                            File.Delete(old);
                        File.Move(path, old);

                        OpenCsv();
                    }
                }
            }
            catch
            {
            }
        }
    }

    private void AddAppFilterMs(double ms)
    {
        lock (_telemetryGate)
        {
            _appFilterMs.Add(ms);

            if (_appFilterMs.Count > 300)
                _appFilterMs.RemoveAt(0);
        }
    }

    private double AppFilterPercentile(double p)
    {
        lock (_telemetryGate)
        {
            if (_appFilterMs.Count == 0)
                return 0.0;

            var copy = new List<double>(_appFilterMs);
            copy.Sort();
            int index = (int)Math.Min(copy.Count - 1, Math.Round((copy.Count - 1) * p));
            return copy[index];
        }
    }

    private void Log(string message)
    {
        LogReceived?.Invoke($"{DateTime.Now:HH:mm:ss}  {message}");
    }

    public void Dispose()
    {
        Stop();
        StopKinectHost();
        _udpOutput?.Dispose();
        _udpOutput = null;
        _telemetry.Dispose();
        _kinect.Dispose();
        _external.Dispose();
        _writer.Dispose();
    }
}
