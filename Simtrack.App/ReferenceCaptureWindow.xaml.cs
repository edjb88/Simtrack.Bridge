using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Simtrack.Core.Tracking;
using IoPath = System.IO.Path;

namespace Simtrack.App;

/// <summary>
/// Ventana de captura de sesiones de referencia guiadas.
/// Reinicia el puente del Kinect con --record (ver BridgeService.BeginReferenceRecording)
/// y guía a Eduard por un guion fijo de ~3,5 minutos: centro, giros extremos,
/// intermedios con gate por banda, pitch, roll y distancia.
///
/// Los intermedios NO se gatean por grados absolutos: la fórmula 2D colapsa
/// por encima de ~25-30° (PRUEBAS §20/§24), así que un objetivo fijo de 35°
/// era inalcanzable. En su lugar se gatea por fracción del extremo medido en
/// los pasos de giro máximo de la misma sesión (75 %/50 %/30 %), con banda
/// ±6°. La sesión parte de cero: BridgeService.BeginReferenceRecording resetea
/// el filtro y fuerza --auto-focal (regla de reset total, PRUEBAS §25).
///
/// El resultado es un .skrec ininterrumpido que sirve de ÚNICA entrada de
/// pruebas del algoritmo (criterio en PRUEBAS.md §23).
/// </summary>
public partial class ReferenceCaptureWindow : Window
{
    private enum Phase
    {
        /// <summary>Eligiendo modo de luz.</summary>
        Start,

        /// <summary>Reiniciando el puente y esperando señal del sensor.</summary>
        Preparing,

        /// <summary>Guiado paso a paso.</summary>
        Running,

        /// <summary>Grabación completada.</summary>
        Done,

        /// <summary>Guion terminado pero el .skrec no existe o está vacío.</summary>
        Failed,

        /// <summary>Grabación interrumpida.</summary>
        Aborted
    }

    private enum Kind
    {
        Prep,
        Center,
        YawExtreme,
        YawGated,
        PitchUp,
        PitchDown,
        RollLeft,
        RollRight,
        Near,
        Far
    }

    private sealed class Step
    {
        public string Instruction = "";
        public string Detail = "";
        public double Seconds;          // paso temporal (0 en los gated)
        public Kind Kind;
        public bool Left;              // extremo/gated: lado izquierdo
        public double YawFraction;     // gated: fracción del extremo medido (0-1)
        public double HoldSeconds;     // gated: tiempo que debe mantenerse en banda
        public double MaxSeconds;      // gated: tiempo máximo con señal antes de rendirse
    }

    private const double BandDeg = 6.0;

    /// <summary>Extremo 2D por defecto (lectura en la señal) si el paso de
    /// giro máximo no llegó a producir una muestra fiable.</summary>
    private const double DefaultExtremeDeg = 20.0;

    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x39, 0xD9, 0x8A));
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x91, 0xA0, 0xB5));
    private static readonly Brush Warm = new SolidColorBrush(Color.FromRgb(0xE0, 0xB5, 0x52));
    private static readonly Brush Alert = new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x5C));

    private readonly BridgeService _bridge;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly Step[] _steps;
    private readonly List<Ellipse> _dots = new();
    private readonly List<string> _warnings = new();
    private readonly List<double> _extremeYaw = new();

    private Phase _phase = Phase.Start;
    private int _index;
    private double _elapsed;
    private double _holdElapsed;
    private DateTime _lastTick = DateTime.UtcNow;
    private DateTime _recStart;
    private string? _recordPath;
    private double _noSignalSeconds;
    private double _prepareTimer = -1;
    private bool _prepareStarted;
    private double _leftSign = -1;
    private double _rightSign = 1;

    // Verificación de que el .skrec existe y crece durante la grabación
    // (auditoría, bloqueo 35): sin esto la ventana podía anunciar
    // «COMPLETADA» sin que hubiera grabación alguna.
    private long _recBytesLast = -1;
    private double _recGrowElapsed;
    private double _recStallSeconds;

    // Magnitud (en grados de la señal 2D) del giro máximo alcanzado en cada
    // lado, medida en los pasos YawExtreme de ESTA sesión. Los pasos intermedios
    // gatean sobre una fracción de estos valores (auto-calibración), porque la
    // fórmula 2D colapsa sobre ~25-30° y un objetivo absoluto 35° no es
    // alcanzable (PRUEBAS §20/§24). Empiezan en un valor por defecto razonable.
    private double _leftExtremeAbs = DefaultExtremeDeg;
    private double _rightExtremeAbs = DefaultExtremeDeg;

    public string? ResultMessage { get; private set; }

    public ReferenceCaptureWindow(BridgeService bridge)
    {
        InitializeComponent();
        _bridge = bridge;
        _steps = BuildSteps();
        CreateDots();
        UpdateDiskNote();
        _timer.Tick += Timer_Tick;
        _lastTick = DateTime.UtcNow;
        _timer.Start();
    }

    private static Step[] BuildSteps()
    {
        return new[]
        {
            new Step { Instruction = "SIÉNTATE RECTO", Detail = "Frente al sensor, hombros quietos, gafas y barba como siempre. La grabación ya está en marcha.", Seconds = 6.0, Kind = Kind.Prep },
            new Step { Instruction = "CENTRO QUIETO", Detail = "Mira al frente y no te muevas. Esta es la base de la referencia.", Seconds = 10.0, Kind = Kind.Center },

            new Step { Instruction = "GIRO MÁXIMO A LA IZQUIERDA", Detail = "Gira la cabeza todo lo que puedas a la izquierda y aguantá. Hombros quietos.", Seconds = 12.0, Kind = Kind.YawExtreme, Left = true },
            new Step { Instruction = "VUELVE AL CENTRO", Detail = "Suelta el giro y mira al frente.", Seconds = 4.0, Kind = Kind.Center },
            new Step { Instruction = "GIRO MÁXIMO A LA DERECHA", Detail = "Al otro lado, igual de amplio. Aguantá.", Seconds = 12.0, Kind = Kind.YawExtreme, Left = false },
            new Step { Instruction = "VUELVE AL CENTRO", Detail = "Relaja el cuello.", Seconds = 4.0, Kind = Kind.Center },

            // Intermedios gateados por fracción del extremo medido en esta
            // sesión (no por grados absolutos): la fórmula 2D colapsa sobre
            // ~25-30° y un objetivo fijo de 35° era inalcanzable (PRUEBAS
            // §20/§24). 75 % ≈ el giro de 35° real, 50 % ≈ 25°, 30 % ≈ 15°.
            Gated(0.75, true),
            new Step { Instruction = "CENTRO", Detail = "Respira; el siguiente paso empieza cuando estés dentro del rango.", Seconds = 4.0, Kind = Kind.Center },
            Gated(0.75, false),
            new Step { Instruction = "CENTRO", Detail = "Relaja el cuello.", Seconds = 4.0, Kind = Kind.Center },
            Gated(0.50, true),
            new Step { Instruction = "CENTRO", Detail = "Respira.", Seconds = 4.0, Kind = Kind.Center },
            Gated(0.50, false),
            new Step { Instruction = "CENTRO", Detail = "Relaja el cuello.", Seconds = 4.0, Kind = Kind.Center },
            Gated(0.30, true),
            new Step { Instruction = "CENTRO", Detail = "Respira.", Seconds = 4.0, Kind = Kind.Center },
            Gated(0.30, false),
            new Step { Instruction = "CENTRO", Detail = "Relaja el cuello.", Seconds = 4.0, Kind = Kind.Center },

            new Step { Instruction = "MIRA ARRIBA", Detail = "Sube la barbilla sin mover hombros. Aguantá.", Seconds = 8.0, Kind = Kind.PitchUp },
            new Step { Instruction = "CENTRO", Detail = "Vuelve a la posición normal.", Seconds = 4.0, Kind = Kind.Center },
            new Step { Instruction = "MIRA ABAJO", Detail = "Baja la barbilla sin mover hombros. Aguantá.", Seconds = 8.0, Kind = Kind.PitchDown },
            new Step { Instruction = "CENTRO", Detail = "Vuelve a la posición normal.", Seconds = 4.0, Kind = Kind.Center },

            new Step { Instruction = "INCLINA A LA IZQUIERDA", Detail = "Oreja hacia el hombro izquierdo, sin rotar la cabeza. Aguantá.", Seconds = 8.0, Kind = Kind.RollLeft },
            new Step { Instruction = "CENTRO", Detail = "Vuelve a la posición normal.", Seconds = 4.0, Kind = Kind.Center },
            new Step { Instruction = "INCLINA A LA DERECHA", Detail = "Oreja hacia el hombro derecho, sin rotar la cabeza. Aguantá.", Seconds = 8.0, Kind = Kind.RollRight },
            new Step { Instruction = "CENTRO", Detail = "Vuelve a la posición normal.", Seconds = 4.0, Kind = Kind.Center },

            new Step { Instruction = "ACÉRCATE AL SENSOR", Detail = "A unos 30 cm de la pantalla, cara encuadrada. Aguantá.", Seconds = 8.0, Kind = Kind.Near },
            new Step { Instruction = "ALÉJATE", Detail = "Vuelve a tu posición habitual (~80 cm).", Seconds = 8.0, Kind = Kind.Far },
            new Step { Instruction = "CENTRO FINAL", Detail = "Posición normal, quieto. Últimos segundos de grabación.", Seconds = 8.0, Kind = Kind.Center }
        };
    }

    /// <summary>
    /// Paso intermedio gateado. El objetivo NO es un ángulo fijo: la fórmula 2D
    /// colapsa por encima de ~25-30° y un objetivo absoluto de 35° sería
    /// inalcanzable (PRUEBAS §20/§24). En su lugar se gatea por fracción del
    /// extremo que la propia señal alcanza en los pasos de giro máximo de esta
    /// sesión, de modo que el objetivo siempre es alcanzable.
    /// </summary>
    private static Step Gated(double fraction, bool left)
    {
        int pct = (int)Math.Round(fraction * 100);
        return new Step
        {
            Instruction = "MANTÉN EL " + pct + "% DE TU GIRO MÁXIMO " + (left ? "A LA IZQUIERDA" : "A LA DERECHA"),
            Detail = "Gira hasta la marca OBJETIVO de abajo (una fracción de tu giro máximo de esta sesión). El compte solo avanza dentro del rango (±" + BandDeg.ToString("F0") + "°). No hay prisa; máx. 30 s.",
            Seconds = 0,
            Kind = Kind.YawGated,
            Left = left,
            YawFraction = fraction,
            HoldSeconds = 8.0,
            MaxSeconds = 30.0
        };
    }

    private void CreateDots()
    {
        foreach (Step _ in _steps)
        {
            Ellipse dot = new()
            {
                Width = 10,
                Height = 10,
                Margin = new Thickness(3, 0, 3, 0),
                Fill = Muted
            };
            _dots.Add(dot);
            DotsPanel.Children.Add(dot);
        }
    }

    private void UpdateDiskNote()
    {
        try
        {
            string probe = SimtrackPaths.LogPath("disk-probe.tmp");
            string? root = IoPath.GetPathRoot(probe);
            if (root == null) return;

            long free = new DriveInfo(root).AvailableFreeSpace;
            double freeGb = free / (1024.0 * 1024.0 * 1024.0);
            DiskNote.Text = "Disco " + root + ": " + freeGb.ToString("F0") + " GB libres · la sesión ocupa ~10 GB (≈50 MB/s con profundidad).";

            if (freeGb < 12)
                DiskNote.Foreground = Warm;
        }
        catch
        {
            DiskNote.Text = "";
        }
    }

    // ------------------------------------------------------------------
    // Inicio de la grabación
    // ------------------------------------------------------------------

    private void LuzBuenaButton_Click(object sender, RoutedEventArgs e) => StartCapture(true);

    private void LuzMalaButton_Click(object sender, RoutedEventArgs e) => StartCapture(false);

    private void StartCapture(bool luzBuena)
    {
        if (_phase != Phase.Start) return;

        string stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmmss");
        string fileName = "referencia_" + (luzBuena ? "luzbuena" : "luzmala") + "_" + stamp + ".skrec";
        string path = SimtrackPaths.LogPath(fileName);

        try
        {
            string? root = IoPath.GetPathRoot(path);
            // Una sesión completa son ~10-15 GB. Bloquear por debajo de 12 GB
            // libres: con menos, la grabación puede llenar el disco a mitad y
            // quedar invalidada (auditoría PR #36).
            if (root != null && new DriveInfo(root).AvailableFreeSpace < 12L * 1024 * 1024 * 1024)
            {
                DiskNote.Text = "Espacio insuficiente: hacen falta al menos 12 GB libres para una sesión de referencia.";
                DiskNote.Foreground = Alert;
                return;
            }
        }
        catch
        {
            // si no se puede comprobar, se continúa
        }

        _recordPath = path;
        _phase = Phase.Preparing;

        StartPanel.Visibility = Visibility.Collapsed;
        CapturePanel.Visibility = Visibility.Visible;
        RecText.Visibility = Visibility.Visible;
        AbortButton.Visibility = Visibility.Visible;

        InstructionText.Text = "PREPARANDO SENSOR…";
        DetailText.Text = "Se está reiniciando el puente del Kinect para grabar la sesión.\r\nNo cierres la ventana.";
        CountdownText.Text = "…";
        LiveValueText.Text = "";
        TargetText.Text = "";

        _recStart = DateTime.UtcNow;

        try
        {
            _bridge.BeginReferenceRecording(path);
        }
        catch (Exception ex)
        {
            Abort("No se pudo iniciar la grabación: " + ex.Message);
            return;
        }

        Tone(880, 90);
    }

    // ------------------------------------------------------------------
    // Bucle de la ventana
    // ------------------------------------------------------------------

    private void Timer_Tick(object? sender, EventArgs e)
    {
        DateTime now = DateTime.UtcNow;
        double delta = (now - _lastTick).TotalSeconds;
        _lastTick = now;

        switch (_phase)
        {
            case Phase.Preparing:
                TickPreparing();
                break;
            case Phase.Running:
                TickRunning(delta);
                break;
        }

        UpdateRecIndicator();
    }

    private void TickPreparing()
    {
        if (!_bridge.KinectHostRunning)
        {
            Abort("El puente del Kinect no arrancó (o se cerró). Revisa el log y vuelve a intentarlo.");
            return;
        }

        if (_prepareTimer < 0)
        {
            if ((DateTime.UtcNow - _recStart).TotalSeconds > 30)
            {
                Abort("El sensor no responde en 30 s. Comprueba la conexión del Kinect y reintenta.");
                return;
            }

            if (_bridge.KinectFresh && !_prepareStarted)
            {
                _prepareStarted = true;
                _prepareTimer = 3.0;
                _bridge.Recenter("Captura de referencia");
                InstructionText.Text = "PREPARACIÓN";
                DetailText.Text = "Recentrado. Cabecera recta y frente al sensor: la sesión guiada empieza en 3 segundos.";
                Tone(660, 80);
            }
            else if (!_prepareStarted)
            {
                DetailText.Text = "Esperando señal del sensor… Colócate frente al Kinect.";
                CountdownText.Text = "…";
            }
        }
        else
        {
            _prepareTimer -= 0.05;
            if (_prepareTimer <= 0)
            {
                _phase = Phase.Running;
                BeginStep();
            }
            else
            {
                CountdownText.Text = Math.Ceiling(_prepareTimer).ToString("0");
            }
        }
    }

    private void TickRunning(double delta)
    {
        if (!_bridge.KinectHostRunning)
        {
            Abort("El puente del Kinect se cerró durante la grabación. La sesión queda incompleta.");
            return;
        }

        CheckRecordingGrowth(delta);

        Step step = _steps[_index];
        PoseSample pose = _bridge.CurrentPose;
        double yawDeg = pose.Yaw * 180.0 / Math.PI;
        bool fresh = _bridge.KinectFresh;

        LiveValueText.Text = "yaw " + yawDeg.ToString("F1") + "°   pitch " + (pose.Pitch * 180.0 / Math.PI).ToString("F1") +
                             "°   roll " + (pose.Roll * 180.0 / Math.PI).ToString("F1") + "°   Z " + pose.Z.ToString("F0") + " cm";

        if (step.Kind == Kind.YawExtreme && fresh)
            _extremeYaw.Add(yawDeg);

        if (!fresh)
        {
            _noSignalSeconds += delta;
            TargetText.Text = "SIN SEÑAL — COLOCA LA CARA FRENTE AL SENSOR";
            TargetText.Foreground = Alert;

            if (_noSignalSeconds > 20)
                Abort("Se perdió la señal del sensor más de 20 s. Grabación incompleta.");
            return; // sin señal no avanza ningún tiempo
        }

        _noSignalSeconds = 0;

        if (step.Kind == Kind.YawGated)
        {
            TickGatedStep(step, yawDeg, delta);
            return;
        }

        // Paso temporal
        _elapsed += delta;
        double remaining = Math.Max(0, step.Seconds - _elapsed);
        CountdownText.Text = Math.Ceiling(remaining).ToString("0");
        StepProgress.Value = Math.Min(1.0, _elapsed / step.Seconds);
        TargetText.Text = "";

        if (_elapsed >= step.Seconds)
            CompleteStep();
    }

    /// <summary>
    /// Verifica que el .skrec existe y crece mientras se graba (auditoría,
    /// bloqueo 35). Si no aparece 45 s después del inicio o deja de crecer
    /// 10 s seguidos, la sesión queda invalidada y se aborta: mejor decirlo
    /// en pantalla que anunciar un «COMPLETADA» sin grabación.
    /// </summary>
    private void CheckRecordingGrowth(double delta)
    {
        if (_recordPath == null) return;

        _recGrowElapsed += delta;
        if (_recGrowElapsed < 2.0) return;
        _recGrowElapsed = 0;

        double sinceStart = (DateTime.UtcNow - _recStart).TotalSeconds;
        long size;

        try
        {
            size = File.Exists(_recordPath) ? new FileInfo(_recordPath).Length : -1;
        }
        catch
        {
            return; // si no se puede comprobar, no se interrumpe la grabación
        }

        if (size < 0)
        {
            if (sinceStart > 45)
                Abort("El .skrec no aparece 45 s después de iniciar la grabación. El puente no está escribiendo; sesión invalidada.");
            return;
        }

        if (_recBytesLast < 0)
        {
            _recBytesLast = size;
            return;
        }

        if (size > _recBytesLast)
        {
            _recBytesLast = size;
            _recStallSeconds = 0;
        }
        else
        {
            _recStallSeconds += 2.0;

            if (_recStallSeconds >= 10)
                Abort("El .skrec dejó de crecer hace 10 s: la grabación se ha detenido. Sesión invalidada.");
        }
    }

    /// <summary>
    /// Ángulo objetivo (grados, con signo) de un paso gateado: una fracción del
    /// extremo que la señal 2D alcanzó en ese lado durante los pasos de giro
    /// máximo de esta sesión. Auto-calibrado, así el objetivo siempre es
    /// alcanzable aunque la fórmula 2D colapse en los extremos.
    /// </summary>
    private double GatedTargetDegrees(Step step)
    {
        double extremeAbs = step.Left ? _leftExtremeAbs : _rightExtremeAbs;
        double sign = step.Left ? _leftSign : _rightSign;
        return sign * step.YawFraction * extremeAbs;
    }

    /// <summary>Semia banda del gate: escala con el objetivo pero nunca baja de
    /// 3° ni sube de la banda fija (±6°), para no exigirtela de más en los
    /// intermedios ni aflojarla de más en los cercanos al centro.</summary>
    private double GatedBand(Step step)
    {
        double targetMag = Math.Abs(GatedTargetDegrees(step));
        return Math.Clamp(0.35 * targetMag, 3.0, BandDeg);
    }

    private void TickGatedStep(Step step, double yawDeg, double delta)
    {
        double target = GatedTargetDegrees(step);
        double band = GatedBand(step);
        double targetMag = Math.Abs(target);
        double mag = Math.Abs(yawDeg);
        bool inBand = Math.Abs(yawDeg - target) <= band;

        if (inBand)
        {
            _holdElapsed += delta;
            TargetText.Foreground = Accent;
            TargetText.Text = "OBJETIVO " + target.ToString("F0") + "° · ACTUAL " + yawDeg.ToString("F1") + "° · DENTRO ✓";
        }
        else
        {
            TargetText.Foreground = Warm;
            if (Math.Sign(yawDeg) != Math.Sign(target) && mag > 3)
                TargetText.Text = "OBJETIVO " + target.ToString("F0") + "° · ACTUAL " + yawDeg.ToString("F1") + "° · GIRAS AL LADO CONTRARIO";
            else if (mag < targetMag - band)
                TargetText.Text = "OBJETIVO " + target.ToString("F0") + "° · ACTUAL " + yawDeg.ToString("F1") + "° · GIRA MÁS";
            else
                TargetText.Text = "OBJETIVO " + target.ToString("F0") + "° · ACTUAL " + yawDeg.ToString("F1") + "° · VUELVE UN POCO";
        }

        _elapsed += delta;
        CountdownText.Text = Math.Ceiling(Math.Max(0, step.HoldSeconds - _holdElapsed)).ToString("0");
        StepProgress.Value = Math.Min(1.0, _holdElapsed / step.HoldSeconds);

        if (_holdElapsed >= step.HoldSeconds)
        {
            CompleteStep();
        }
        else if (_elapsed >= step.MaxSeconds)
        {
            _warnings.Add("Paso " + (_index + 1) + " (" + step.Instruction + "): no se alcanzó el rango antes del máximo.");
            CompleteStep();
        }
    }

    private void BeginStep()
    {
        _elapsed = 0;
        _holdElapsed = 0;
        _extremeYaw.Clear();
        _lastTick = DateTime.UtcNow;

        Step step = _steps[_index];
        InstructionText.Text = step.Instruction;
        DetailText.Text = step.Detail;
        StepProgress.Value = 0;
        StepCounterText.Text = "Paso " + (_index + 1) + " de " + _steps.Length;

        for (int i = 0; i < _dots.Count; i++)
            _dots[i].Fill = i < _index ? Accent : Muted;

        if (step.Kind == Kind.YawGated)
        {
            TargetText.Foreground = Muted;
            TargetText.Text = "OBJETIVO " + GatedTargetDegrees(step).ToString("F0") + "° · el compte solo avanza dentro del rango (±" + GatedBand(step).ToString("F0") + "°)";
            CountdownText.Text = Math.Ceiling(step.HoldSeconds).ToString("0");
            Tone(880, 70);
        }
        else
        {
            TargetText.Text = "";
            CountdownText.Text = Math.Ceiling(step.Seconds).ToString("0");
            Tone(step.Kind == Kind.Center ? 620 : 880, 70);
        }
    }

    private void CompleteStep()
    {
        Step step = _steps[_index];

        if (step.Kind == Kind.YawExtreme && _extremeYaw.Count > 0)
        {
            // La mediana de las muestras sostenidas en el giro máximo es la
            // magnitud de referencia (en grados de la señal 2D) para los pasos
            // intermedios gateados. También fija el signo del lado.
            double med = Median(_extremeYaw);
            if (Math.Abs(med) > 8)
            {
                if (step.Left) { _leftSign = Math.Sign(med); _leftExtremeAbs = Math.Abs(med); }
                else { _rightSign = Math.Sign(med); _rightExtremeAbs = Math.Abs(med); }
            }
        }

        for (int i = 0; i < _dots.Count; i++)
            _dots[i].Fill = i <= _index ? Accent : Muted;

        _index++;
        if (_index >= _steps.Length)
            Finish();
        else
            BeginStep();
    }

    private static double Median(List<double> values)
    {
        List<double> sorted = values.ToList();
        sorted.Sort();
        int n = sorted.Count;
        return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2.0;
    }

    // ------------------------------------------------------------------
    // Fin de la grabación
    // ------------------------------------------------------------------

    private void Finish()
    {
        _timer.Stop();

        string path = _recordPath ?? "";
        _bridge.EndReferenceRecording(); // finaliza el .skrec y restaura el puente normal

        long sizeBytes = 0;
        bool fileOk = false;

        try
        {
            if (File.Exists(path))
            {
                sizeBytes = new FileInfo(path).Length;
                fileOk = sizeBytes > 0;
            }
        }
        catch { }

        // Auditoria, bloqueo 35: sin .skrec (o vacio) no hay sesion que
        // declarar buena. Se dice en pantalla y NO se completa.
        if (!fileOk)
        {
            _phase = Phase.Failed;

            for (int i = 0; i < _dots.Count; i++)
                _dots[i].Fill = Alert;
            StepProgress.Value = 1;
            StepCounterText.Text = "Fallo de grabación";
            RecText.Text = "■ GRABACIÓN FALLIDA";
            RecText.Foreground = Alert;
            AbortButton.Visibility = Visibility.Collapsed;
            OpenFolderButton.Visibility = Visibility.Visible;
            CloseButton.Visibility = Visibility.Visible;

            InstructionText.Text = "GRABACIÓN FALLIDA";
            DetailText.Text = "El guion terminó, pero el .skrec no existe o está vacío:\r\n" + path +
                "\r\n\r\nLa sesión NO vale como referencia. Revisa el log del puente y reintenta.";
            CountdownText.Text = "!";
            CountdownText.Foreground = Alert;
            TargetText.Text = "";
            HintText.Text = "No envíes este archivo: no hay grabación que evaluar.";

            ResultMessage = "Grabación fallida: el .skrec no existe o está vacío (" + path + ")";
            Tone(420, 350);
            return;
        }

        _phase = Phase.Done;

        // Una sesión completa del guion son ~10 GB; por debajo de 500 MB algo
        // falló antes, aunque el archivo exista.
        if (sizeBytes < 500L * 1024 * 1024)
            _warnings.Add("Archivo sospechosamente pequeño (" + (sizeBytes / (1024.0 * 1024.0)).ToString("F0") + " MB) para un guion completo.");

        double minutes = (DateTime.UtcNow - _recStart).TotalSeconds / 60.0;

        for (int i = 0; i < _dots.Count; i++)
            _dots[i].Fill = Accent;
        StepProgress.Value = 1;
        StepCounterText.Text = "Sesión completa";
        RecText.Text = "■ GRABACIÓN FINALIZADA";
        RecText.Foreground = Accent;
        AbortButton.Visibility = Visibility.Collapsed;
        OpenFolderButton.Visibility = Visibility.Visible;
        CloseButton.Visibility = Visibility.Visible;

        string sizeText = sizeBytes >= 1024L * 1024 * 1024
            ? (sizeBytes / (1024.0 * 1024.0 * 1024.0)).ToString("F2") + " GB"
            : (sizeBytes / (1024.0 * 1024.0)).ToString("F0") + " MB";

        InstructionText.Text = "GRABACIÓN COMPLETADA";
        DetailText.Text = path + "\r\n\r\n" + sizeText + " · " + minutes.ToString("F1") + " min";
        if (_warnings.Count > 0)
            DetailText.Text += "\r\n\r\nAvisos:\r\n· " + string.Join("\r\n· ", _warnings);
        CountdownText.Text = "OK";
        CountdownText.Foreground = Accent;
        TargetText.Text = "";
        HintText.Text = "Envía este .skrec como sesión de referencia. El archivo ya es reproducible con --replay.";

        ResultMessage = "Grabación de referencia guardada: " + path;
        Tone(660, 90);
        Tone(880, 90);
    }

    private void Abort(string message)
    {
        if (_phase == Phase.Aborted || _phase == Phase.Done || _phase == Phase.Failed) return;

        _phase = Phase.Aborted;
        _timer.Stop();

        try { _bridge.EndReferenceRecording(); } catch { }

        for (int i = 0; i < _dots.Count; i++)
            _dots[i].Fill = Muted;
        StepProgress.Value = 0;
        RecText.Text = "■ GRABACIÓN INTERRUMPIDA";
        RecText.Foreground = Alert;
        AbortButton.Visibility = Visibility.Collapsed;
        OpenFolderButton.Visibility = Visibility.Visible;
        CloseButton.Visibility = Visibility.Visible;

        InstructionText.Text = "GRABACIÓN INTERRUMPIDA";
        DetailText.Text = message + (_recordPath != null ? "\r\nLa sesión parcial se ha guardado en:\r\n" + _recordPath : "");
        CountdownText.Text = "!";
        CountdownText.Foreground = Alert;
        TargetText.Text = "";
        HintText.Text = "Puedes reintentar cuando quieras; el archivo parcial existe pero NO vale como referencia.";

        ResultMessage = "Grabación interrumpida: " + message;
        Tone(420, 350);
    }

    private void UpdateRecIndicator()
    {
        if (_recStart == default) return;

        TimeSpan t = DateTime.UtcNow - _recStart;
        string size = "";
        try
        {
            if (_recordPath != null && File.Exists(_recordPath))
                size = " · " + (new FileInfo(_recordPath).Length / (1024.0 * 1024.0)).ToString("F0") + " MB";
        }
        catch { }

        RecText.Text = "● GRABANDO " + t.ToString(@"mm\:ss") + size;
    }

    private static void Tone(int hz, int ms)
    {
        try { Console.Beep(hz, ms); } catch { }
    }

    // ------------------------------------------------------------------
    // Botones del pie
    // ------------------------------------------------------------------

    private void AbortButton_Click(object sender, RoutedEventArgs e)
    {
        Abort("Cancelado por el usuario.");
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_recordPath != null && File.Exists(_recordPath))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "explorer.exe", "/select,\"" + _recordPath + "\"") { UseShellExecute = true });
            }
        }
        catch { }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_phase == Phase.Running || _phase == Phase.Preparing)
            Abort("Ventana cerrada durante la grabación.");
    }
}