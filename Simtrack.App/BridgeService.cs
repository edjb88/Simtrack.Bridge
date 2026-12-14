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
    private string _kinectMode = "freenect";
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


    public BridgeService()
    {
        LoadSettings();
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

    public bool KinectUsesSdk
    {
        get { return _kinectMode == "sdk"; }
    }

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
        CopySettings(_fusionKinect.Settings, _fusionExternal.Settings);
        ApplyExternalUnits();
        SaveSettingsToDisk();
        Log("Calibracion aplicada: " + JsonSerializer.Serialize(_fusionKinect.Settings));
    }

    /// <summary>Reaplica y guarda los ajustes (lo usa el modo de prueba).</summary>
    public void ApplySettings()
    {
        CopySettings(_fusionKinect.Settings, _fusionExternal.Settings);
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

    /// <summary>Reaplica en vivo sin escribir el archivo (sliders del modo prueba).</summary>
    public void ApplySettingsLive()
    {
        CopySettings(_fusionKinect.Settings, _fusionExternal.Settings);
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

    public void Recenter(string origin = "Windows")
    {
        _fusionKinect.Recenter();
        _fusionExternal.Recenter();

        PoseSample pose = ActiveFusion.CurrentPose;
        CommandReceived?.Invoke($"Recentrado desde {origin} · {DateTime.Now:HH:mm:ss}");
        Log($"Recentrado ({origin}): " +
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

    /// <summary>
    /// Barrido del motor de inclinación: mueve el sensor y se queda con el
    /// ángulo en el que detecta el esqueleto. Necesita el sensor para él solo,
    /// así que para el puente y lo vuelve a arrancar al terminar.
    /// </summary>
    public (bool ok, string detail) CalibrateKinectMotors()
    {
        string? exe = FindKinectHostExe();

        if (exe is null)
            return (true, "Sin puente de Kinect instalado: se omite la calibración del motor.");

        StopKinectHost();
        Thread.Sleep(600);

        string logPath = SimtrackPaths.LogPath("kinect-motor.log");

        try
        {
            if (File.Exists(logPath))
                File.Delete(logPath);
        }
        catch
        {
        }

        try
        {
            var info = new System.Diagnostics.ProcessStartInfo(exe, "--motor-calibrate --log=\"" + logPath + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };

            var process = System.Diagnostics.Process.Start(info);

            bool finished = process?.WaitForExit(60000) ?? false;

            if (!finished)
            {
                try { process?.Kill(); } catch { }
                return (false, "El motor del Kinect no respondió a tiempo.");
            }

            string text = File.Exists(logPath) ? File.ReadAllText(logPath) : string.Empty;

            Log("Kinect motor: " + text.Replace("\r", " ").Replace("\n", " | "));

            int marker = text.IndexOf("MOTOR_OK", StringComparison.OrdinalIgnoreCase);

            if (marker < 0)
                return (false, "No se pudo completar el barrido del motor.");

            string summary = text.Substring(marker).Split('\n')[0].Trim();

            return summary.Contains("esqueletos=0")
                ? (false, "El sensor barrió todas las inclinaciones y no te detectó. Colócate a 1,3-1,5 m y repite.")
                : (true, summary);
        }
        catch (Exception ex)
        {
            return (false, "Error calibrando el motor: " + ex.Message);
        }
        finally
        {
            TryStartKinectHost();
        }
    }

    /// <summary>Reinicia el puente del Kinect (aplica cambios como la focal).</summary>
    public void RestartKinectHost()
    {
        StopKinectHost();
        Thread.Sleep(400);
        TryStartKinectHost();
    }

    /// <summary>Arranca el puente del Kinect si está junto al ejecutable.</summary>
    private void TryStartKinectHost()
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
            // Con Face Tracking + head pose RGB (Haar + LBF) el puente
            // necesita los flujos de color y profundidad.
            string arguments = "--quiet --log=" + (logPath.Contains(" ") ? "\"" + logPath + "\"" : logPath);

            if (_kinectMode == "freenect")
            {
                arguments += " --freenect --preview";
            }
            else if (_kinectMode == "ir")
            {
                arguments += " --ir --preview";
            }

            if (_kinectCamera == "rgb")
                arguments += " --color";

            double focal = _fusionKinect.Settings.FocalPx;
            if (focal > 200 && focal < 2000)
                arguments += " --focal=" + focal.ToString(System.Globalization.CultureInfo.InvariantCulture);

            _kinectProcess = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            });

            Log("Kinect: puente iniciado.");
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
                Log("Kinect: el puente se ha cerrado; reiniciando.");
                _kinectProcess.Dispose();
                _kinectProcess = null;
                TryStartKinectHost();

                // El host nuevo arranca su propia referencia de rotacion: se
                // recentra para no heredar el offset del host anterior.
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
        LogPoseCsv("kinect", pose);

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
        _fusionKinect.ApplySourcePose(pose);

        if (!_kinectConnectedLogged)
        {
            _kinectConnectedLogged = true;
            Log("Kinect conectado: enviando pose por UDP 4246.");
        }
    }

    private void OnExternalPoseReceived(HeadPose pose)
    {
        LogPoseCsv("external", pose);
        _fusionExternal.ApplySourcePose(pose);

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
                            File.AppendAllText(
                                SimtrackPaths.LogPath("latency.log"),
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
            _kinectMode = template.KinectMode ?? "freenect";

            // Migracion: si hay libfreenect disponible, el driver ya no es el de
            // Microsoft y el modo IR no funciona; se pasa a freenect.
            if (_kinectMode == "ir")
            {
                string freenectDll = Path.Combine(AppContext.BaseDirectory, "freenect.dll");

                if (File.Exists(freenectDll))
                {
                    _kinectMode = "freenect";
                    template.KinectMode = "freenect";
                    Log("Modo Kinect: freenect (driver libusbK detectado).");
                }
            }
            _kinectCamera = template.KinectCamera ?? "ir";
            _logCsv = template.LogCsv;
        }
        catch (Exception ex)
        {
            Log($"No se pudo leer simtrack.settings.json: {ex.Message}");
        }
    }

    private static void CopySettings(PoseSettings from, PoseSettings to)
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
        to.ExternalPositionUnit = from.ExternalPositionUnit;
        to.ExternalAngleUnit = from.ExternalAngleUnit;
        to.KinectMode = from.KinectMode;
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

            bool exists = File.Exists(path);
            _csv = new StreamWriter(path, true) { AutoFlush = true };

            if (!exists)
                _csv.WriteLine("utc;ms;source;x_cm;y_cm;z_cm;yaw_deg;pitch_deg;roll_deg;latency_ms");
        }
        catch (Exception ex)
        {
            Log("CSV no disponible: " + ex.Message);
        }
    }

    private void LogPoseCsv(string source, HeadPose pose)
    {
        if (!_logCsv || _csv is null)
            return;

        lock (_csvLock)
        {
            try
            {
                _csv.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0:yyyy-MM-dd HH:mm:ss.fff};{1:yyyyMMddHHmmssfff};{2};{3:F2};{4:F2};{5:F2};{6:F2};{7:F2};{8:F2};{9}",
                    DateTime.UtcNow,
                    DateTime.UtcNow,
                    source,
                    pose.X, pose.Y, pose.Z,
                    pose.YawDeg, pose.PitchDeg, pose.RollDeg,
                    double.IsNaN(pose.LatencyMs) ? "" : pose.LatencyMs.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)));
            }
            catch
            {
            }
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
        _kinect.Dispose();
        _external.Dispose();
        _writer.Dispose();
    }
}
