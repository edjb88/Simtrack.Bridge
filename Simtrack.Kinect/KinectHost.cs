using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Puente Kinect v1 -> Simtrack Bridge (solo libfreenect, driver libusbK).
    ///
    /// Envia la pose por UDP 4246 (paquete de 96 bytes: pose + marca de
    /// captura + secuencia + calidad global y por eje).
    /// </summary>

    internal static class KinectHost
    {
    // ---- Filtro One Euro para las rotaciones (yaw/pitch/roll) ----
    // Al estar quieto la frecuencia de corte es baja (suaviza el temblor del
    // PnP); al moverse la sube segun la velocidad, asi que no mete retardo en
    // los giros rapidos. La posicion va por su EMA de siempre.
    static double _oeYawP, _oeYawD;
    static double _oePitchP, _oePitchD;
    static double _oeRollP, _oeRollD;
    static bool _oeReady;
    static DateTime _oeLast;

    static double OneEuroAlpha(double cutoff, double dt)
    {
        double tau = 1.0 / (2.0 * Math.PI * cutoff);
        return 1.0 / (1.0 + tau / dt);
    }

    static double OneEuro(double x, ref double xPrev, ref double dxPrev,
                          double dt, double minCutoff, double beta, double dCutoff)
    {
        double dx = (x - xPrev) / dt;
        double aD = OneEuroAlpha(dCutoff, dt);
        double dxHat = dxPrev + aD * (dx - dxPrev);
        double cutoff = minCutoff + beta * Math.Abs(dxHat);
        double a = OneEuroAlpha(cutoff, dt);
        double xHat = xPrev + a * (x - xPrev);
        xPrev = xHat;
        dxPrev = dxHat;
        return xHat;
    }

        private const int PosePort = 4246;

        /// <summary>Focal efectiva (px) ajustada contra la profundidad del sensor.</summary>
        private const double FaceFocalPx = 575.6;

        /// <summary>Ancho de cara asumido (cm) para la Z por tamano.</summary>
        private const double FaceWidthCm = 13.0;

        private static readonly UdpClient Sender = new UdpClient();
        private static readonly IPEndPoint Target = new IPEndPoint(IPAddress.Loopback, PosePort);






        private static bool _verbose = true;

        /// <summary>Lo pone el hilo de control (orden "quit") para salir limpio.</summary>
        private static volatile bool _quitRequested;

        // Diagnostico de captura estancada (auditoria de captura 1.4): si
        // TryGetFrames falla de forma continuada, se avisa una vez cada 10 s
        // tras 5 s sin frames nuevos, en vez de sonar en silencio para siempre.
        private static DateTime _stallSince = DateTime.MinValue;
        private static DateTime _stallWarnedAt = DateTime.MinValue;
        // Recuperacion tras desconexión USB (PRUEBAS §36): reapertura del
        // dispositivo con ritmo limitado mientras la captura esta estancada.
        private static DateTime _reopenAt = DateTime.MinValue;
        private static int _reopenTries;
        // Ultimo brillo medio muestreado (diagnostico de la conmutacion
        // RGB<->IR; PRUEBAS §36): permite ver con datos si la lente tapada
        // baja del umbral o la ganancia de la camara lo impide.
        private static double _lastBrightness;
        // Ultimo brillo medio del frame IR (solo en modo IR; diagnostico del
        // umbral de vuelta a RGB, PRUEBAS §36).
        private static double _lastIrBrightness;
        // Sonda periodica RGB en modo IR (PRUEBAS §36): en habitaciones LED el
        // IR ambiente no senala la luz visible, asi que la vuelta a RGB se
        // decide con dos sondas consecutivas con luz.
        private static DateTime _irProbeAt = DateTime.MinValue;
        private static int _probeOk;
        private static double _lastProbeBr = -1;

        /// <summary>Volcado de z por tamano de cara vs profundidad (calibracion).</summary>
        private static System.IO.StreamWriter _depthDump;

        /// <summary>Ticks UTC del frame que se esta procesando (para medir latencia).</summary>
        private static long _captureTicks;
        private static string _lastFpsText = "";
        private static string _lastProfText = "";
        private static long _poseSeq;
        private static long _poses;
        private static DateTime _lastPose = DateTime.MinValue;
        private static int _lastDepthSamples;
        private static double _lastDepthMad;

        // ---- Telemetria (4.1): tiempos por etapa y rechazos ----
        private static readonly System.Collections.Generic.List<double> _statDetectMs = new System.Collections.Generic.List<double>();
        private static readonly System.Collections.Generic.List<double> _statLbfMs = new System.Collections.Generic.List<double>();
        private static readonly System.Collections.Generic.List<double> _statPnpMs = new System.Collections.Generic.List<double>();
        private static readonly System.Collections.Generic.List<double> _statFilterMs = new System.Collections.Generic.List<double>();
        private static readonly System.Collections.Generic.List<double> _statAgeMs = new System.Collections.Generic.List<double>();
        private static readonly UdpClient TelemetrySender = new UdpClient();
        private static readonly IPEndPoint TelemetryTarget = new IPEndPoint(IPAddress.Loopback, 4251);

        private static void AddStat(System.Collections.Generic.List<double> list, double value)
        {
            list.Add(value);

            if (list.Count > 300)
                list.RemoveAt(0);
        }

        private static double Percentile(System.Collections.Generic.List<double> list, double p)
        {
            if (list.Count == 0)
                return 0.0;

            var copy = new System.Collections.Generic.List<double>(list);
            copy.Sort();
            int index = (int)Math.Min(copy.Count - 1, Math.Round((copy.Count - 1) * p));
            return copy[index];
        }
        private static string _logPath;
        private static string _rawLogPath;
        private static System.IO.StreamWriter _rawLog;
        private static string _landmarkLogPath;
        private static System.IO.StreamWriter _landmarkLog;
        private static bool _irMarkers;
        private static string _dumpFramesDir;
        private static int _dumpEvery = 1;
        private static int _dumpMax = 120;
        private static int _dumpCount;
        private static int _dumpFrameCounter;
        private static long _logMaxBytes = 2 * 1024 * 1024;
        private static System.IO.StreamWriter _logWriter;
        private static DateTime _logLastCheck = DateTime.MinValue;
        // Marca (throttle) del aviso "IR sin profundidad": la rama IR degrada la
        // pose a TryEstimateGrayPlain y lo anuncia, sin crashear (bloqueos 33).
        private static DateTime _irNoDepthLogAt = DateTime.MinValue;
        private static string _markerLogPath;
        private static System.IO.StreamWriter _markerLog;
        private static readonly IrMarker[] _markerBuffer = new IrMarker[8];
        private static bool _useWeightedPnp;
        private static bool _roiEnabled;
        private static double _roiMargin = 0.15;
        private static bool _roiMarginExplicit;
        // Perfil de comportamiento (fase 4): precision | extended. Vacio = los
        // defaults medidos del host (comportamiento de referencia).
        private static string _profile = "";
        // Kalman por defecto en la ruta ROI: en dos pasadas de replay (35 s y
        // 60 s, PRUEBAS 30) fue el mejor predictor (error de prediccion y
        // retencion) frente a EMA y alpha-beta.
        private static RoiPredictor _predictorMode = RoiPredictor.KalmanCv;
        private static bool _computeAltPnp;
        private static bool _quatRotFilter = true;
        private static bool _autoFocal;
        private static readonly System.Collections.Generic.List<double> _autoFocalSamples = new System.Collections.Generic.List<double>();
        private static double _focalSpreadPx;
        private static double _eyeDistanceCm = 8.9;
        private static double _lastDistanceCm;
        private static int _autoFocalBatches;
        private static readonly QuaternionOneEuro _rotFilter = new QuaternionOneEuro();
        private static string _frameDumpPath;
        private static int _freenectAngle;
        private static double _focalPx = 533.0;

        // El angulo del motor se guarda entre sesiones (junto al log).
        private static string AngleFilePath()
        {
            try
            {
                string dir = _logPath != null
                    ? Path.GetDirectoryName(_logPath)
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Simtrack");

                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                return Path.Combine(dir, "kinect_angle.txt");
            }
            catch
            {
                return null;
            }
        }
        private static System.Net.Sockets.UdpClient _control;
        private static bool _previewEnabled;
        private static bool _forceIrVideo;
        private static string _previewInfo = string.Empty;
        private static IKinectSource _freenect;
        private static string _recordPath;
        private static string _replayPath;
        private static SessionRecorder _recorder;
        private static SessionReplayer _replayer;
        private static long _lastRecordedDepthFrame = -1;
        private static string _previewSnapshotPath;
        private static System.Net.Sockets.TcpListener _previewListener;
        private static byte[] _previewJpeg;
        private static long _previewJpegVersion;
        private static readonly object _previewLock = new object();
        private static int _previewClients;
        private static readonly System.Threading.AutoResetEvent _previewSignal = new System.Threading.AutoResetEvent(false);

        private static double _baseYaw;
        private static double _basePitch;
        private static double _baseRoll;
        private static bool _hasRotationBase;

        private static void MaybeDumpFrame(byte[] data, bool isIr, int width, int height)
        {
            if (_dumpFramesDir == null || _dumpCount >= _dumpMax || data == null)
                return;

            _dumpFrameCounter++;

            if (_dumpEvery > 1 && _dumpFrameCounter % _dumpEvery != 0)
                return;

            try
            {
                if (!System.IO.Directory.Exists(_dumpFramesDir))
                    System.IO.Directory.CreateDirectory(_dumpFramesDir);

                string path = System.IO.Path.Combine(_dumpFramesDir,
                    (isIr ? "ir_" : "rgb_") + (DateTime.UtcNow.Ticks / 10000.0).ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + ".png");

                using (var mat = new OpenCvSharp.Mat(height, width, isIr ? OpenCvSharp.MatType.CV_8UC1 : OpenCvSharp.MatType.CV_8UC3))
                {
                    int bytes = isIr ? width * height : width * height * 3;
                    if (data.Length < bytes) return;
                    System.Runtime.InteropServices.Marshal.Copy(data, 0, mat.Data, bytes);
                    OpenCvSharp.Cv2.ImWrite(path, mat);
                }

                _dumpCount++;

                if (_dumpCount == 1)
                    Console.WriteLine("Dump de frames: " + _dumpFramesDir + " (" + _dumpMax + " max, cada " + _dumpEvery + ")");
            }
            catch (Exception ex)
            {
                _dumpFramesDir = null;
                Console.WriteLine("Dump de frames: " + ex.Message);
            }
        }

        /// <summary>
        /// Rota el log del host (2 MB por defecto, --log-max) para que una sesion
        /// larga no llene el disco. Comprueba como mucho cada 30 s.
        /// </summary>
        private static void MaybeRotateLog()
        {
            if (_logPath == null || _logWriter == null || _logMaxBytes <= 0)
                return;

            DateTime now = DateTime.UtcNow;

            if ((now - _logLastCheck).TotalSeconds < 30)
                return;

            _logLastCheck = now;

            try
            {
                if (!File.Exists(_logPath) || new FileInfo(_logPath).Length < _logMaxBytes)
                    return;

                _logWriter.Flush();
                _logWriter.Dispose();

                string old = _logPath + ".old";
                if (File.Exists(old))
                    File.Delete(old);
                File.Move(_logPath, old);

                var logStream = new FileStream(_logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                var writer = new StreamWriter(logStream, System.Text.Encoding.UTF8);
                writer.AutoFlush = true;
                Console.SetOut(writer);
                _logWriter = writer;
            }
            catch
            {
            }
        }

        private static string AutoFocalPath()
        {
            try
            {
                string dir = _logPath != null
                    ? Path.GetDirectoryName(_logPath)
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Simtrack");

                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                return Path.Combine(dir, "focal_auto.txt");
            }
            catch
            {
                return null;
            }
        }

        private static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;

            if (args != null && args.Length > 0)
            {
                for (var i = 0; i < args.Length; i++)
                {
                    string arg = args[i];

                    if (arg == "--quiet")
                        _verbose = false;

                    if (arg == "--depth")
                        FreenectHost.DepthEnabled = true;

                    if (arg == "--no-depth")
                        FreenectHost.DepthEnabled = false;

                    // Antiguedad maxima de un frame para entregarlo (ms). Por
                    // defecto 500 ms; subirlo tolera capturas lentas, bajarlo
                    // descarta frames viejos antes (auditoria de captura 1.4).
                    if (arg.StartsWith("--max-age-ms="))
                    {
                        int maxAge;

                        if (int.TryParse(arg.Substring("--max-age-ms=".Length), out maxAge) && maxAge > 0)
                            FreenectHost.MaxAgeMs = maxAge;
                        else
                            Console.WriteLine("--max-age-ms: valor no valido; se usan " +
                                FreenectHost.MaxAgeMs + " ms.");
                    }

                    if (arg.StartsWith("--dump-depth="))
                    {
                        try
                        {
                            _depthDump = new System.IO.StreamWriter(
                                arg.Substring("--dump-depth=".Length), false, System.Text.Encoding.UTF8);
                            _depthDump.WriteLine("ticks;spanPx;zFaceCm;depthCm;mad;samples");
                            _depthDump.AutoFlush = true;
                        }
                        catch
                        {
                        }
                    }

                    if (arg == "--euler=legacy")
                        RgbHeadPose.UseZyx = false;

                    if (arg.StartsWith("--dump-euler="))
                    {
                        try
                        {
                            RgbHeadPose.Dump = new System.IO.StreamWriter(
                                arg.Substring("--dump-euler=".Length), false, System.Text.Encoding.UTF8);
                            RgbHeadPose.Dump.AutoFlush = true;
                        }
                        catch
                        {
                        }
                    }

                    if (arg == "--ir-video")
                        _forceIrVideo = true;

                    // Fase 1 de docs/ADAPTIVE_TRACKING_KINECT_V1.md: YuNet sobre
                    // una ventana predictiva (ROI) con respaldo global.
                    if (arg == "--roi")
                        _roiEnabled = true;

                    if (arg.StartsWith("--roi-margin="))
                    {
                        double m;
                        if (double.TryParse(arg.Substring("--roi-margin=".Length),
                                System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out m) && m >= 0)
                        {
                            _roiMargin = m;
                            _roiMarginExplicit = true;
                        }
                    }

                    // Fase 4: perfil de comportamiento del rastreador
                    // (precision | extended); ver TrackingProfile.
                    if (arg.StartsWith("--profile="))
                        _profile = arg.Substring("--profile=".Length).Trim();

                    // Fase 2 de la propuesta: predictor de la caja intercambiable
                    // (ema = fase 1, alphabeta, kalman). Solo tiene efecto con --roi.
                    if (arg.StartsWith("--predictor="))
                    {
                        string pv = arg.Substring("--predictor=".Length).ToLowerInvariant();
                        if (pv == "ema") _predictorMode = RoiPredictor.Ema;
                        else if (pv == "alphabeta" || pv == "ab") _predictorMode = RoiPredictor.AlphaBeta;
                        else if (pv == "kalman" || pv == "kalmancv") _predictorMode = RoiPredictor.KalmanCv;
                    }

                    if (arg.StartsWith("--roi-debug="))
                    {
                        try
                        {
                            RgbHeadPose.RoiDebug = new System.IO.StreamWriter(
                                arg.Substring("--roi-debug=".Length), false, System.Text.Encoding.UTF8);
                            RgbHeadPose.RoiDebug.AutoFlush = true;
                        }
                        catch
                        {
                        }
                    }

                    if (arg == "--preview")
                        _previewEnabled = true;

                    if (arg.StartsWith("--preview-snapshot="))
                        _previewSnapshotPath = arg.Substring("--preview-snapshot=".Length);

                    if (arg.StartsWith("--dump-frame="))
                        _frameDumpPath = arg.Substring("--dump-frame=".Length);

                    if (arg.StartsWith("--log="))
                        _logPath = arg.Substring("--log=".Length);

                    if (arg.StartsWith("--rawlog="))
                        _rawLogPath = arg.Substring("--rawlog=".Length);

                    if (arg.StartsWith("--landmarklog="))
                        _landmarkLogPath = arg.Substring("--landmarklog=".Length);

                    if (arg == "--ir-markers")
                        _irMarkers = true;

                    if (arg.StartsWith("--dump-frames="))
                        _dumpFramesDir = arg.Substring("--dump-frames=".Length);

                    if (arg.StartsWith("--dump-every="))
                        int.TryParse(arg.Substring("--dump-every=".Length), out _dumpEvery);

                    if (arg.StartsWith("--dump-max="))
                        int.TryParse(arg.Substring("--dump-max=".Length), out _dumpMax);

                    if (arg.StartsWith("--log-max="))
                        long.TryParse(arg.Substring("--log-max=".Length), out _logMaxBytes);

                    if (arg.StartsWith("--markerlog="))
                    {
                        _markerLogPath = arg.Substring("--markerlog=".Length);
                        _irMarkers = true;
                    }

                    if (arg == "--alt-pnp")
                        _computeAltPnp = true;

                    if (arg == "--rotfilter=euler")
                        _quatRotFilter = false;

                    if (arg == "--auto-focal")
                        _autoFocal = true;

                    if (arg.StartsWith("--eye-cm="))
                    {
                        double eyeCm;
                        if (double.TryParse(arg.Substring("--eye-cm=".Length), System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out eyeCm) && eyeCm >= 6.0 && eyeCm <= 10.0)
                            _eyeDistanceCm = eyeCm;
                    }

                    if (arg == "--pnp=weighted")
                    {
                        _useWeightedPnp = true;
                        _computeAltPnp = true;
                    }

                    if (arg.StartsWith("--focal="))
                    {
                        double f;
                        if (double.TryParse(arg.Substring("--focal=".Length), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f) && f > 200 && f < 2000)
                            _focalPx = f;
                    }

                    if (arg.StartsWith("--record="))
                        _recordPath = arg.Substring("--record=".Length);

                    if (arg.StartsWith("--replay="))
                        _replayPath = arg.Substring("--replay=".Length);

                }
            }

            if (_recordPath != null && _replayPath != null)
            {
                Console.WriteLine("--record y --replay son incompatibles: elige grabar o reproducir.");
                return 2;
            }

            if (_logPath != null)
            {
                try
                {
                    var logStream = new FileStream(_logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                    var writer = new StreamWriter(logStream, System.Text.Encoding.UTF8);
                    writer.AutoFlush = true;
                    Console.SetOut(writer);
                    _logWriter = writer;
                }
                catch
                {
                }
            }

            // Cierre limpio del sensor (si no, se queda colgado y hay que
            // desenchufar el Kinect hasta reiniciar).
            Console.CancelKeyPress += (s, e) => Shutdown();
            AppDomain.CurrentDomain.ProcessExit += (s, e) => Shutdown();
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Shutdown();

            Console.WriteLine("Simtrack Kinect host v0.5 (libfreenect)");

            return RunFreenect();
        }

        /// <summary>
        /// Localiza la cabeza con el flujo de profundidad: se queda con la
        /// superficie mas cercana (la cara) y recorta su zona alta.
        /// </summary>
        /// <summary>
        /// Filtra el ruido temporal: el 1% de pixeles con sigma alta (bordes y
        /// angulos rasantes) concentra el 95% de la varianza (estudio del
        /// Kinect v1 como instrumento de medida).
        /// </summary>
        private static void UpdateDepthNoise(byte[] depthRaw, float[] mean, float[] variance, byte[] valid, ref bool initialized)
        {
            const float alpha = 0.1f;

            for (var i = 0; i < 640 * 480; i++)
            {
                int mm = ((depthRaw[i * 2] | (depthRaw[i * 2 + 1] << 8)) >> 3);

                if (mm < 400 || mm > 4000)
                {
                    valid[i] = 0;
                    continue;
                }

                if (!initialized)
                {
                    mean[i] = mm;
                    variance[i] = 0;
                }
                else
                {
                    float delta = mm - mean[i];
                    mean[i] += alpha * delta;
                    variance[i] = (1 - alpha) * (variance[i] + alpha * delta * delta);
                }

                valid[i] = variance[i] < 150f ? (byte)1 : (byte)0;
            }

            initialized = true;
        }

        private static bool FindHeadBox(byte[] depthRaw, byte[] valid, out int x0, out int y0, out int width, out int height, out int depthMm)
        {
            x0 = 0;
            y0 = 0;
            width = 0;
            height = 0;
            depthMm = 0;

            if (depthRaw == null || depthRaw.Length < 640 * 480 * 2)
                return false;

            int nearest = 4000;

            for (var i = 0; i < 640 * 480; i++)
            {
                // Pixeles descartados por el filtro temporal de ruido.
                if (valid != null && valid[i] == 0)
                    continue;

                int mm = ((depthRaw[i * 2] | (depthRaw[i * 2 + 1] << 8)) >> 3);

                if (mm > 400 && mm < nearest)
                    nearest = mm;
            }

            if (nearest >= 3000)
                return false;

            int limit = nearest + 300;
            int minX = 640;
            int minY = 480;
            int maxX = 0;
            int maxY = 0;
            int count = 0;

            for (var y = 0; y < 480; y++)
            {
                for (var x = 0; x < 640; x++)
                {
                    int index = y * 640 + x;

                    if (valid != null && valid[index] == 0)
                        continue;
                    int mm = ((depthRaw[index * 2] | (depthRaw[index * 2 + 1] << 8)) >> 3);

                    if (mm < 400 || mm > limit)
                        continue;

                    count++;

                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }

            if (count < 800 || maxX <= minX || maxY <= minY)
                return false;

            // La cara esta en la parte alta del bloque cercano.
            int boxWidth = maxX - minX;
            int boxHeight = maxY - minY;

            // Recorte ajustado: cuanto menos area, mas rapido va Haar + LBF.
            x0 = Math.Max(0, minX - boxWidth / 10);
            y0 = Math.Max(0, minY - boxHeight / 10);
            width = Math.Min(640 - x0, (int)(boxWidth * 1.2));
            height = Math.Min(480 - y0, (int)(boxHeight * 0.9));

            if (width < 160)
                width = Math.Min(640 - x0, 160);
            if (height < 160)
                height = Math.Min(480 - y0, 160);

            if (width < 160 || height < 160)
                return false;

            depthMm = nearest;
            return true;
        }

        /// <summary>Dibuja la malla de 68 puntos y guarda el JPEG para la app.</summary>
        private static readonly bool DebugPreview = Environment.GetEnvironmentVariable("SIMTRACK_PREVIEW_DEBUG") == "1";
        private static bool _overlayErrLogged;

        /// <summary>
        /// Con SIMTRACK_PREVIEW_SNAPSHOT_EVERY=1 el snapshot no se consume tras
        /// el primer frame: se reescribe en cada frame. Util para verificar el
        /// overlay de diagnostico en un frame con deteccion.
        /// </summary>
        private static readonly bool SnapshotEveryFrame =
            Environment.GetEnvironmentVariable("SIMTRACK_PREVIEW_SNAPSHOT_EVERY") == "1";

        private static void ComposePreview(byte[] gray, byte[] colorRaw, RgbHeadPose pose, double yaw, double pitch, double roll, bool drawMesh = true)
        {
            OpenCvSharp.Point2f[] points = pose.LastPoints;

            if (drawMesh && (points == null || points.Length < 68))
                return;

            using (var grayMat = new OpenCvSharp.Mat(480, 640, OpenCvSharp.MatType.CV_8UC1))
            using (var color = new OpenCvSharp.Mat())
            {
                if (DebugPreview) Console.WriteLine("preview: copia gris (" + gray.Length + ")");
                System.Runtime.InteropServices.Marshal.Copy(gray, 0, grayMat.Data, gray.Length);
                if (DebugPreview) Console.WriteLine("preview: gris copiado");

                if (colorRaw != null)
                {
                    // Camara RGB: se usa tal cual.
                    using (var bgra = new OpenCvSharp.Mat(480, 640, OpenCvSharp.MatType.CV_8UC4))
                    {
                        System.Runtime.InteropServices.Marshal.Copy(colorRaw, 0, bgra.Data, colorRaw.Length);
                        if (DebugPreview) Console.WriteLine("preview: color copiado");
                        OpenCvSharp.Cv2.CvtColor(bgra, color, OpenCvSharp.ColorConversionCodes.BGRA2BGR);
                        if (DebugPreview) Console.WriteLine("preview: BGR listo");
                    }
                }
                else
                {
                    // IR: la mayoria de pixeles no tienen retorno (0). Se estira
                    // solo el rango de los pixeles validos y se aplica CLAHE.
                    var histogram = new int[256];

                    for (var i = 0; i < gray.Length; i++)
                        histogram[gray[i]]++;

                    int total = gray.Length - histogram[0];
                    int lowCount = (int)(total * 0.02);
                    int highCount = (int)(total * 0.98);
                    int accumulated = 0;
                    int lowBin = 1;
                    int highBin = 255;

                    for (var bin = 1; bin < 256; bin++)
                    {
                        accumulated += histogram[bin];

                        if (accumulated < lowCount) lowBin = bin;
                        if (accumulated < highCount) highBin = bin;
                    }

                    if (highBin <= lowBin) highBin = lowBin + 1;

                    var lut = new byte[256];

                    for (var i = 0; i < 256; i++)
                    {
                        if (i <= lowBin)
                        {
                            lut[i] = 0;
                            continue;
                        }

                        double normalized = (i - lowBin) / (double)(highBin - lowBin);

                        if (normalized > 1) normalized = 1;

                        lut[i] = (byte)(Math.Pow(normalized, 0.55) * 255.0);
                    }

                    using (var bright = new OpenCvSharp.Mat())
                    using (var enhanced = new OpenCvSharp.Mat())
                    using (var clahe = OpenCvSharp.Cv2.CreateCLAHE(4.0, new OpenCvSharp.Size(8, 8)))
                    {
                        OpenCvSharp.Cv2.LUT(grayMat, lut, bright);
                        clahe.Apply(bright, enhanced);
                        OpenCvSharp.Cv2.CvtColor(enhanced, color, OpenCvSharp.ColorConversionCodes.GRAY2BGR);
                    }
                }

                if (drawMesh)
                {
                    if (DebugPreview) Console.WriteLine("preview: rect " + pose.LastFaceRect);
                    OpenCvSharp.Cv2.Rectangle(color, pose.LastFaceRect, new OpenCvSharp.Scalar(0, 255, 0), 1);

                    DrawChain(color, points, 0, 17, false);
                    DrawChain(color, points, 17, 22, false);
                    DrawChain(color, points, 22, 27, false);
                    DrawChain(color, points, 27, 31, false);
                    DrawChain(color, points, 30, 36, false);
                    DrawChain(color, points, 36, 42, true);
                    DrawChain(color, points, 42, 48, true);
                    DrawChain(color, points, 48, 60, true);
                    DrawChain(color, points, 60, 68, true);

                    for (var i = 0; i < 68; i++)
                        OpenCvSharp.Cv2.Circle(color, new OpenCvSharp.Point((int)points[i].X, (int)points[i].Y), 2, new OpenCvSharp.Scalar(0, 255, 255), -1);
                }
                else
                {
                    // Sin deteccion en este frame: no se dibuja una malla vieja
                    // (pareceria que la cara no se sigue y engana).
                    OpenCvSharp.Cv2.PutText(
                        color,
                        "buscando cara...",
                        new OpenCvSharp.Point(10, 68),
                        OpenCvSharp.HersheyFonts.HersheySimplex,
                        0.55,
                        new OpenCvSharp.Scalar(0, 200, 255),
                        1);
                }

                OpenCvSharp.Cv2.PutText(
                    color,
                    string.Format("yaw {0:F0}  pitch {1:F0}  roll {2:F0}", yaw, pitch, roll),
                    new OpenCvSharp.Point(10, 24),
                    OpenCvSharp.HersheyFonts.HersheySimplex,
                    0.7,
                    new OpenCvSharp.Scalar(0, 255, 0),
                    1);

                OpenCvSharp.Cv2.PutText(
                    color,
                    string.Format("q {0:F0}%  fps {1}  prof {2}", pose.LastQuality * 100.0, _lastFpsText, _lastProfText),
                    new OpenCvSharp.Point(10, 46),
                    OpenCvSharp.HersheyFonts.HersheySimplex,
                    0.55,
                    new OpenCvSharp.Scalar(0, 220, 120),
                    1);

                // Diagnostico del rastreador en el preview (fase 4, propuesta
                // 6): rectangulo de ROI, centro predicho y estado/motivos/
                // contadores. Solo se dibuja con rastreador activo y cliente de
                // preview (ComposePreview ya esta condicionado a PreviewWanted).
                RoiTracker roi = pose.Roi;

                if (roi != null && roi.LastRoiW > 0 && roi.LastRoiH > 0)
                {
                    try
                    {
                        OpenCvSharp.Cv2.Rectangle(
                            color,
                            new OpenCvSharp.Point(roi.LastRoiX, roi.LastRoiY),
                            new OpenCvSharp.Point(roi.LastRoiX + roi.LastRoiW, roi.LastRoiY + roi.LastRoiH),
                            new OpenCvSharp.Scalar(0, 255, 255),
                            1);

                        // Centro predicho (cruz magenta); el centro detectado ya
                        // esta marcado por el rectangulo verde de la cara.
                        int pcx = roi.LastRoiX + roi.LastRoiW / 2;
                        int pcy = roi.LastRoiY + roi.LastRoiH / 2;

                        OpenCvSharp.Cv2.Line(color,
                            new OpenCvSharp.Point(pcx - 8, pcy), new OpenCvSharp.Point(pcx + 8, pcy),
                            new OpenCvSharp.Scalar(255, 0, 255), 2);
                        OpenCvSharp.Cv2.Line(color,
                            new OpenCvSharp.Point(pcx, pcy - 8), new OpenCvSharp.Point(pcx, pcy + 8),
                            new OpenCvSharp.Scalar(255, 0, 255), 2);

                        string estLine = string.Format("est {0}  roi {1}x{2}  {3}  g={4} m={5} r={6}",
                            RoiStateChar(roi.State), roi.LastRoiW, roi.LastRoiH,
                            roi.LastGlobalReason, roi.GlobalFrames, roi.Misses, roi.Reacquires);

                        // Fondo oscuro atras del texto: sobre ventanas claras el
                        // blanco puro desaparece (verificado en replay).
                        OpenCvSharp.Cv2.Rectangle(color,
                            new OpenCvSharp.Point(6, 78), new OpenCvSharp.Point(400, 96),
                            new OpenCvSharp.Scalar(0, 0, 0), -1);

                        OpenCvSharp.Cv2.PutText(
                            color,
                            estLine,
                            new OpenCvSharp.Point(10, 90),
                            OpenCvSharp.HersheyFonts.HersheySimplex,
                            0.55,
                            new OpenCvSharp.Scalar(255, 255, 255),
                            1);
                    }
                    catch (Exception exOverlay)
                    {
                        if (_overlayErrLogged)
                        {
                            // Una sola vez: no inunda el log.
                        }
                        else
                        {
                            _overlayErrLogged = true;
                            Console.WriteLine("Preview overlay fallo: " + exOverlay.Message);
                        }
                    }
                }

                byte[] jpeg;
                OpenCvSharp.Cv2.ImEncode(".jpg", color, out jpeg, new OpenCvSharp.ImageEncodingParam(OpenCvSharp.ImwriteFlags.JpegQuality, 75));

                lock (_previewLock)
                {
                    _previewJpeg = jpeg;
                    _previewJpegVersion++;
                    _previewSignal.Set();
                }

                if (_previewSnapshotPath != null)
                {
                    try
                    {
                        System.IO.File.WriteAllBytes(_previewSnapshotPath, jpeg);
                        Console.WriteLine("Preview: guardado " + _previewSnapshotPath);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("Preview: " + ex.Message);
                    }

                    if (!SnapshotEveryFrame)
                        _previewSnapshotPath = null;
                }
            }
        }
        private static void DrawChain(OpenCvSharp.Mat image, OpenCvSharp.Point2f[] points, int from, int to, bool closed)
        {
            var chain = new OpenCvSharp.Point[to - from];

            for (var i = from; i < to; i++)
                chain[i - from] = new OpenCvSharp.Point((int)points[i].X, (int)points[i].Y);

            for (var i = 0; i < chain.Length - 1; i++)
                OpenCvSharp.Cv2.Line(image, chain[i], chain[i + 1], new OpenCvSharp.Scalar(0, 220, 0), 1);

            if (closed)
                OpenCvSharp.Cv2.Line(image, chain[chain.Length - 1], chain[0], new OpenCvSharp.Scalar(0, 220, 0), 1);
        }

        /// <summary>La vista solo se compone si hay alguien mirando (o un snapshot).</summary>
        private static bool PreviewWanted()
        {
            return _previewEnabled && (System.Threading.Volatile.Read(ref _previewClients) > 0 || _previewSnapshotPath != null);
        }

        private static void StartPreviewServer()
        {
            try
            {
                _previewListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 4249);
                _previewListener.Start();
            }
            catch (Exception ex)
            {
                Console.WriteLine("Preview: " + ex.Message);
                return;
            }

            var thread = new System.Threading.Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        System.Net.Sockets.TcpClient client = _previewListener.AcceptTcpClient();
                        var worker = new System.Threading.Thread(() => ServePreview(client));
                        worker.IsBackground = true;
                        worker.Start();
                    }
                    catch
                    {
                        return;
                    }
                }
            });

            thread.IsBackground = true;
            thread.Start();
            Console.WriteLine("Preview en TCP 4249.");
        }

        private static void ServePreview(System.Net.Sockets.TcpClient client)
        {
            System.Threading.Interlocked.Increment(ref _previewClients);

            try
            {
                using (client)
                using (System.Net.Sockets.NetworkStream stream = client.GetStream())
                {
                    long sentVersion = -1;

                    while (!_quitRequested)
                    {
                        byte[] jpeg;
                        long version;

                        lock (_previewLock)
                        {
                            jpeg = _previewJpeg;
                            version = _previewJpegVersion;
                        }

                        if (jpeg != null && version != sentVersion)
                        {
                            byte[] length = BitConverter.GetBytes(jpeg.Length);
                            stream.Write(length, 0, 4);
                            stream.Write(jpeg, 0, jpeg.Length);
                            sentVersion = version;
                        }
                        else
                        {
                            // Sin frame nuevo: dormir hasta que la camara avise
                            // (antes se sondeaba cada 5 ms).
                            _previewSignal.WaitOne(200);
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                System.Threading.Interlocked.Decrement(ref _previewClients);
            }
        }

        private static void SaveGrayPng(byte[] gray, int width, int height, string path)
        {
            using (var bitmap = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format8bppIndexed))
            {
                System.Drawing.Imaging.ColorPalette palette = bitmap.Palette;

                for (var i = 0; i < 256; i++)
                    palette.Entries[i] = System.Drawing.Color.FromArgb(i, i, i);

                bitmap.Palette = palette;

                System.Drawing.Rectangle rect = new System.Drawing.Rectangle(0, 0, width, height);
                System.Drawing.Imaging.BitmapData data = bitmap.LockBits(rect, System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format8bppIndexed);

                try
                {
                    for (var y = 0; y < height; y++)
                    {
                        IntPtr row = IntPtr.Add(data.Scan0, y * data.Stride);
                        System.Runtime.InteropServices.Marshal.Copy(gray, y * width, row, width);
                    }
                }
                finally
                {
                    bitmap.UnlockBits(data);
                }

                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        /// <summary>Cierra el sensor sin dejarlo en estado zombi.</summary>
        private static void Shutdown()
        {
            try
            {
                if (_recorder != null)
                {
                    _recorder.Dispose();
                    _recorder = null;
                }

                if (_freenect != null)
                {
                    _freenect.Dispose();
                    _freenect = null;
                }
            }
            catch
            {
            }

            try
            {
                if (_control != null)
                {
                    _control.Close();
                    _control = null;
                }
            }
            catch
            {
            }

            try
            {
                if (_previewListener != null)
                {
                    _previewListener.Stop();
                    _previewListener = null;
                }
            }
            catch
            {
            }
        }

        /// <summary>
        /// Canal de control local (UDP 4248) para mover el motor de la camara
        /// desde la app sin abrir el sensor dos veces.
        /// </summary>
        private static void StartControlServer()
        {
            try
            {
                _control = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 4248));
            }
            catch (Exception ex)
            {
                Console.WriteLine("Control: " + ex.Message);
                return;
            }

            var thread = new System.Threading.Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        System.Net.IPEndPoint remote = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                        byte[] data = _control.Receive(ref remote);
                        string text = System.Text.Encoding.UTF8.GetString(data).Trim();

                        if (text == "quit")
                        {
                            try
                            {
                                byte[] bye = System.Text.Encoding.UTF8.GetBytes("bye");
                                _control.Send(bye, bye.Length, remote);
                            }
                            catch
                            {
                            }

                            Console.WriteLine("Control: orden de cierre.");
                            _quitRequested = true;
                            continue;
                        }

                        if (text.StartsWith("angle"))
                        {
                            int delta = 0;
                            string[] parts = text.Split(' ');

                            if (parts.Length > 1)
                                int.TryParse(parts[1], out delta);

                            int angle = ApplyAngleDelta(delta);
                            byte[] reply = System.Text.Encoding.UTF8.GetBytes("angle=" + angle);
                            _control.Send(reply, reply.Length, remote);
                        }
                    }
                    catch
                    {
                        return;
                    }
                }
            });

            thread.IsBackground = true;
            thread.Start();
            Console.WriteLine("Control local en UDP 4248 (motor de la camara).");
        }

        private static int ApplyAngleDelta(int delta)
        {
            // Base: el ultimo angulo conocido. Si la lectura del motor falla
            // (NaN), no se inventa un 0 que desplazaria el objetivo.
            int current = _freenectAngle;

            try
            {
                if (_freenect != null)
                {
                    double tiltNow = _freenect.GetTilt();

                    if (!double.IsNaN(tiltNow))
                        current = (int)Math.Round(tiltNow);
                }
            }
            catch
            {
            }

            int target = current + delta;

            if (target > 27) target = 27;
            if (target < -27) target = -27;

            try
            {
                if (_freenect != null)
                {
                    _freenect.SetTilt(target);
                    _freenectAngle = target;

                    try
                    {
                        string angleFile = AngleFilePath();
                        if (angleFile != null)
                            File.WriteAllText(angleFile, target.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                    catch
                    {
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Motor: " + ex.Message);
            }

            return target;
        }

        /// <summary>
        /// Modo libfreenect: RGB + profundidad simultaneos (driver libusbK).
        /// Deteccion con YuNet sobre la imagen de color.
        /// </summary>
        /// <summary>
        /// Modo libfreenect: RGB (YuNet) o IR (Haar+LBF) segun la luz, con
        /// profundidad en mm simultanea. Cambia de modo solo cuando hace falta.
        /// </summary>
        private static int RunFreenect()
        {
            string bin = AppContext.BaseDirectory;
            string cascade = System.IO.Path.Combine(bin, "haarcascade_frontalface_default.xml");
            string facemark = System.IO.Path.Combine(bin, "lbfmodel.yaml");
            string yunetModel = System.IO.Path.Combine(bin, "face_detection_yunet_2023mar.onnx");

            if (!System.IO.File.Exists(cascade) || !System.IO.File.Exists(facemark))
            {
                Console.WriteLine("Faltan los modelos Haar/LBF junto al ejecutable.");
                return 4;
            }

            if (_autoFocal)
            {
                try
                {
                    string focalFile = AutoFocalPath();

                    if (focalFile != null && File.Exists(focalFile))
                    {
                        string[] lines = File.ReadAllLines(focalFile);
                        double saved;
                        double spread;

                        if (lines.Length > 0 && double.TryParse(lines[0].Trim(), System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out saved) && saved > 300 && saved < 900)
                            _focalPx = saved;

                        if (lines.Length > 1 && double.TryParse(lines[1].Trim(), System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out spread) && spread >= 0)
                            _focalSpreadPx = spread;
                    }
                }
                catch
                {
                }
            }

            var pose = new RgbHeadPose(cascade, facemark, 640, 480);
            pose.SetFocal(_focalPx);
            pose.ComputeAltPnp = _computeAltPnp;

            if (_roiEnabled)
            {
                pose.Roi = new RoiTracker { Predictor = _predictorMode };

                if (_profile.Length > 0)
                {
                    if (!TrackingProfile.Apply(pose.Roi, _profile))
                        Console.WriteLine("Perfil desconocido: " + _profile +
                            " (usa precision|extended); se conservan los defaults.");
                }

                // Un margen explicito en la linea de comandos gana al perfil.
                if (_roiMarginExplicit)
                    pose.Roi.BaseMarginFraction = _roiMargin;

                Console.WriteLine("ROI: activa (--roi); perfil=" +
                    (_profile.Length > 0 ? _profile : "defecto") +
                    "; predictor=" + _predictorMode + ".");
            }
            Console.WriteLine("Focal: " + _focalPx.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " px"
                + (_autoFocal
                    ? " (auto, +-" + _focalSpreadPx.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
                      + " px, ojo " + _eyeDistanceCm.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " cm)"
                    : ""));

            if (System.IO.File.Exists(yunetModel))
                pose.EnableYuNet(yunetModel);

            IKinectSource freenect;

            if (_replayPath != null)
            {
                // Reproduccion sin sensor (FakeNect): los frames salen de la
                // grabacion con el mismo orden y ritmo que en la sesion viva.
                try
                {
                    var replayer = new SessionReplayer(_replayPath);
                    _replayer = replayer;
                    freenect = replayer;
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Replay no disponible: " + ex.Message);
                    return 6;
                }

                Console.WriteLine("Reproduciendo grabacion: " + _replayPath + " (sin sensor Kinect).");
            }
            else
            {
                var live = new FreenectHost();

                try
                {
                    live.Open();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Freenect no disponible: " + ex.Message);
                    return 6;
                }

                if (_recordPath != null)
                {
                    try
                    {
                        // El tilt de la cabecera es el real del motor; si la
                        // lectura falla se anota 0 (no basura) y se avisa.
                        double headerTilt = live.GetTilt();

                        if (double.IsNaN(headerTilt))
                        {
                            headerTilt = 0.0;
                            Console.WriteLine("Grabacion: el motor no dio lectura de tilt; cabecera con 0 grados.");
                        }

                        _recorder = new SessionRecorder(_recordPath, live.VideoWidth, live.VideoHeight,
                            FreenectHost.DepthEnabled, headerTilt);
                        Console.WriteLine("Grabando sesion cruda: " + _recordPath + " (tilt cabecera " +
                            headerTilt.ToString(System.Globalization.CultureInfo.InvariantCulture) + " grados).");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("Grabacion no disponible: " + ex.Message);
                        _recorder = null;
                    }
                }

                freenect = live;
            }

            _freenect = freenect;

            try
            {
                // Primero el angulo real del motor; si no se puede leer (NaN o
                // fuera de rango), el ultimo guardado en disco.
                double tiltNow = freenect.GetTilt();

                if (!double.IsNaN(tiltNow) && tiltNow >= -27 && tiltNow <= 27)
                {
                    int current = (int)Math.Round(tiltNow);
                    _freenectAngle = current;
                    Console.WriteLine("Motor: angulo real " + current + " grados (compensado en la pose).");
                }
                else
                {
                    Console.WriteLine("Motor: lectura de tilt no fiable (" +
                        tiltNow.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                        "); uso el ultimo angulo guardado.");

                    string angleFile = AngleFilePath();
                    if (angleFile != null && File.Exists(angleFile))
                    {
                        int saved;
                        if (int.TryParse(File.ReadAllText(angleFile).Trim(), out saved) && saved >= -27 && saved <= 27)
                        {
                            freenect.SetTilt(saved);
                            _freenectAngle = saved;
                            Console.WriteLine("Motor: angulo guardado " + saved + " grados (compensado en la pose).");
                        }
                    }
                }
            }
            catch (Exception exTilt)
            {
                Console.WriteLine("Motor: no se pudo leer el tilt (" + exTilt.Message + ").");
            }

            if (_forceIrVideo)
                freenect.SetIrMode(true);

            StartControlServer();

            if (_previewEnabled || _previewSnapshotPath != null)
                StartPreviewServer();

            var gray = new byte[640 * 488];
            var previewGray = new byte[640 * 480];
            var bgr = new byte[640 * 480 * 3];
            var bgra = new byte[640 * 480 * 4];
            var depthRaw = new byte[640 * 480 * 2];
            var depthMean = new float[640 * 480];
            var depthVar = new float[640 * 480];
            var depthValid = new byte[640 * 480];
            var depthInit = false;
            var darkSince = DateTime.MinValue;
            var brightSince = DateTime.MinValue;
            var lastPoseAt = DateTime.MinValue;
            int reacquireFrames = 0;
            long lastVideoFrame = -1;
            double lastQuality = 1.0;
            double lastQYaw = 1.0, lastQPitch = 1.0, lastQRoll = 1.0;
            double lastYaw = 0, lastPitch = 0, lastRoll = 0;
            double lastX = 0, lastY = 0, lastZ = 150;
            double lastFaceCx = 0, lastFaceCy = 0;
            // Razon de validez de la region de profundidad del ultimo frame
            // aceptado (FASE 3); se reporta en la telemetria como dval=.
            double lastDepthValid = 0;
            // Hint espacial con prediccion de velocidad (FASE 2, T1): el hint
            // que ve el detector lidera el ultimo centro aceptado en el
            // movimiento, en vez de quedarse con el centro viejo.
            SpatialHint _spatialHint = new SpatialHint();
            double lastErr = 0;

            Console.WriteLine("Freenect abierto (RGB/IR" +
                (FreenectHost.DepthEnabled ? " + profundidad" : " + Z por tamano de cara") +
                "). Enviando pose a 127.0.0.1:" + PosePort + ".");

            if (_rawLogPath != null)
            {
                try
                {
                    _rawLog = new System.IO.StreamWriter(_rawLogPath, false);
                    _rawLog.AutoFlush = true;
                    Console.WriteLine("Rawlog: " + _rawLogPath);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Rawlog: " + ex.Message);
                    _rawLog = null;
                }
            }

            if (_landmarkLogPath != null)
            {
                try
                {
                    _landmarkLog = new System.IO.StreamWriter(_landmarkLogPath, false);
                    _landmarkLog.AutoFlush = true;
                    Console.WriteLine("Landmarklog: " + _landmarkLogPath);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Landmarklog: " + ex.Message);
                    _landmarkLog = null;
                }
            }

            if (_markerLogPath != null)
            {
                try
                {
                    _markerLog = new System.IO.StreamWriter(_markerLogPath, false);
                    _markerLog.AutoFlush = true;
                    Console.WriteLine("Markerlog: " + _markerLogPath);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Markerlog: " + ex.Message);
                    _markerLog = null;
                }
            }

            var lastReport = DateTime.UtcNow;
            long frames = 0;
            long poses = 0;
            int spikes = 0;
            long rejNoFace = 0, rejErr = 0, rejGate = 0, rejRange = 0, rejSpike = 0;

            while (!_quitRequested)
            {
                byte[] video;
                short[] depth;
                bool isIr;

                if (!freenect.TryGetFrames(out video, out isIr, out depth))
                {
                    if (_replayer != null && _replayer.Eof)
                    {
                        Console.WriteLine("Replay: fin de la grabacion (" + _replayer.VideoFrameCount +
                            " frames de video, " + _replayer.DepthFrames + " de profundidad).");
                        break;
                    }

                    DateTime stallNow = DateTime.UtcNow;

                    if (_stallSince == DateTime.MinValue)
                        _stallSince = stallNow;
                    else
                    {
                        double stallMs = (stallNow - _stallSince).TotalMilliseconds;

                        // libfreenect no resucita un dispositivo retirado: sin
                        // reabrir, la captura queda estancada para siempre. Se
                        // reintenta cada 5 s mientras dure el estancamiento; al
                        // llegar frames, el contador se reinicia.
                        if (stallMs > 3000 && (stallNow - _reopenAt).TotalMilliseconds > 5000)
                        {
                            _reopenAt = stallNow;
                            _reopenTries++;
                            Console.WriteLine("Captura estancada " + (int)stallMs +
                                " ms: reabriendo el dispositivo (intento " + _reopenTries + ").");
                            FreenectHost fh = freenect as FreenectHost;
                            if (fh != null) fh.Reopen();
                        }

                        if (stallMs > 5000 && (stallNow - _stallWarnedAt).TotalMilliseconds > 10000)
                        {
                            _stallWarnedAt = stallNow;
                            Console.WriteLine("Captura estancada: sin frames nuevos desde hace " +
                                (int)stallMs + " ms (antiguedad maxima " +
                                FreenectHost.MaxAgeMs + " ms; revisar USB/sensor).");
                        }
                    }

                    System.Threading.Thread.Sleep(3);
                    continue;
                }

                _stallSince = DateTime.MinValue;
                _reopenTries = 0;

                // Diferencia de antiguedad entre el frame de video y el de
                // profundidad: si son de instantes distintos no se mezclan.
                double depthSkewMs = Math.Abs(freenect.DepthAgeMs - freenect.VideoAgeMs);

                // No reprocesar el mismo frame de video varias veces: solo se
                // analiza cuando llega uno nuevo (la salida sigue a 250 Hz por
                // la app, que mantiene la ultima pose).
                long videoFrame = freenect.VideoFrameCount;

                if (videoFrame == lastVideoFrame)
                {
                    System.Threading.Thread.Sleep(1);
                    continue;
                }

                lastVideoFrame = videoFrame;

                if (_recorder != null)
                {
                    // Se graba exactamente lo que consume el bucle: el frame de
                    // video nuevo y el frame de profundidad vigente (solo si ha
                    // cambiado desde la ultima grabacion). El recorder copia los
                    // buffers antes de escribir en disco.
                    long depthFrame = freenect.DepthFrames;

                    if (depth != null && depthFrame != _lastRecordedDepthFrame)
                    {
                        _recorder.AddDepth(depth);
                        _lastRecordedDepthFrame = depthFrame;
                    }

                    _recorder.AddVideo(isIr, video);
                }

                _captureTicks = DateTime.UtcNow.Ticks;

                frames++;
                bool detected = false;
                bool rejectedByErr = false;
                double px = 0, py = 0, pz = 0, yaw = 0, pitch = 0, roll = 0;

                if (!isIr)
                {
                    // Brillo medio (muestreo) para decidir si hace falta IR.
                    long sum = 0;
                    int samples = 0;

                    for (var i = 0; i < video.Length; i += 3 * 97)
                    {
                        sum += (video[i] + video[i + 1] + video[i + 2]) / 3;
                        samples++;
                    }

                    double brightness = samples > 0 ? sum / (double)samples : 0;
                    _lastBrightness = brightness;

                    if (brightness < 18)
                    {
                        if (darkSince == DateTime.MinValue)
                            darkSince = DateTime.UtcNow;
                        else if ((DateTime.UtcNow - darkSince).TotalSeconds > 1.5)
                        {
                            freenect.SetIrMode(true);
                            darkSince = DateTime.MinValue;
                            Console.WriteLine("Fusion: poca luz (" + brightness.ToString("F0") + "), cambio a IR.");
                            continue;
                        }
                    }
                    else
                    {
                        darkSince = DateTime.MinValue;
                    }

                    for (var i = 0; i < 640 * 480; i++)
                    {
                        byte r = video[i * 3];
                        byte g = video[i * 3 + 1];
                        byte b = video[i * 3 + 2];

                        bgr[i * 3] = b;
                        bgr[i * 3 + 1] = g;
                        bgr[i * 3 + 2] = r;
                        gray[i] = (byte)((r * 299 + g * 587 + b * 114) / 1000);

                        bgra[i * 4] = b;
                        bgra[i * 4 + 1] = g;
                        bgra[i * 4 + 2] = r;
                        bgra[i * 4 + 3] = 255;
                    }

                    if (_frameDumpPath != null)
                    {
                        try
                        {
                            using (var fm = new OpenCvSharp.Mat(480, 640, OpenCvSharp.MatType.CV_8UC3))
                            {
                                System.Runtime.InteropServices.Marshal.Copy(bgr, 0, fm.Data, bgr.Length);
                                OpenCvSharp.Cv2.ImWrite(_frameDumpPath, fm);
                            }
                            Console.WriteLine("Frame guardado " + _frameDumpPath);
                        }
                        catch (Exception exF)
                        {
                            Console.WriteLine("Frame: " + exF.Message);
                        }
                        _frameDumpPath = null;
                    }

                    MaybeDumpFrame(bgr, false, 640, 480);

                    try
                    {
                        detected = pose.TryEstimateYuNet(bgr, out px, out py, out pz, out yaw, out pitch, out roll);
                        lastErr = pose.LastReprojectionError;

                        // Un ajuste con error de reproyeccion alto suele ser una
                        // cara girada o puntos del LBF mal colocados: mejor no
                        // publicar esa pose (se mantiene la anterior 600 ms).
                        if (detected && lastErr > 9.0)
                        {
                            detected = false;
                            rejectedByErr = true;
                        }
                    }
                    catch (Exception exReg)
                    {
                        Console.WriteLine("TryEstimateYuNet excepcion: " + exReg.Message);
                    }
                }
                else
                {
                    int width = freenect.VideoWidth;
                    int height = freenect.VideoHeight;

                    for (var i = 0; i < width * height; i++)
                        gray[i] = (byte)(((video[i * 2] | (video[i * 2 + 1] << 8)) >> 2) & 0xFF);

                    if (_frameDumpPath != null)
                    {
                        try
                        {
                            using (var fm = new OpenCvSharp.Mat(height, width, OpenCvSharp.MatType.CV_8UC1))
                            {
                                System.Runtime.InteropServices.Marshal.Copy(gray, 0, fm.Data, width * height);
                                OpenCvSharp.Cv2.ImWrite(_frameDumpPath, fm);
                            }
                            Console.WriteLine("Frame IR guardado " + _frameDumpPath);
                        }
                        catch (Exception exF)
                        {
                            Console.WriteLine("Frame IR: " + exF.Message);
                        }
                        _frameDumpPath = null;
                    }

                    if (_irMarkers)
                    {
                        int markerCount = IrMarkerDetector.Detect(gray, width, height, 230, 3, 4000, _markerBuffer);

                        if (_markerLog != null)
                        {
                            var mb = new System.Text.StringBuilder();
                            mb.Append((DateTime.UtcNow.Ticks / 10000.0).ToString(System.Globalization.CultureInfo.InvariantCulture));
                            mb.Append(';').Append(markerCount);

                            for (var m = 0; m < markerCount; m++)
                            {
                                mb.Append(';').Append(_markerBuffer[m].X.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
                                mb.Append(';').Append(_markerBuffer[m].Y.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
                                mb.Append(';').Append(_markerBuffer[m].Area);
                            }

                            _markerLog.WriteLine(mb.ToString());
                        }
                    }

                    MaybeDumpFrame(gray, true, width, height);

                    // Conversion de mm al formato de 16 bits que usa FindHeadBox.
                    // Sin profundidad (IR a oscuras con --no-depth, o replay sin
                    // frames de profundidad) no hay conversion posible: la caja
                    // de cabeza no existe, la pose degrada a TryEstimateGrayPlain
                    // y se avisa (bloqueos 33: antes esto crasheaba con depth=null).
                    bool depthAvailable = depth != null && depth.Length >= 640 * 480;
                    bool depthOk = false;
                    int headX = 0, headY = 0, headW = 0, headH = 0, headMm = 0;

                    if (depthAvailable)
                    {
                        for (var i = 0; i < 640 * 480; i++)
                        {
                            int mm = depth[i];

                            if (mm < 400 || mm > 4000)
                            {
                                depthRaw[i * 2] = 0;
                                depthRaw[i * 2 + 1] = 0;
                            }
                            else
                            {
                                int raw = mm << 3;
                                depthRaw[i * 2] = (byte)(raw & 0xFF);
                                depthRaw[i * 2 + 1] = (byte)((raw >> 8) & 0xFF);
                            }
                        }

                        UpdateDepthNoise(depthRaw, depthMean, depthVar, depthValid, ref depthInit);

                        depthOk = FindHeadBox(depthRaw, depthValid, out headX, out headY, out headW, out headH, out headMm);
                    }
                    else
                    {
                        if ((DateTime.UtcNow - _irNoDepthLogAt).TotalSeconds >= 10.0)
                        {
                            _irNoDepthLogAt = DateTime.UtcNow;
                            Console.WriteLine("IR sin profundidad: sin caja de cabeza, pose degradada (TryEstimateGrayPlain).");
                        }
                    }

                    try
                    {
                        if (depthOk)
                        {
                            detected = pose.TryEstimateGrayRoi(gray, headX, headY, headW, headH,
                                out px, out py, out pz, out yaw, out pitch, out roll);
                        }

                        if (!detected)
                        {
                            detected = pose.TryEstimateGrayPlain(gray,
                                out px, out py, out pz, out yaw, out pitch, out roll);
                        }
                    }
                    catch (Exception)
                    {
                    }

                    long isum = 0;

                    for (var i = 0; i < width * height; i += 97)
                        isum += gray[i];

                    double irBrightness = isum / (double)((width * height) / 97 + 1);
                    _lastIrBrightness = irBrightness;

                    if (!_forceIrVideo && irBrightness > 70)
                    {
                        if (brightSince == DateTime.MinValue)
                            brightSince = DateTime.UtcNow;
                        else if ((DateTime.UtcNow - brightSince).TotalSeconds > 4)
                        {
                            freenect.SetIrMode(false);
                            brightSince = DateTime.MinValue;
                            Console.WriteLine("Fusion: hay luz de nuevo, vuelvo a RGB.");
                            continue;
                        }
                    }
                    else
                    {
                        brightSince = DateTime.MinValue;
                    }

                    // Sonda RGB cada 20 s: el umbral ir>70 no llega en
                    // habitaciones LED (ibr=24-25 medido con luces encendidas
                    // y apagadas). Dos sondas consecutivas con luz devuelven a
                    // RGB; una oscura reinicia la cuenta.
                    if (!_forceIrVideo && (DateTime.UtcNow - _irProbeAt).TotalSeconds > 20)
                    {
                        _irProbeAt = DateTime.UtcNow;
                        double probeBr;
                        FreenectHost fhProbe = freenect as FreenectHost;

                        if (fhProbe != null && fhProbe.ProbeRgbFrame(out probeBr))
                        {
                            _lastProbeBr = probeBr;

                            if (probeBr > 18)
                                _probeOk++;
                            else
                                _probeOk = 0;

                            Console.WriteLine("Fusion: sonda RGB br=" + probeBr.ToString("F0") +
                                " (" + _probeOk + "/2).");

                            if (_probeOk >= 2)
                            {
                                _probeOk = 0;
                                freenect.SetIrMode(false);
                                brightSince = DateTime.MinValue;
                                Console.WriteLine("Fusion: dos sondas con luz, vuelvo a RGB.");
                                continue;
                            }
                        }
                    }
                }

                // Grabacion de landmarks (68 puntos) para el banco de PnP offline.
                if (_landmarkLog != null)
                {
                    var sb = new System.Text.StringBuilder();
                    sb.Append((DateTime.UtcNow.Ticks / 10000.0).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    sb.Append(";");

                    if (detected && pose.LastPoints != null && pose.LastPoints.Length >= 68)
                    {
                        sb.Append("1;");
                        sb.Append(pose.LastFaceRect.X).Append(';').Append(pose.LastFaceRect.Y).Append(';');
                        sb.Append(pose.LastFaceRect.Width).Append(';').Append(pose.LastFaceRect.Height);

                        for (var k = 0; k < 68; k++)
                        {
                            sb.Append(';').Append(pose.LastPoints[k].X.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
                            sb.Append(';').Append(pose.LastPoints[k].Y.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
                        }
                    }
                    else
                    {
                        sb.Append("0");
                    }

                    _landmarkLog.WriteLine(sb.ToString());
                }

                // Telemetria: costo de deteccion de este frame y rechazos "sin cara".
                AddStat(_statDetectMs, pose.LastDetectMs);
                AddStat(_statLbfMs, pose.LastLbfMs);
                AddStat(_statPnpMs, pose.LastPnpMs);

                if (!detected)
                {
                    if (rejectedByErr)
                        rejErr++;
                    else
                        rejNoFace++;

                    // En perdida, la velocidad del hint no vale nada: fuera.
                    _spatialHint.NotifyLoss();
                }

                // Reacquisition gate: tras una perdida de deteccion (>300 ms) no
                // se publica nada hasta tener 3 detecciones consecutivas. Asi la
                // pose no salta de golpe al recuperar la cara.
                if (detected)
                {
                    bool wasLost = lastPoseAt == DateTime.MinValue || (DateTime.UtcNow - lastPoseAt).TotalMilliseconds > 300.0;

                    if (wasLost)
                    {
                        reacquireFrames++;

                        if (reacquireFrames < 3)
                        {
                            detected = false;
                            rejGate++;
                        }
                    }
                    else
                    {
                        reacquireFrames = 0;
                    }
                }
                else
                {
                    reacquireFrames = 0;
                }

                if (detected)
                {
                    poses++;
                    lastPoseAt = DateTime.UtcNow;

                    double mad; int samplesUsed;
                    int depthMm;
                    double depthValidRatio;
                    depthMm = CentralDepthMm(depth, pose.LastFaceRect, out mad, out samplesUsed, out depthValidRatio);
                    lastDepthValid = depthValidRatio;
                    string quality = DepthQuality(mad, samplesUsed);
                    // Z por tamano de la cara: mas estable que la profundidad del
                    // Kinect v1 en rango cercano y que solvePnP con focal fija.
                    double span = 0;

                    if (pose.LastPoints != null && pose.LastPoints.Length >= 68)
                    {
                        double minPx = double.MaxValue;
                        double maxPx = double.MinValue;

                        foreach (var point in pose.LastPoints)
                        {
                            if (point.X < minPx) minPx = point.X;
                            if (point.X > maxPx) maxPx = point.X;
                        }

                        span = maxPx - minPx;
                    }

                    // Z por tamano de cara. La constante es empirica: se ajusto
                    // contra la profundidad del sensor (K = profundidad * span / 13),
                    // que dio 575,6 de mediana (el 533 nominal dejaba la Z un 7 %
                    // corta). Solo se usa cuando no hay profundidad fiable.
                    double zFace = span > 20 ? FaceFocalPx * FaceWidthCm / span : pz;
                    double depthCm = depthMm / 10.0;

                    // La profundidad es mucho mas estable (sd 0,14 cm frente a
                    // 1,31 cm del tamano de cara), asi que manda ella sola.
                    bool depthOk = depthSkewMs < 80 && samplesUsed > 100 && mad < 40 && depthCm > 40 && depthCm < 200;
                    _lastDepthSamples = samplesUsed;
                    _lastDepthMad = mad;
                    double zcm = depthOk ? depthCm : zFace;
                    double centerX = pose.HasMeshCenter ? pose.LastMeshCenterX : pose.LastCenterX;
                    double centerY = pose.HasMeshCenter ? pose.LastMeshCenterY : pose.LastCenterY;
                    double xcm = (centerX - 320.0) * zcm / _focalPx;
                    double ycm = (centerY - 240.0) * zcm / _focalPx;

                    // Autocalibracion de focal: con la profundidad real y la distancia
                    // entre las esquinas externas de los ojos en la malla (36-45) se
                    // estima f = z * px / distancia_real (8,9 cm de media adulta). Se
                    // usa la mediana de 300 frames centrados y de frente; se guarda.
                    if (_autoFocal && depthOk && pose.LastPoints != null && pose.LastPoints.Length >= 68
                        && pose.LastQuality > 0.45 && Math.Abs(yaw) < 20 && Math.Abs(pitch) < 20
                        && Math.Abs(xcm) < 40 && Math.Abs(ycm) < 40)
                    {
                        double ex = pose.LastPoints[45].X - pose.LastPoints[36].X;
                        double ey = pose.LastPoints[45].Y - pose.LastPoints[36].Y;
                        double eyePx = Math.Sqrt(ex * ex + ey * ey);

                        if (eyePx > 20)
                        {
                            // La distancia entre ojos se acorta al girar: sin dividir por
                            // cos(yaw) la focal sale hasta un 6% baja con yaw de 20 grados.
                            double cosYaw = Math.Cos(yaw * Math.PI / 180.0);
                            if (cosYaw > 0.9)
                                _autoFocalSamples.Add(zcm * (eyePx / cosYaw) / _eyeDistanceCm);
                        }

                        if (_autoFocalSamples.Count >= 300)
                        {
                            double[] focals = _autoFocalSamples.ToArray();
                            Array.Sort(focals);
                            double focal = focals[focals.Length / 2];
                            _autoFocalSamples.Clear();
                            _autoFocalBatches++;

                            // Dispersión entre muestras del lote (p16..p84 / 2, ~1 sigma):
                            // se publica como incertidumbre; no se usa para el valor.
                            double p16 = focals[(int)((focals.Length - 1) * 0.1587)];
                            double p84 = focals[(int)((focals.Length - 1) * 0.8413)];
                            _focalSpreadPx = (p84 - p16) / 2.0;

                            if (focal < 300) focal = 300;
                            if (focal > 900) focal = 900;

                            // Suavizar la actualizacion (max +-5% por lote) para que la
                            // escala X/Y no de saltos entre lotes.
                            double maxStep = _focalPx * 0.05;
                            if (focal > _focalPx + maxStep) focal = _focalPx + maxStep;
                            if (focal < _focalPx - maxStep) focal = _focalPx - maxStep;

                            bool changed = Math.Abs(focal - _focalPx) > 0.2;

                            if (changed)
                            {
                                _focalPx = focal;
                                pose.SetFocal(_focalPx);

                                try
                                {
                                    string focalFile = AutoFocalPath();
                                    if (focalFile != null)
                                        File.WriteAllText(focalFile,
                                            _focalPx.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "\n"
                                            + _focalSpreadPx.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
                                }
                                catch
                                {
                                }
                            }

                            Console.WriteLine("Focal auto: lote " + _autoFocalBatches
                                + " -> focal " + _focalPx.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
                                + " px (dispersion +-" + _focalSpreadPx.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
                                + " px)" + (changed ? " (actualizada)" : ""));
                        }
                    }

                    if (_depthDump != null)
                    {
                        _depthDump.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "{0:F0};{1:F1};{2:F1};{3:F1};{4:F0};{5}",
                            DateTime.UtcNow.Ticks / 10000.0, span, zFace, depthCm, mad, samplesUsed));
                    }

                    // PnP ponderado (experimental, --pnp=weighted): sustituye solo
                    // pitch/roll si su error no es peor que el del gate. El yaw sigue
                    // siendo el 2D.
                    if (_useWeightedPnp && pose.LastAltError > 0.0 && pose.LastAltError < 9.0)
                    {
                        pitch = pose.LastAltPitchDeg;
                        roll = pose.LastAltRollDeg;
                    }

                    // Compensar la inclinacion real del motor del Kinect.
                    CompensateTilt(_freenectAngle, ref yaw, ref pitch, ref roll, ref xcm, ref ycm, ref zcm);

                    // Poses imposibles (PnP inestable): se descartan ANTES de
                    // filtrar, para que un frame malo no contamine el suavizado.
                    if (Math.Abs(yaw) > 85 || Math.Abs(pitch) > 60 || Math.Abs(roll) > 60)
                    {
                        detected = false;
                        rejRange++;
                    }

                    // Rechazo de picos: a 165 fps una cabeza no salta 12 grados
                    // entre dos frames. Si el salto es mayor se descarta el frame,
                    // salvo que se repita 4 veces seguidas (entonces es movimiento
                    // de verdad y hay que aceptarlo).
                    if (detected && lastPoseAt != DateTime.MinValue)
                    {
                        bool bigJump = Math.Abs(yaw - lastYaw) > 12 ||
                                       Math.Abs(pitch - lastPitch) > 12 ||
                                       Math.Abs(roll - lastRoll) > 15 ||
                                       Math.Abs(xcm - lastX) > 8 ||
                                       Math.Abs(ycm - lastY) > 8 ||
                                       Math.Abs(zcm - lastZ) > 25;

                        if (bigJump)
                        {
                            spikes++;

                            if (spikes < 4)
                            {
                                detected = false;
                                rejSpike++;
                            }
                            else
                            {
                                spikes = 0;
                            }
                        }
                        else
                        {
                            spikes = 0;
                        }
                    }

                    if (zcm < 30) zcm = 30;
                    if (zcm > 250) zcm = 250;
                    _lastDistanceCm = zcm;

                    // Entradas crudas al filtro (grados): yaw 2D y pitch/roll PnP.
                    double rawYaw = yaw, rawPitch = pitch, rawRoll = roll;
                    double eulerYaw = yaw, eulerPitch = pitch, eulerRoll = roll;
                    double quatYaw = yaw, quatPitch = pitch, quatRoll = roll;

                    // Suavizado de angulos: One Euro en Euler y filtro en
                    // cuaterniones en paralelo (para comparar); posicion por EMA.
                    var swFilter = System.Diagnostics.Stopwatch.StartNew();
                    const double alpha = 0.35;

                    {
                        DateTime nowRot = DateTime.UtcNow;
                        double dtRot = _oeReady ? (nowRot - _oeLast).TotalSeconds : 0.0067;
                        if (dtRot < 0.001) dtRot = 0.001;
                        if (dtRot > 0.2) dtRot = 0.2;

                        if (!_oeReady)
                        {
                            _oeYawP = rawYaw; _oePitchP = rawPitch; _oeRollP = rawRoll;
                            _oeReady = true;
                            _oeLast = nowRot;
                        }
                        else
                        {
                            eulerYaw = OneEuro(rawYaw, ref _oeYawP, ref _oeYawD, dtRot, 0.5, 0.06, 1.0);
                            eulerPitch = OneEuro(rawPitch, ref _oePitchP, ref _oePitchD, dtRot, 0.5, 0.06, 1.0);
                            eulerRoll = OneEuro(rawRoll, ref _oeRollP, ref _oeRollD, dtRot, 0.5, 0.06, 1.0);
                            _oeLast = nowRot;
                        }

                        _rotFilter.Update(rawYaw, rawPitch, rawRoll, dtRot, 0.5, 0.012, 1.0,
                            out quatYaw, out quatPitch, out quatRoll);

                        if (_quatRotFilter)
                        {
                            yaw = quatYaw; pitch = quatPitch; roll = quatRoll;
                        }
                        else
                        {
                            yaw = eulerYaw; pitch = eulerPitch; roll = eulerRoll;
                        }
                    }

                    xcm = lastX + (xcm - lastX) * alpha;
                    ycm = lastY + (ycm - lastY) * alpha;
                    AddStat(_statFilterMs, swFilter.Elapsed.TotalMilliseconds);

                    if (_rawLog != null)
                    {
                        // 18 columnas: crudo (6) + PnP/alternativo (6) + salida del
                        // filtro Euler (3) + salida del filtro de cuaterniones (3).
                        _rawLog.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "{0:F1};{1:F3};{2:F3};{3:F3};{4:F2};{5:F0};{6:F2};{7:F2};{8:F2};{9:F2};{10:F2};{11:F2};{12:F3};{13:F3};{14:F3};{15:F3};{16:F3};{17:F3}",
                            DateTime.UtcNow.Ticks / 10000.0, rawYaw, rawPitch, rawRoll, pose.LastQuality, pose.LastFaceWidth,
                            pose.LastPnpYawDeg, pose.LastAltYawDeg, pose.LastAltPitchDeg, pose.LastAltRollDeg,
                            pose.LastReprojectionError, pose.LastAltError,
                            eulerYaw, eulerPitch, eulerRoll, quatYaw, quatPitch, quatRoll));
                    }

                    // Se guardan los valores YA filtrados, no los crudos.
                    lastYaw = yaw;
                    lastPitch = pitch;
                    lastRoll = roll;
                    lastX = xcm;
                    lastY = ycm;
                    lastZ = zcm;
                    lastFaceCx = pose.LastCenterX;
                    lastFaceCy = pose.LastCenterY;
                    _spatialHint.Update(lastFaceCx, lastFaceCy);
                    pose.HintX = _spatialHint.HintX;
                    pose.HintY = _spatialHint.HintY;

                    _previewInfo = string.Format("modo {0}  prof {1} mm  calidad {2}  mad {3:F0}",
                        isIr ? "IR" : "RGB", depthMm, quality, mad);

                    double qualityNow = pose.LastQuality;

                    if (pose.LastFaceRect.Width > 0)
                        qualityNow *= Clamp((pose.LastFaceRect.Width - 30) / 60.0, 0.3, 1.0);

                    // Confianza por eje: el yaw 2D aguanta mejor los giros que el
                    // pitch/roll de PnP, y el roll es el mas debil. UNIDADES: "yaw"
                    // ya esta en GRADOS (TryEstimateYuNet y el PnP emiten grados),
                    // asi que NO se vuelve a multiplicar por 180/pi; ese bug hacia
                    // que qPitch/qRoll cayeran a su suelo con |yaw| > ~1,3 grados.
                    double qYawNow = qualityNow;
                    double qPitchNow = qualityNow * AxisConfidence.PitchFactor(yaw);
                    double qRollNow = qualityNow * AxisConfidence.RollFactor(yaw);

                    lastQuality = qualityNow;
                    lastQYaw = qYawNow;
                    lastQPitch = qPitchNow;
                    lastQRoll = qRollNow;

                    if (detected)
                        SendPoseAt(xcm, ycm, zcm, yaw, pitch, roll, true, qualityNow, qYawNow, qPitchNow, qRollNow);
                }
                else if (lastPoseAt != DateTime.MinValue &&
                         (DateTime.UtcNow - lastPoseAt).TotalMilliseconds < 600)
                {
                    double madHold; int samplesHold;
                    int depthMm = CentralDepthMm(depth, pose.LastFaceRect, out madHold, out samplesHold);
                    double zcm = depthMm > 400 ? depthMm / 10.0 : lastZ;

                    SendPoseAt(lastX, lastY, zcm, lastYaw, lastPitch, lastRoll, true, lastQuality, lastQYaw, lastQPitch, lastQRoll);
                }

                // La vista de camara se compone en CADA frame nuevo (haya cara o
                // no): si no hay deteccion se manda la imagen sin malla, en vez
                // de congelar la ultima con la malla vieja.
                if (PreviewWanted())
                {
                    // ComposePreview trabaja con 640x480; el IR llega a 640x488.
                    System.Buffer.BlockCopy(gray, 0, previewGray, 0, 640 * 480);
                    ComposePreview(previewGray, isIr ? null : bgra, pose, yaw, pitch, roll, detected);
                }

                if ((DateTime.UtcNow - lastReport).TotalSeconds >= 1)
                {
                    MaybeRotateLog();
                    string prof = _lastDepthSamples > 100 && _lastDepthMad < 40 ? "ok" : "inestable";
                    _lastFpsText = poses.ToString();
                    _lastProfText = prof;

                    string telemetry = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "fps={0};poses={1};acc={2};noface={3};err={4};gate={5};range={6};spike={7};det50={8:F2};det95={9:F2};lbf50={10:F2};lbf95={11:F2};pnp50={12:F2};pnp95={13:F3};filt50={14:F3};filt95={15:F3};age50={16:F2};age95={17:F2};mode={18};dist={19:F0};focal={20:F0};focalerr={21:F1};roi={22:F0};est={23};dval={24:F2};br={25:F0};ibr={26:F0};g={27};m={28};r={29};gr={30};df={31};nl={32}",
                        frames, poses, poses, rejNoFace, rejErr, rejGate, rejRange, rejSpike,
                        Percentile(_statDetectMs, 0.5), Percentile(_statDetectMs, 0.95),
                        Percentile(_statLbfMs, 0.5), Percentile(_statLbfMs, 0.95),
                        Percentile(_statPnpMs, 0.5), Percentile(_statPnpMs, 0.95),
                        Percentile(_statFilterMs, 0.5), Percentile(_statFilterMs, 0.95),
                        Percentile(_statAgeMs, 0.5), Percentile(_statAgeMs, 0.95),
                        isIr ? "IR" : "RGB", _lastDistanceCm, _focalPx, _focalSpreadPx,
                        pose.Roi != null && (pose.Roi.RoiFrames + pose.Roi.GlobalFrames) > 0
                            ? 100.0 * pose.Roi.RoiFrames / (pose.Roi.RoiFrames + pose.Roi.GlobalFrames)
                            : 0.0,
                        pose.Roi == null ? "-" : RoiStateChar(pose.Roi.State),
                        lastDepthValid,
                        _lastBrightness,
                        _lastIrBrightness,
                        pose.Roi != null ? pose.Roi.GlobalFrames : 0L,
                        pose.Roi != null ? pose.Roi.Misses : 0L,
                        pose.Roi != null ? pose.Roi.Reacquires : 0L,
                        pose.Roi != null ? pose.Roi.LastGlobalReason : "-",
                        _freenect as FreenectHost != null
                            ? (_freenect as FreenectHost).VideoDroppedFrames + (_freenect as FreenectHost).DepthDroppedFrames
                            : 0L,
                        _freenect as FreenectHost != null ? (_freenect as FreenectHost).VideoNativeLagMs : 0L);

                    Console.WriteLine(string.Format("freenect frames={0} poses={1} modo={2} err={3:F1} prof={4} | {5}",
                        frames, poses, isIr ? "IR" : "RGB", lastErr, prof, telemetry));

                    try
                    {
                        byte[] tb = System.Text.Encoding.UTF8.GetBytes(telemetry);
                        TelemetrySender.Send(tb, tb.Length, TelemetryTarget);
                    }
                    catch
                    {
                    }

                    frames = 0;
                    poses = 0;
                    rejNoFace = 0; rejErr = 0; rejGate = 0; rejRange = 0; rejSpike = 0;
                    lastReport = DateTime.UtcNow;
                }
            }

            // Cierre limpio: sin esto el sensor se queda abierto y hay que
            // desenchufarlo para que el siguiente proceso lo vea.
            try
            {
                freenect.Dispose();
            }
            catch
            {
            }

            if (_recorder != null)
            {
                try { _recorder.Dispose(); } catch { }
                _recorder = null;
            }

            if (_rawLog != null)
            {
                try { _rawLog.Dispose(); } catch { }
                _rawLog = null;
            }

            if (_landmarkLog != null)
            {
                try { _landmarkLog.Dispose(); } catch { }
                _landmarkLog = null;
            }

            if (_markerLog != null)
            {
                try { _markerLog.Dispose(); } catch { }
                _markerLog = null;
            }

            Console.WriteLine("Freenect: cerrado.");
            return 0;
        }

        private static int CentralDepthMm(short[] depth, OpenCvSharp.Rect face, out double mad, out int samplesUsed)
        {
            double validity;
            return CentralDepthMm(depth, face, out mad, out samplesUsed, out validity);
        }

        private static int CentralDepthMm(short[] depth, OpenCvSharp.Rect face,
            out double mad, out int samplesUsed, out double validity)
        {
            validity = 0;

            mad = 999;
            samplesUsed = 0;

            if (depth == null || depth.Length < 320 * 240)
                return 0;

            // Se pide 640x480 (FreenectHost.Open); la rama de 320x240 es
            // defensiva por si el modo cambiasse en una version futura.
            int dw = depth.Length >= 640 * 480 ? 640 : 320;
            int dh = depth.Length >= 640 * 480 ? 480 : 240;
            double scale = dw / 640.0;

            int cx = face.Width > 0 ? face.X + face.Width / 2 : 320;
            int cy = face.Height > 0 ? face.Y + face.Height / 2 : 240;
            int halfW = face.Width > 0 ? Math.Max(14, face.Width / 4) : 40;
            int halfH = face.Height > 0 ? Math.Max(14, face.Height / 4) : 40;

            int dx = (int)((320 + (cx - 320) * 1.07) * scale);
            int dy = (int)((240 + (cy - 240) * 1.07) * scale);
            int hw = (int)(halfW * scale);
            int hh = (int)(halfH * scale);

            // Estadistica robusta y razon de validez viven en DepthStats
            // (capa testeable de la FASE 3; FASE 2 audito la region central).
            return DepthStats.MedianRegion(depth, dw, dh, dx, dy, hw, hh,
                out mad, out samplesUsed, out validity);
        }

        private static string DepthQuality(double mad, int samples)
        {
            if (samples < 20)
                return "sin datos";

            if (mad < 30)
                return "alta";

            return mad < 90 ? "media" : "baja";
        }

        /// <summary>Estado del rastreador ROI como caracter para la telemetria.</summary>
        private static string RoiStateChar(RoiState s)
        {
            switch (s)
            {
                case RoiState.Tracking: return "T";
                case RoiState.Acquiring: return "A";
                case RoiState.Uncertain: return "U";
                case RoiState.Lost: return "L";
                default: return "S";
            }
        }
        /// <summary>
        /// Pasa la pose de la camara a la referencia de la pantalla cuando el
        /// motor esta inclinado t grados (positivo = camara hacia arriba):
        /// R_mundo = Rx(t) * R_camara y p_mundo = Rx(t) * p_camara.
        /// </summary>
        private static void CompensateTilt(double tiltDeg, ref double yaw, ref double pitch, ref double roll, ref double x, ref double y, ref double z)
        {
            // Los angulos del host estan en GRADOS (el CompensateTilt antiguo los
            // trataba como radianes) y la convencion es R = Rz(roll)*Ry(yaw)*Rx(pitch).
            RotationMath.CompensateTiltDeg(tiltDeg, ref yaw, ref pitch, ref roll);
            RotationMath.RotateTiltPositionDeg(tiltDeg, ref x, ref y, ref z);
        }

        private static void SendPoseAt(double x, double y, double z, double yaw, double pitch, double roll)
        {
            SendPoseAt(x, y, z, yaw, pitch, roll, false);
        }

        private static void SendPoseAt(double x, double y, double z, double yaw, double pitch, double roll, bool absoluteRotation)
        {
            SendPoseAt(x, y, z, yaw, pitch, roll, absoluteRotation, 1.0, 1.0, 1.0, 1.0);
        }

        private static void SendPoseAt(double x, double y, double z, double yaw, double pitch, double roll, bool absoluteRotation, double quality)
        {
            SendPoseAt(x, y, z, yaw, pitch, roll, absoluteRotation, quality, quality, quality, quality);
        }

        /// <summary>
        /// Envia la pose por UDP al juego. UNIDADES: x/y/z en centimetros;
        /// yaw/pitch/roll en GRADOS (toda la cadena del host trabaja en grados:
        /// TryEstimateYuNet, PnP, filtros, CompensateTilt y NPClient). Las
        /// confianzas qYaw/qPitch/qRoll son factores 0-1 sin unidades.
        /// </summary>
        private static void SendPoseAt(double x, double y, double z, double yaw, double pitch, double roll, bool absoluteRotation,
            double quality, double qYaw, double qPitch, double qRoll)
        {
            // Primera pose = cero de rotacion (para que el juego arranque centrado).
            if (!_hasRotationBase)
            {
                _baseYaw = yaw;
                _basePitch = pitch;
                _baseRoll = roll;
                _hasRotationBase = true;
            }

            double outYaw = Normalize(yaw - _baseYaw);
            double outPitch = Normalize(pitch - _basePitch);
            double outRoll = Normalize(roll - _baseRoll);

            // La rotacion del hueso ya viene relativa; la de cara/RGB es
            // absoluta y hay que restarle la referencia.
            if (!absoluteRotation)
            {
                outYaw = yaw;
                outPitch = pitch;
                outRoll = roll;
            }

            // 56 bytes: los 6 doubles de siempre + el instante de captura en ms
            // (ticks UTC / 10000), para poder medir la latencia de punta a punta.
            // 96 bytes: 6 doubles (pose) + instante de captura (ms) + numero de
            // secuencia + calidad 0..1 + calidad por eje (yaw, pitch, roll).
            var data = new byte[96];
            _poseSeq++;
            var values = new double[]
            {
                x, y, z, outYaw, outPitch, outRoll,
                _captureTicks > 0 ? _captureTicks / 10000.0 : 0.0,
                _poseSeq,
                Clamp(quality, 0.0, 1.0),
                Clamp(qYaw, 0.0, 1.0),
                Clamp(qPitch, 0.0, 1.0),
                Clamp(qRoll, 0.0, 1.0)
            };

            for (var i = 0; i < values.Length; i++)
            {
                byte[] bytes = BitConverter.GetBytes(values[i]);

                if (!BitConverter.IsLittleEndian)
                    Array.Reverse(bytes);

                Buffer.BlockCopy(bytes, 0, data, i * 8, 8);
            }

            try
            {
                Sender.Send(data, data.Length, Target);
                _poses++;
                _lastPose = DateTime.UtcNow;

                if (_captureTicks > 0)
                    AddStat(_statAgeMs, (DateTime.UtcNow.Ticks - _captureTicks) / 10000.0);

                if (_verbose && (_poses % 30) == 0)
                {
                    Console.WriteLine(string.Format(
                        "pose X={0,6:F1} Y={1,6:F1} Z={2,6:F1} yaw={3,6:F1} pitch={4,6:F1} roll={5,6:F1}",
                        x, y, z, outYaw, outPitch, outRoll));
                }
            }
            catch (SocketException)
            {
            }
        }

        private static double Normalize(double angle)
        {
            while (angle > 180) angle -= 360;
            while (angle < -180) angle += 360;
            return angle;
        }

        private static double Clamp(double value, double min, double max)
        {
            return value < min ? min : (value > max ? max : value);
        }
    }
}
