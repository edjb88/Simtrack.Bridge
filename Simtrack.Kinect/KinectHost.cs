using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using Microsoft.Kinect;
using Microsoft.Kinect.Toolkit.FaceTracking;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Puente Kinect v1 -> Simtrack Bridge.
    ///
    /// Posicion: esqueleto (cm). Rotacion: Face Tracking SDK (yaw/pitch/roll),
    /// con el hueso de la cabeza como respaldo.
    /// Envia 48 bytes (6 double) por UDP 4246: X, Y, Z, Yaw, Pitch, Roll.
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

        private static KinectSensor _sensor;
        private static FaceTracker _faceTracker;

        private static readonly ColorImageFormat ColorFormat = ColorImageFormat.RgbResolution640x480Fps30;
        private static readonly DepthImageFormat DepthFormat = DepthImageFormat.Resolution640x480Fps30;

        private static byte[] _colorPixels;
        private static short[] _depthPixels;
        private static bool _haveColor;
        private static bool _haveDepth;

        private static Skeleton _skeleton;
        private static readonly object Gate = new object();

        private static long _frames;
        private static long _poses;
        private static long _faceFrames;
        private static long _faceFailures;
        private static long _positionOnly;
        private static long _roiNull;
        private static long _faceTries;
        private static RgbHeadPose _rgb;
        private static long _rgbFrames;
        private static DateTime _lastRgbTry = DateTime.MinValue;
        private static DateTime _lastRgbOk = DateTime.MinValue;
        private static double _lastRgbYaw;
        private static double _lastRgbPitch;
        private static double _lastRgbRoll;
        private static DateTime _lastReport = DateTime.UtcNow;
        private static DateTime _lastPose = DateTime.MinValue;
        private static DateTime _lastFaceOk = DateTime.MinValue;

        private static bool _verbose = true;

        /// <summary>Lo pone el hilo de control (orden "quit") para salir limpio.</summary>
        private static volatile bool _quitRequested;

        /// <summary>Volcado de z por tamano de cara vs profundidad (calibracion).</summary>
        private static System.IO.StreamWriter _depthDump;

        /// <summary>Ticks UTC del frame que se esta procesando (para medir latencia).</summary>
        private static long _captureTicks;
        private static string _lastFpsText = "";
        private static string _lastProfText = "";
        private static long _poseSeq;
        private static int _lastDepthSamples;
        private static double _lastDepthMad;
        private static bool _faceEnabled = true;
        private static bool _snapshotDone;
        private static string _snapshotPath;
        private static int? _setAngle;
        private static string _depthPath;
        private static bool _depthDone;
        private static long _depthFrames;
        private static string _mode = "seated";
        private static string _logPath;
        private static string _rawLogPath;
        private static System.IO.StreamWriter _rawLog;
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
        private static bool _irMode;
        private static NativeIr _ir;
        private static System.Net.Sockets.UdpClient _control;
        private static string _irSnapshotPath;
        private static bool _previewEnabled;
        private static bool _colorDebugOnce = true;
        private static bool _forceColor;
        private static bool _freenectMode;
        private static bool _forceIrVideo;
        private static string _previewInfo = string.Empty;
        private static FreenectHost _freenect;
        private static string _previewSnapshotPath;
        private static System.Net.Sockets.TcpListener _previewListener;
        private static byte[] _previewJpeg;
        private static long _previewJpegVersion;
        private static readonly object _previewLock = new object();
        private static int _previewClients;
        private static readonly System.Threading.AutoResetEvent _previewSignal = new System.Threading.AutoResetEvent(false);
        private static bool _motorCalibrate;
        private static int _motorScore;
        private static bool _motorCollect;

        private static double _baseYaw;
        private static double _basePitch;
        private static double _baseRoll;
        private static bool _hasRotationBase;
        private static double _baseRotationYaw;
        private static double _baseRotationPitch;
        private static double _baseRotationRoll;
        private static bool _hasBoneBase;
        private static DateTime _lastRoiLog = DateTime.MinValue;
        private static DateTime _lastSkeletonAt = DateTime.MinValue;
        private static double[] _baseBoneMatrix;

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

                    if (arg == "--ir")
                        _irMode = true;

                    if (arg == "--freenect")
                        _freenectMode = true;

                    if (arg == "--depth")
                        FreenectHost.DepthEnabled = true;

                    if (arg == "--no-depth")
                        FreenectHost.DepthEnabled = false;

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

                    if (arg.StartsWith("--ir-snapshot="))
                        _irSnapshotPath = arg.Substring("--ir-snapshot=".Length);

                    if (arg == "--preview")
                        _previewEnabled = true;

                    if (arg.StartsWith("--preview-snapshot="))
                        _previewSnapshotPath = arg.Substring("--preview-snapshot=".Length);

                    if (arg == "--motor-calibrate")
                        _motorCalibrate = true;

                    if (arg == "--no-face")
                        _faceEnabled = false;

                    if (arg.StartsWith("--snapshot="))
                        _snapshotPath = arg.Substring("--snapshot=".Length);

                    if (arg.StartsWith("--depth="))
                        _depthPath = arg.Substring("--depth=".Length);

                    if (arg.StartsWith("--dump-frame="))
                        _frameDumpPath = arg.Substring("--dump-frame=".Length);

                    if (arg.StartsWith("--log="))
                        _logPath = arg.Substring("--log=".Length);

                    if (arg.StartsWith("--rawlog="))
                        _rawLogPath = arg.Substring("--rawlog=".Length);

                    if (arg.StartsWith("--mode="))
                        _mode = arg.Substring("--mode=".Length);

                    if (arg.StartsWith("--focal="))
                    {
                        double f;
                        if (double.TryParse(arg.Substring("--focal=".Length), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f) && f > 200 && f < 2000)
                            _focalPx = f;
                    }

                    if (arg.StartsWith("--set-angle="))
                        _setAngle = int.Parse(arg.Substring("--set-angle=".Length));
                }
            }

            if (_logPath != null)
            {
                try
                {
                    var logStream = new FileStream(_logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                    var writer = new StreamWriter(logStream, System.Text.Encoding.UTF8);
                    writer.AutoFlush = true;
                    Console.SetOut(writer);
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

            Console.WriteLine("Simtrack Kinect host v0.4 (SDK 1.8 + Face Tracking + IR nativo)");

            if (_freenectMode)
                return RunFreenect();

            if (_irMode)
                return RunIr();

            var sensors = KinectSensor.KinectSensors;

            if (sensors == null || sensors.Count == 0)
            {
                Console.WriteLine("No hay ningun sensor Kinect conectado.");
                return 1;
            }

            _sensor = sensors[0];
            Console.WriteLine("Sensor: " + _sensor.UniqueKinectId);
            Console.WriteLine("Estado inicial: " + _sensor.Status);

            if (_setAngle.HasValue)
                return SetElevation(_setAngle.Value);

            if (_motorCalibrate)
                return MotorCalibrate();

            _sensor.SkeletonStream.TrackingMode = _mode == "standing"
                ? SkeletonTrackingMode.Default
                : SkeletonTrackingMode.Seated;

            _sensor.SkeletonStream.Enable(new TransformSmoothParameters
            {
                Smoothing = 0.5f,
                Correction = 0.5f,
                Prediction = 0.5f,
                JitterRadius = 0.05f,
                MaxDeviationRadius = 0.04f
            });

            Console.WriteLine("TrackingMode=" + _sensor.SkeletonStream.TrackingMode);

            StartControlServer();

            _sensor.SkeletonFrameReady += OnSkeletonFrame;

            if (_faceEnabled)
            {
                _sensor.ColorStream.Enable(ColorFormat);
                _sensor.DepthStream.Enable(DepthFormat);

                _sensor.ColorFrameReady += OnColorFrame;
                _sensor.DepthFrameReady += OnDepthFrame;


                string cascade = System.IO.Path.Combine(AppContext.BaseDirectory, "haarcascade_frontalface_default.xml");
                string facemark = System.IO.Path.Combine(AppContext.BaseDirectory, "lbfmodel.yaml");

                if (System.IO.File.Exists(cascade) && System.IO.File.Exists(facemark))
                {
                    try
                    {
                        _rgb = new RgbHeadPose(cascade, facemark, 640, 480);
            _rgb.SetFocal(_focalPx);
                        Console.WriteLine("Head pose RGB: activado (Haar + LBF).");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("Head pose RGB no disponible: " + ex.Message);
                    }
                }
                else
                {
                    Console.WriteLine("Head pose RGB: faltan haarcascade_frontalface_default.xml o lbfmodel.yaml");
                }
            }

            if (_snapshotPath != null && !_faceEnabled)
            {
                _sensor.ColorStream.Enable(ColorFormat);
                _sensor.ColorFrameReady += OnColorFrame;
            }

            if (_depthPath != null && !_faceEnabled)
            {
                _sensor.DepthStream.Enable(DepthFormat);
                _sensor.DepthFrameReady += OnDepthFrame;
            }

            _sensor.Start();
            Console.WriteLine("Kinect iniciado. Enviando pose a 127.0.0.1:" + PosePort + ". Ctrl+C para salir.");

            if (_faceEnabled)
            {
                try
                {
                    ColorCameraSettings camera = _sensor.ColorStream.CameraSettings;

                    Console.WriteLine(string.Format(
                        "Camara: ganancia {0:F1}-{1:F1}, exposicion {2:F0}-{3:F0}",
                        camera.MinGain,
                        camera.MaxGain,
                        camera.MinExposureTime,
                        camera.MaxExposureTime));

                    camera.AutoExposure = false;
                    camera.ExposureTime = camera.MaxExposureTime;
                    camera.Gain = camera.MaxGain;
                    camera.Brightness = camera.MaxBrightness;
                    camera.Contrast = camera.MaxContrast;
                    camera.Gamma = camera.MaxGamma;

                    Console.WriteLine("Camara en manual: ganancia y exposicion al maximo (penumbra).");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("No se pudo ajustar la camara: " + ex.Message);
                }
            }

            if (_faceEnabled)
            {
                try
                {
                    System.Threading.Thread.Sleep(500);
                    _faceTracker = new FaceTracker(_sensor);
                    Console.WriteLine("Face Tracking: activado.");
                }
                catch (Exception ex)
                {
                    _faceTracker = null;
                    Console.WriteLine("Face Tracking no disponible: " + ex.Message);
                }
            }

            while (true)
            {
                System.Threading.Thread.Sleep(1000);
                Report();
            }
        }

        /// <summary>
        /// Modo infrarrojos: usa la API nativa (Kinect10.dll) para leer el flujo
        /// IR y calcula la pose con Haar + LBF. Funciona a oscuras.
        /// </summary>
        private static int RunIr()
        {
            string bin = AppContext.BaseDirectory;
            string cascade = System.IO.Path.Combine(bin, "haarcascade_frontalface_default.xml");
            string facemark = System.IO.Path.Combine(bin, "lbfmodel.yaml");

            if (!System.IO.File.Exists(cascade) || !System.IO.File.Exists(facemark))
            {
                Console.WriteLine("Faltan los modelos Haar/LBF junto al ejecutable.");
                return 4;
            }

            var rgb = new RgbHeadPose(cascade, facemark, 640, 480);
            rgb.SetFocal(_focalPx);
            var ir = new NativeIr();
            bool colorMode = false;

            try
            {
                // El modo color sigue en pruebas: solo se usa con --color.
                if (!_forceColor)
                    throw new InvalidOperationException("color desactivado; se usa IR");

                ir.Open(true);

                byte[] probe = ir.GetColorFrame(1500);

                if (probe != null)
                {
                    long sum = 0;

                    for (var i = 0; i + 3 < probe.Length; i += 4)
                        sum += probe[i] + probe[i + 1] + probe[i + 2];

                    double mean = sum / (double)(640 * 480 * 3);
                    colorMode = mean > 18;
                    Console.WriteLine("Camara: brillo RGB " + mean.ToString("F0") + " -> " + (colorMode ? "COLOR" : "IR"));
                }

                if (!colorMode)
                {
                    ir.Close();
                    ir.Open(false);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Camara color no disponible: " + ex.Message);

                try
                {
                    ir = new NativeIr();
                    ir.Open(false);
                    colorMode = false;
                }
                catch (Exception ex2)
                {
                    Console.WriteLine("IR nativo no disponible: " + ex2.Message);
                    return 5;
                }
            }

            Console.WriteLine("IR nativo abierto (640x480). Enviando pose a 127.0.0.1:" + PosePort + ".");

            _ir = ir;
            StartControlServer();

            if (_previewEnabled || _previewSnapshotPath != null)
                StartPreviewServer();

            var gray = new byte[640 * 480];
            var raw = new byte[640 * 480 * 2];
            var depthRaw = new byte[640 * 480 * 2];
            var colorRaw = new byte[640 * 480 * 4];
            var depthMean = new float[640 * 480];
            var depthVar = new float[640 * 480];
            var depthValid = new byte[640 * 480];
            var depthInit = false;
            var lastReport = DateTime.UtcNow;
            long frames = 0;
            long poses = 0;

            // Ventana de trabajo: solo se analiza el recorte alrededor de la
            // cabeza (4 veces menos pixeles que el fotograma completo).
            var roiX = 0;
            var roiY = 0;
            var roiW = 400;
            var roiH = 300;
            var lastDetectedAt = DateTime.MinValue;
            var lastFaceCx = 320.0;
            var lastFaceCy = 240.0;
            var lastFaceWidth = 140.0;
            var lastGoodX = 0.0;
            var lastGoodY = 0.0;
            var lastGoodAt = DateTime.MinValue;
            var lastPoseAt = DateTime.MinValue;
            var lastPoseX = 0.0;
            var lastPoseY = 0.0;
            var lastPoseZ = 0.0;
            var lastPoseYaw = 0.0;
            var lastPosePitch = 0.0;
            var lastPoseRoll = 0.0;
            var lastGoodX_hold = 320.0;
            var lastGoodY_hold = 240.0;

            while (!_quitRequested)
            {
                byte[] frame = ir.GetFrame(100);

                if (frame == null)
                    continue;

                frames++;

                if (colorMode)
                {
                    // Camara RGB: BGRA -> gris para detectar la cara.
                    using (var bgra = new OpenCvSharp.Mat(480, 640, OpenCvSharp.MatType.CV_8UC4))
                    using (var grayMat = new OpenCvSharp.Mat())
                    {
                        System.Runtime.InteropServices.Marshal.Copy(frame, 0, bgra.Data, frame.Length);
                        OpenCvSharp.Cv2.CvtColor(bgra, grayMat, OpenCvSharp.ColorConversionCodes.BGRA2GRAY);
                        System.Runtime.InteropServices.Marshal.Copy(grayMat.Data, gray, 0, gray.Length);
                    }
                }
                else
                {
                    Buffer.BlockCopy(frame, 0, raw, 0, Math.Min(frame.Length, raw.Length));
                }

                int min = int.MaxValue;
                int max = 0;

                for (var i = 0; i < gray.Length && !colorMode; i++)
                {
                    int value = raw[i * 2] | (raw[i * 2 + 1] << 8);

                    if (value < min) min = value;
                    if (value > max) max = value;
                }

                if (max > min)
                {
                    double scale = 255.0 / (max - min);

                    for (var i = 0; i < gray.Length; i++)
                    {
                        int value = raw[i * 2] | (raw[i * 2 + 1] << 8);
                        int normalized = (int)((value - min) * scale);

                        if (normalized < 0) normalized = 0;
                        if (normalized > 255) normalized = 255;

                        gray[i] = (byte)normalized;
                    }

                    if (_irSnapshotPath != null)
                    {
                        try
                        {
                            SaveGrayPng(gray, 640, 480, _irSnapshotPath);
                            Console.WriteLine("IR: guardado " + _irSnapshotPath);
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("IR: no se pudo guardar el snapshot: " + ex.Message);
                        }

                        _irSnapshotPath = null;
                    }

                    double px = 0, py = 0, pz = 0, yaw = 0, pitch = 0, roll = 0;
                    bool detected = false;

                    // La profundidad localiza la cabeza con cualquier luz.
                    int headX = 0, headY = 0, headW = 0, headH = 0, headMm = 0;
                    bool depthOk = false;

                    if (ir.HasDepth)
                    {
                        byte[] depthFrame = ir.GetDepthFrame(0);

                        if (depthFrame != null)
                            Buffer.BlockCopy(depthFrame, 0, depthRaw, 0, Math.Min(depthFrame.Length, depthRaw.Length));

                        UpdateDepthNoise(depthRaw, depthMean, depthVar, depthValid, ref depthInit);
                        depthOk = FindHeadBox(depthRaw, depthValid, out headX, out headY, out headW, out headH, out headMm);
                    }

                    try
                    {
                        if (depthOk)
                        {
                            detected = rgb.TryEstimateGrayRoi(gray, headX, headY, headW, headH,
                                out px, out py, out pz, out yaw, out pitch, out roll);

                            if (!detected)
                            {
                                // Segundo intento con la ventana un poco mas grande.
                                int marginX = Math.Max(0, headX - headW / 4);
                                int marginY = Math.Max(0, headY - headH / 4);
                                int marginW = Math.Min(640 - marginX, headW + headW / 2);
                                int marginH = Math.Min(480 - marginY, headH + headH / 2);

                                detected = rgb.TryEstimateGrayRoi(gray, marginX, marginY, marginW, marginH,
                                    out px, out py, out pz, out yaw, out pitch, out roll);
                            }
                        }

                        if (!detected)
                        {
                            bool tracking = (DateTime.UtcNow - lastDetectedAt).TotalMilliseconds < 400;

                            if (tracking)
                            {
                                detected = rgb.TryEstimateGrayRoi(gray, roiX, roiY, roiW, roiH,
                                    out px, out py, out pz, out yaw, out pitch, out roll);
                            }
                            else
                            {
                                detected = rgb.TryEstimateGray(gray,
                                    out px, out py, out pz, out yaw, out pitch, out roll);
                            }
                        }
                    }
                    catch (Exception)
                    {
                    }

                    if (detected)
                    {
                        lastDetectedAt = DateTime.UtcNow;
                        lastFaceCx = rgb.LastCenterX;
                        lastFaceCy = rgb.LastCenterY;
                        lastFaceWidth = rgb.LastFaceWidth;

                        int window = (int)Math.Max(240, Math.Min(400, lastFaceWidth * 2.2));
                        roiW = window;
                        roiH = (int)(window * 0.75);
                        roiX = (int)Math.Max(0, Math.Min(640 - roiW, lastFaceCx - roiW / 2.0));
                        roiY = (int)Math.Max(0, Math.Min(480 - roiH, lastFaceCy - roiH / 2.0));

                        poses++;

                        // Con profundidad, la distancia es real; sin ella se
                        // estima por el tamano de la cara (14 cm, focal 533).
                        double zcm = depthOk && headMm > 400 && headMm < 4000
                            ? headMm / 10.0
                            : 533.0 * 14.0 / Math.Max(20.0, lastFaceWidth);

                        double xcm = (lastFaceCx - 320.0) * zcm / 533.0;
                        double ycm = (lastFaceCy - 240.0) * zcm / 533.0;

                        if (detected)
                        SendPoseAt(xcm, ycm, zcm, yaw, pitch, roll, true);
                    }

                    // Vista en vivo tambien sin deteccion: se manda la imagen sin
                    // malla en vez de congelar la ultima con la malla vieja.
                    if (PreviewWanted())
                        ComposePreview(gray, colorMode ? frame : null, rgb, yaw, pitch, roll, detected);
                }

                if ((DateTime.UtcNow - lastReport).TotalSeconds >= 1)
                {
                    Console.WriteLine(string.Format("ir frames={0} poses={1}", frames, poses));
                    frames = 0;
                    poses = 0;
                    lastReport = DateTime.UtcNow;
                }
            }

            return 0;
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
                if (_sensor != null)
                {
                    _sensor.Stop();
                    _sensor.Dispose();
                    _sensor = null;
                }
            }
            catch
            {
            }

            try
            {
                if (_faceTracker != null)
                {
                    _faceTracker.Dispose();
                    _faceTracker = null;
                }
            }
            catch
            {
            }

            try
            {
                if (_ir != null)
                {
                    _ir.Close();
                    _ir = null;
                }
            }
            catch
            {
            }

            try
            {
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
            int current = 0;

            try
            {
                if (_ir != null)
                {
                    current = _ir.GetAngle();
                }
                else if (_sensor != null)
                {
                    current = _sensor.ElevationAngle;
                }
                else if (_freenect != null)
                {
                    current = (int)_freenect.GetTilt();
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
                if (_ir != null)
                    _ir.SetAngle(target);
                else if (_sensor != null)
                    _sensor.ElevationAngle = target;
                else if (_freenect != null)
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

            var pose = new RgbHeadPose(cascade, facemark, 640, 480);
            pose.SetFocal(_focalPx);

            if (System.IO.File.Exists(yunetModel))
                pose.EnableYuNet(yunetModel);

            var freenect = new FreenectHost();

            try
            {
                freenect.Open();
            }
            catch (Exception ex)
            {
                Console.WriteLine("Freenect no disponible: " + ex.Message);
                return 6;
            }

            _freenect = freenect;

            try
            {
                // Primero el angulo real del motor; si no se puede leer, el
                // ultimo guardado en disco.
                int current = (int)freenect.GetTilt();

                if (current >= -27 && current <= 27)
                {
                    _freenectAngle = current;
                    Console.WriteLine("Motor: angulo real " + current + " grados (compensado en la pose).");
                }
                else
                {
                    string angleFile = AngleFilePath();
                    if (angleFile != null && File.Exists(angleFile))
                    {
                        int saved;
                        if (int.TryParse(File.ReadAllText(angleFile).Trim(), out saved) && saved >= -27 && saved <= 27)
                        {
                            freenect.SetTilt(saved);
                            _freenectAngle = saved;
                        }
                    }
                }
            }
            catch
            {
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
            double lastErr = 0;
            var hasFaceRef = false;

            Console.WriteLine("Freenect abierto (RGB/IR + profundidad). Enviando pose a 127.0.0.1:" + PosePort + ".");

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

            var lastReport = DateTime.UtcNow;
            long frames = 0;
            long poses = 0;
            int spikes = 0;

            while (!_quitRequested)
            {
                byte[] video;
                short[] depth;
                bool isIr;

                if (!freenect.TryGetFrames(out video, out isIr, out depth))
                {
                    System.Threading.Thread.Sleep(3);
                    continue;
                }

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

                _captureTicks = DateTime.UtcNow.Ticks;

                frames++;
                bool detected = false;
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

                    try
                    {
                        detected = pose.TryEstimateYuNet(bgr, out px, out py, out pz, out yaw, out pitch, out roll);
                        lastErr = pose.LastReprojectionError;

                        // Un ajuste con error de reproyeccion alto suele ser una
                        // cara girada o puntos del LBF mal colocados: mejor no
                        // publicar esa pose (se mantiene la anterior 600 ms).
                        if (detected && lastErr > 9.0)
                            detected = false;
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

                    // Conversion de mm al formato de 16 bits que usa FindHeadBox.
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

                    int headX, headY, headW, headH, headMm;
                    bool depthOk = FindHeadBox(depthRaw, depthValid, out headX, out headY, out headW, out headH, out headMm);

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

                    if (irBrightness > 70)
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
                            detected = false;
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
                    int depthMm = CentralDepthMm(depth, pose.LastFaceRect, out mad, out samplesUsed);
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

                    if (_depthDump != null)
                    {
                        _depthDump.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "{0:F0};{1:F1};{2:F1};{3:F1};{4:F0};{5}",
                            DateTime.UtcNow.Ticks / 10000.0, span, zFace, depthCm, mad, samplesUsed));
                    }

                    // Compensar la inclinacion real del motor del Kinect.
                    CompensateTilt(_freenectAngle, ref yaw, ref pitch, ref roll, ref xcm, ref ycm, ref zcm);

                    // Poses imposibles (PnP inestable): se descartan ANTES de
                    // filtrar, para que un frame malo no contamine el suavizado.
                    if (Math.Abs(yaw) > 85 || Math.Abs(pitch) > 60 || Math.Abs(roll) > 60)
                        detected = false;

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

                    if (_rawLog != null)
                    {
                        _rawLog.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "{0:F1};{1:F3};{2:F3};{3:F3};{4:F2};{5:F0}",
                            DateTime.UtcNow.Ticks / 10000.0, yaw, pitch, roll, pose.LastQuality, pose.LastFaceWidth));
                    }

                    // Suavizado de angulos (One Euro) y posicion (EMA fija).
                    const double alpha = 0.35;

                    {
                        DateTime nowRot = DateTime.UtcNow;
                        double dtRot = _oeReady ? (nowRot - _oeLast).TotalSeconds : 0.0067;
                        if (dtRot < 0.001) dtRot = 0.001;
                        if (dtRot > 0.2) dtRot = 0.2;

                        if (!_oeReady)
                        {
                            _oeYawP = yaw; _oePitchP = pitch; _oeRollP = roll;
                            _oeReady = true;
                            _oeLast = nowRot;
                        }
                        else
                        {
                            yaw = OneEuro(yaw, ref _oeYawP, ref _oeYawD, dtRot, 0.5, 0.06, 1.0);
                            pitch = OneEuro(pitch, ref _oePitchP, ref _oePitchD, dtRot, 0.5, 0.06, 1.0);
                            roll = OneEuro(roll, ref _oeRollP, ref _oeRollD, dtRot, 0.5, 0.06, 1.0);
                            _oeLast = nowRot;
                        }
                    }

                    xcm = lastX + (xcm - lastX) * alpha;
                    ycm = lastY + (ycm - lastY) * alpha;

                    // Se guardan los valores YA filtrados, no los crudos.
                    lastYaw = yaw;
                    lastPitch = pitch;
                    lastRoll = roll;
                    lastX = xcm;
                    lastY = ycm;
                    lastZ = zcm;
                    lastFaceCx = pose.LastCenterX;
                    lastFaceCy = pose.LastCenterY;
                    hasFaceRef = true;
                    pose.HintX = lastFaceCx;
                    pose.HintY = lastFaceCy;

                    _previewInfo = string.Format("modo {0}  prof {1} mm  calidad {2}  mad {3:F0}",
                        isIr ? "IR" : "RGB", depthMm, quality, mad);

                    double qualityNow = pose.LastQuality;

                    if (pose.LastFaceRect.Width > 0)
                        qualityNow *= Clamp((pose.LastFaceRect.Width - 30) / 60.0, 0.3, 1.0);

                    // Confianza por eje: el yaw 2D aguanta mejor los giros que el
                    // pitch/roll de PnP, y el roll es el mas debil.
                    double yawDegNow = Math.Abs(yaw) * 180.0 / Math.PI;
                    double qYawNow = qualityNow;
                    double qPitchNow = qualityNow * Clamp(1.0 - yawDegNow / 75.0, 0.25, 1.0);
                    double qRollNow = qualityNow * 0.85 * Clamp(1.0 - yawDegNow / 60.0, 0.15, 1.0);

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
                    string prof = _lastDepthSamples > 100 && _lastDepthMad < 40 ? "ok" : "inestable";
                    _lastFpsText = poses.ToString();
                    _lastProfText = prof;
                    Console.WriteLine(string.Format("freenect frames={0} poses={1} modo={2} err={3:F1} prof={4}", frames, poses, isIr ? "IR" : "RGB", lastErr, prof));
                    frames = 0;
                    poses = 0;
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

            if (_rawLog != null)
            {
                try { _rawLog.Dispose(); } catch { }
                _rawLog = null;
            }

            Console.WriteLine("Freenect: cerrado.");
            return 0;
        }

        private static int CentralDepthMm(short[] depth, OpenCvSharp.Rect face, out double mad, out int samplesUsed)
        {
            mad = 999;
            samplesUsed = 0;

            if (depth == null || depth.Length < 320 * 240)
                return 0;

            // El flujo puede venir a 640x480 o a 320x240 (este ultimo ocupa la
            // cuarta parte de USB y es el que se pide por defecto).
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

            var samples = new System.Collections.Generic.List<int>(512);

            for (var y = Math.Max(0, dy - hh); y < Math.Min(dh, dy + hh); y++)
            {
                int row = y * dw;

                for (var x = Math.Max(0, dx - hw); x < Math.Min(dw, dx + hw); x++)
                {
                    int mm = depth[row + x];

                    // Solo distancias de cabeza (0,4-2,0 m): el fondo se descarta.
                    if (mm > 400 && mm < 2000)
                        samples.Add(mm);
                }
            }

            samplesUsed = samples.Count;

            if (samples.Count < 20)
                return 0;

            samples.Sort();
            int median = samples[samples.Count / 2];

            long deviation = 0;

            foreach (var sample in samples)
                deviation += Math.Abs(sample - median);

            mad = deviation / (double)samples.Count;
            return median;
        }

        private static string DepthQuality(double mad, int samples)
        {
            if (samples < 20)
                return "sin datos";

            if (mad < 30)
                return "alta";

            return mad < 90 ? "media" : "baja";
        }
        private static void Report()
        {
            double seconds = (DateTime.UtcNow - _lastReport).TotalSeconds;

            if (seconds <= 0)
                return;

            Console.WriteLine(string.Format(
                "estado={0} poses={2} cara={3} fallos={4} rgb={9} ({5} Hz)",
                _sensor == null ? "?" : _sensor.Status.ToString(),
                _frames,
                _poses,
                _faceFrames,
                _faceFailures,
                (int)(_poses / seconds),
                _positionOnly,
                _roiNull,
                _faceTries,
                _rgbFrames));

            _lastReport = DateTime.UtcNow;
            _frames = 0;
            _poses = 0;
            _faceFrames = 0;
            _faceFailures = 0;
            _positionOnly = 0;
            _roiNull = 0;
            _faceTries = 0;
            _rgbFrames = 0;
        }

        // MARK: esqueleto

        private static void OnSkeletonFrame(object sender, SkeletonFrameReadyEventArgs e)
        {
            using (SkeletonFrame frame = e.OpenSkeletonFrame())
            {
                if (frame == null)
                    return;

                _frames++;

                var skeletons = new Skeleton[frame.SkeletonArrayLength];
                frame.CopySkeletonDataTo(skeletons);

                Skeleton found = null;

                foreach (Skeleton candidate in skeletons)
                {
                    if (candidate.TrackingState == SkeletonTrackingState.Tracked)
                    {
                        found = candidate;
                        break;
                    }

                    if (candidate.TrackingState == SkeletonTrackingState.PositionOnly)
                        _positionOnly++;
                }

                if (found == null)
                    return;

                if (_motorCollect)
                    _motorScore++;

                lock (Gate)
                {
                    _skeleton = found;
                }

                _lastSkeletonAt = DateTime.UtcNow;

                Joint head = found.Joints[JointType.Head];

                if (head.TrackingState == JointTrackingState.NotTracked)
                    return;

                // Sin cara (o si falla), se usa el hueso de la cabeza como respaldo.
                if (_faceTracker == null || (DateTime.UtcNow - _lastFaceOk).TotalMilliseconds > 1000)
                {
                    double yaw;
                    double pitch;
                    double roll;
                    BoneRotation(found, out yaw, out pitch, out roll);

                    SendPose(head, yaw, pitch, roll);
                }
            }
        }

        // MARK: color / profundidad

        private static void OnColorFrame(object sender, ColorImageFrameReadyEventArgs e)
        {
            using (ColorImageFrame frame = e.OpenColorImageFrame())
            {
                if (frame == null)
                    return;

                if (_colorPixels == null || _colorPixels.Length != frame.PixelDataLength)
                    _colorPixels = new byte[frame.PixelDataLength];

                frame.CopyPixelDataTo(_colorPixels);
                _haveColor = true;

                if (_rgb != null &&
                    (DateTime.UtcNow - _lastSkeletonAt).TotalSeconds > 1.0 &&
                    (DateTime.UtcNow - _lastRgbTry).TotalMilliseconds > 66)
                {
                    _lastRgbTry = DateTime.UtcNow;

                    double rx = 0, ry = 0, rz = 0, rYaw = 0, rPitch = 0, rRoll = 0;

                        bool detected = false;

                        try
                        {
                            detected = _rgb.TryEstimate(_colorPixels, out rx, out ry, out rz, out rYaw, out rPitch, out rRoll);
                        }
                        catch (Exception)
                        {
                        }

                        if (detected)
                        {
                            _rgbFrames++;
                            _lastRgbOk = DateTime.UtcNow;
                            _lastRgbYaw = rYaw;
                            _lastRgbPitch = rPitch;
                            _lastRgbRoll = rRoll;

                            // Posicion a partir del centro de la cara y la
                            // profundidad del Kinect (mas fiable que tvec).
                            int px = (int)_rgb.LastCenterX;
                            int py = (int)_rgb.LastCenterY;
                            int depthMm = AverageDepth(px, py, 12);

                            if (depthMm > 400 && depthMm < 4000)
                            {
                                double zcm = depthMm / 10.0;
                                double xcm = (px - 320.0) * zcm / 533.0;
                                double ycm = (py - 240.0) * zcm / 533.0;
                                SendPoseAt(xcm, ycm, zcm, rYaw, rPitch, rRoll, true);
                            }
                            else
                            {
                                SendPoseAt(rx, ry, rz, rYaw, rPitch, rRoll, true);
                            }
                        }
                        else if (_lastRgbOk != DateTime.MinValue &&
                                 (DateTime.UtcNow - _lastRgbOk).TotalMilliseconds < 800)
                        {
                            // Sin deteccion en este frame: se mantiene la ultima
                            // orientacion con la posicion actualizada por profundidad.
                            int px = (int)_rgb.LastCenterX;
                            int py = (int)_rgb.LastCenterY;
                            int depthMm = AverageDepth(px, py, 12);

                            if (depthMm > 400 && depthMm < 4000)
                            {
                                double zcm = depthMm / 10.0;
                                double xcm = (px - 320.0) * zcm / 533.0;
                                double ycm = (py - 240.0) * zcm / 533.0;
                                SendPoseAt(xcm, ycm, zcm, _lastRgbYaw, _lastRgbPitch, _lastRgbRoll, true);
                            }
                        }
                }

                if (_snapshotPath != null && !_snapshotDone)
                    SaveColor(frame, _colorPixels);

            }
        }

        private static void OnDepthFrame(object sender, DepthImageFrameReadyEventArgs e)
        {
            using (DepthImageFrame frame = e.OpenDepthImageFrame())
            {
                if (frame == null)
                    return;

                _depthFrames++;

                if (_depthPixels == null || _depthPixels.Length != frame.PixelDataLength)
                    _depthPixels = new short[frame.PixelDataLength];

                frame.CopyPixelDataTo(_depthPixels);
                _haveDepth = true;

                if (_facePathPending())
                    SaveDepth(frame, _depthPixels);

                if (_faceTracker != null)
                    ProcessFace();
            }
        }

        private static bool _facePathPending()
        {
            return _depthPath != null && !_depthDone;
        }

        // MARK: face tracking

        private static void ProcessFace()
        {
            if (_faceTracker == null || !_haveColor || !_haveDepth)
                return;

            Skeleton skeleton;

            lock (Gate)
            {
                skeleton = _skeleton;
            }

            // Un esqueleto viejo no vale: si hace mas de 1,5 s que no se ve,
            // se pasa al modo de region de profundidad.
            if (skeleton != null && (DateTime.UtcNow - _lastSkeletonAt).TotalSeconds > 1.5)
                skeleton = null;

            if (skeleton == null)
            {
                ProcessFaceByRegion();
                return;
            }

            try
            {
                FaceTrackFrame frame = _faceTracker.Track(ColorFormat, _colorPixels, DepthFormat, _depthPixels, skeleton);

                if (frame == null)
                {
                    _faceFailures++;
                    return;
                }

                using (frame)
                {
                    if (!frame.TrackSuccessful)
                    {
                        _faceFailures++;
                        return;
                    }

                    _faceFrames++;
                    _lastFaceOk = DateTime.UtcNow;

                    Vector3DF rotation = frame.Rotation;

                    double pitch = rotation.X * 180.0 / Math.PI;
                    double yaw = rotation.Y * 180.0 / Math.PI;
                    double roll = rotation.Z * 180.0 / Math.PI;

                    Joint head = skeleton.Joints[JointType.Head];
                    SendPose(head, yaw, pitch, roll);
                }
            }
            catch (Exception)
            {
                // El FaceTracker nativo puede lanzar si no soporta el sensor;
                // se cuenta como fallo y se usa el respaldo del hueso.
                _faceFailures++;
                _lastFaceOk = DateTime.MinValue;
            }
        }

        /// <summary>
        /// Sin esqueleto (solo se ve del esternon para arriba) se localiza la
        /// cabeza en la profundidad y se le pasa esa zona al FaceTracker.
        /// </summary>
        private static void ProcessFaceByRegion()
        {
            int width = 640;
            int height = 480;

            Rect? roi = ComputeHeadRegion(width, height);

            if (roi == null)
            {
                _roiNull++;
                return;
            }

            _faceTries++;

            if ((DateTime.UtcNow - _lastRoiLog).TotalSeconds > 1.5)
            {
                _lastRoiLog = DateTime.UtcNow;
                Console.WriteLine(string.Format("ROI cara x={0} y={1} w={2} h={3}", roi.Value.Left, roi.Value.Top, roi.Value.Width, roi.Value.Height));
            }

            try
            {
                FaceTrackFrame frame = _faceTracker.Track(ColorFormat, _colorPixels, DepthFormat, _depthPixels, roi.Value);

                if (frame == null)
                {
                    _faceFailures++;
                    return;
                }

                using (frame)
                {
                    if (!frame.TrackSuccessful)
                    {
                        _faceFailures++;
                        return;
                    }

                    _faceFrames++;
                    _lastFaceOk = DateTime.UtcNow;

                    Vector3DF rotation = frame.Rotation;
                    Vector3DF translation = frame.Translation;

                    double pitch = rotation.X * 180.0 / Math.PI;
                    double yaw = rotation.Y * 180.0 / Math.PI;
                    double roll = rotation.Z * 180.0 / Math.PI;

                    SendPoseAt(translation.X * 100.0, translation.Y * 100.0, translation.Z * 100.0, yaw, pitch, roll, true);
                }
            }
            catch (Exception)
            {
                _faceFailures++;
                _lastFaceOk = DateTime.MinValue;
            }
        }

        private static Rect? ComputeHeadRegion(int width, int height)
        {
            short[] depth = _depthPixels;

            if (depth == null || depth.Length < width * height)
                return null;

            int minX = width, maxX = -1, minY = height, maxY = -1;

            for (var y = 0; y < height; y += 2)
            {
                for (var x = 0; x < width; x += 2)
                {
                    int millimeters = depth[y * width + x] >> 3;

                    if (millimeters < 450 || millimeters > 2600)
                        continue;

                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }

            if (maxX < 0 || maxY < 0)
                return null;

            int bodyWidth = maxX - minX;
            int bodyHeight = maxY - minY;

            if (bodyHeight < 40 || bodyWidth < 40)
                return null;

            int centerX = (minX + maxX) / 2;
            int headWidth = Math.Max(90, (int)(bodyWidth * 0.55));
            int headHeight = Math.Max(70, (int)(bodyHeight * 0.45));

            int x0 = Math.Max(0, centerX - headWidth / 2);
            int y0 = Math.Max(0, minY - 15);

            headWidth = Math.Min(headWidth, width - x0);
            headHeight = Math.Min(headHeight, height - y0);

            if (headWidth < 40 || headHeight < 40)
                return null;

            // Kinect usa Rect(izquierda, arriba, derecha, abajo).
            return new Rect(x0, y0, x0 + headWidth, y0 + headHeight);
        }
        private static void BoneRotation(Skeleton skeleton, out double yaw, out double pitch, out double roll)
        {
            yaw = 0;
            pitch = 0;
            roll = 0;

            BoneOrientationCollection orientations = skeleton.BoneOrientations;

            if (orientations == null || orientations.Count == 0)
                return;

            Matrix4 rotation = orientations[JointType.Head].AbsoluteRotation.Matrix;

            var current = new double[]
            {
                rotation.M11, rotation.M12, rotation.M13,
                rotation.M21, rotation.M22, rotation.M23,
                rotation.M31, rotation.M32, rotation.M33
            };

            if (_baseBoneMatrix == null)
                _baseBoneMatrix = current;

            var relative = new double[9];

            for (var row = 0; row < 3; row++)
            {
                for (var col = 0; col < 3; col++)
                {
                    double sum = 0;

                    for (var k = 0; k < 3; k++)
                        sum += _baseBoneMatrix[k * 3 + row] * current[k * 3 + col];

                    relative[row * 3 + col] = sum;
                }
            }

            yaw = Math.Atan2(relative[3], relative[0]) * 180.0 / Math.PI;
            pitch = Math.Asin(Clamp(-relative[6], -1, 1)) * 180.0 / Math.PI;
            roll = Math.Atan2(relative[7], relative[8]) * 180.0 / Math.PI;
        }

        // MARK: envio

        private static void SendPose(Joint head, double yaw, double pitch, double roll)
        {
            SendPoseAt(head.Position.X * 100.0, head.Position.Y * 100.0, head.Position.Z * 100.0, yaw, pitch, roll);
        }

        private static int AverageDepth(int px, int py, int radius)
        {
            if (_depthPixels == null)
                return 0;

            long sum = 0;
            int count = 0;

            for (int y = py - radius; y <= py + radius; y++)
            {
                for (int x = px - radius; x <= px + radius; x++)
                {
                    if (x < 0 || y < 0 || x >= 640 || y >= 480)
                        continue;

                    int mm = _depthPixels[y * 640 + x] >> 3;

                    if (mm > 400 && mm < 4000)
                    {
                        sum += mm;
                        count++;
                    }
                }
            }

            return count == 0 ? 0 : (int)(sum / count);
        }

        /// <summary>
        /// Pasa la pose de la camara a la referencia de la pantalla cuando el
        /// motor esta inclinado t grados (positivo = camara hacia arriba):
        /// R_mundo = Rx(t) * R_camara y p_mundo = Rx(t) * p_camara.
        /// </summary>
        private static void CompensateTilt(double tiltDeg, ref double yaw, ref double pitch, ref double roll, ref double x, ref double y, ref double z)
        {
            if (Math.Abs(tiltDeg) < 0.01)
                return;

            double t = tiltDeg * Math.PI / 180.0;
            double ct = Math.Cos(t), st = Math.Sin(t);
            double cy = Math.Cos(yaw), sy = Math.Sin(yaw);
            double cp = Math.Cos(pitch), sp = Math.Sin(pitch);
            double cr = Math.Cos(roll), sr = Math.Sin(roll);

            // R = Ry(yaw) Rx(pitch) Rz(roll)
            double r00 = cy * cr + sy * sp * sr;
            double r01 = -cy * sr + sy * sp * cr;
            double r02 = sy * cp;
            double r10 = cp * sr;
            double r11 = cp * cr;
            double r12 = -sp;
            double r20 = -sy * cr + cy * sp * sr;
            double r21 = sy * sr + cy * sp * cr;
            double r22 = cy * cp;

            // Rw = Rx(t) * R
            double w00 = r00, w01 = r01, w02 = r02;
            double w10 = ct * r10 - st * r20;
            double w11 = ct * r11 - st * r21;
            double w12 = ct * r12 - st * r22;
            double w20 = st * r10 + ct * r20;
            double w21 = st * r11 + ct * r21;
            double w22 = st * r12 + ct * r22;

            yaw = Math.Atan2(-w20, Math.Sqrt(w21 * w21 + w22 * w22));
            pitch = Math.Atan2(w21, w22);
            roll = Math.Atan2(w10, w00);

            // p_mundo = Rx(t) * p_camara
            double ny = ct * y - st * z;
            double nz = st * y + ct * z;
            y = ny;
            z = nz;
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

        // MARK: utilidades

        private static void SaveColor(ColorImageFrame frame, byte[] pixels)
        {
            try
            {
                int width = frame.Width;
                int height = frame.Height;

                using (var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb))
                {
                    BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                    var line = new byte[width * 4];

                    try
                    {
                        for (var y2 = 0; y2 < height; y2++)
                        {
                            Buffer.BlockCopy(pixels, y2 * width * 4, line, 0, width * 4);

                            for (var x2 = 0; x2 < width; x2++)
                            {
                                byte r = line[x2 * 4];
                                line[x2 * 4] = line[x2 * 4 + 2];
                                line[x2 * 4 + 2] = r;
                            }

                            IntPtr destination = new IntPtr(data.Scan0.ToInt64() + (long)y2 * data.Stride);
                            System.Runtime.InteropServices.Marshal.Copy(line, 0, destination, line.Length);
                        }
                    }
                    finally
                    {
                        bitmap.UnlockBits(data);
                    }

                    bitmap.Save(_snapshotPath, ImageFormat.Png);
                    _snapshotDone = true;
                    Console.WriteLine("Snapshot guardado en " + _snapshotPath);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("No se pudo guardar la imagen: " + ex.Message);
                _snapshotDone = true;
            }
        }

        private static void SaveDepth(DepthImageFrame frame, short[] pixels)
        {
            try
            {
                int width = frame.Width;
                int height = frame.Height;

                using (var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb))
                {
                    BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                    var line = new byte[width * 3];

                    try
                    {
                        for (var y2 = 0; y2 < height; y2++)
                        {
                            for (var x2 = 0; x2 < width; x2++)
                            {
                                int millimeters = pixels[y2 * width + x2] >> 3;
                                byte gray = 0;

                                if (millimeters > 0)
                                {
                                    int value = 255 - (millimeters - 400) * 255 / 2600;
                                    if (value < 0) value = 0;
                                    if (value > 255) value = 255;
                                    gray = (byte)value;
                                }

                                line[x2 * 3] = gray;
                                line[x2 * 3 + 1] = gray;
                                line[x2 * 3 + 2] = gray;
                            }

                            IntPtr destination = new IntPtr(data.Scan0.ToInt64() + (long)y2 * data.Stride);
                            System.Runtime.InteropServices.Marshal.Copy(line, 0, destination, line.Length);
                        }
                    }
                    finally
                    {
                        bitmap.UnlockBits(data);
                    }

                    bitmap.Save(_depthPath, ImageFormat.Png);
                    _depthDone = true;
                    Console.WriteLine("Profundidad guardada en " + _depthPath);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("No se pudo guardar la profundidad: " + ex.Message);
                _depthDone = true;
            }
        }

        private static int MotorCalibrate()
        {
            Console.WriteLine("Calibrando motor del Kinect (barrido de inclinacion)...");

            _sensor.SkeletonStream.TrackingMode = SkeletonTrackingMode.Seated;
            _sensor.SkeletonStream.Enable();

            try
            {
                _sensor.Start();
                System.Threading.Thread.Sleep(1800);
            }
            catch (Exception ex)
            {
                Console.WriteLine("No se pudo arrancar el sensor: " + ex.Message);
                return 3;
            }

            int startAngle = 0;

            try
            {
                startAngle = _sensor.ElevationAngle;
            }
            catch
            {
            }

            int[] angles = { -25, -20, -15, -10, -5, 0, 5, 10, 15, 20 };
            int bestAngle = startAngle;
            int bestScore = -1;

            foreach (int angle in angles)
            {
                try
                {
                    _sensor.ElevationAngle = angle;
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Angulo " + angle + ": no se pudo mover (" + ex.Message + ")");
                    continue;
                }

                System.Threading.Thread.Sleep(1100);

                _motorScore = 0;
                _motorCollect = true;
                System.Threading.Thread.Sleep(1100);
                _motorCollect = false;

                Console.WriteLine("Angulo " + angle + ": esqueletos " + _motorScore);

                if (_motorScore > bestScore)
                {
                    bestScore = _motorScore;
                    bestAngle = angle;
                }
            }

            try
            {
                // Si no ha visto a nadie, se deja el sensor como estaba.
                _sensor.ElevationAngle = bestScore > 0 ? bestAngle : startAngle;
                System.Threading.Thread.Sleep(900);
            }
            catch
            {
            }

            Console.WriteLine("MOTOR_OK angulo=" + bestAngle + " esqueletos=" + bestScore);

            try
            {
                _sensor.Stop();
            }
            catch
            {
            }

            return bestScore > 0 ? 0 : 2;
        }
        private static int SetElevation(int degrees)
        {
            int target = Math.Max(-27, Math.Min(27, degrees));

            try
            {
                _sensor.Start();
                System.Threading.Thread.Sleep(1500);
                _sensor.ElevationAngle = target;
                System.Threading.Thread.Sleep(1200);
                Console.WriteLine("Angulo de inclinacion: " + _sensor.ElevationAngle + " grados (pedido " + target + ").");
                _sensor.Stop();
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("No se pudo ajustar el motor: " + ex.Message);
                return 2;
            }
        }

        private static double Clamp(double value, double min, double max)
        {
            return value < min ? min : (value > max ? max : value);
        }
    }
}







