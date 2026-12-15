using Simtrack.Core.Models;

namespace Simtrack.Core.Tracking;

/// <summary>Ajustes de mapeo entre la pose del sensor y la convención de TrackIR.</summary>
public sealed class PoseSettings
{
    /// <summary>Invierte la X de salida (por defecto se invierte).</summary>
    public bool InvertX { get; set; } = true;

    public bool InvertY { get; set; }
    public bool InvertZ { get; set; }
    public bool InvertYaw { get; set; }
    public bool InvertPitch { get; set; }
    public bool InvertRoll { get; set; }

    /// <summary>
    /// Ganancia por eje (1 = sin cambios). El signo se controla con Invert*;
    /// esto corrige ejes que miden de menos o de más. Se aplica antes del
    /// suavizado.
    /// </summary>
    public double GainX { get; set; } = 1.0;
    public double GainY { get; set; } = 1.0;
    public double GainZ { get; set; } = 1.0;
    public double GainYaw { get; set; } = 1.0;
    public double GainPitch { get; set; } = 1.0;
    public double GainRoll { get; set; } = 1.0;

    /// <summary>
    /// Suavizado exponencial aplicado a la rotación (0 = sin suavizado, 1 = congelado).
    /// Es el valor por muestra a 60 Hz: a otra frecuencia el filtro se ajusta solo
    /// para que la constante de tiempo no cambie (ver PoseFusion.Weight).
    /// </summary>
    public double RotationSmoothing { get; set; } = 0.15;

    /// <summary>Suavizado exponencial aplicado a la posición (misma convención que el de rotación).</summary>
    public double PositionSmoothing { get; set; } = 0.25;

    /// <summary>Curva de respuesta por eje de rotación (1 = lineal; >1 más fino en lo pequeño).</summary>
    public double CurveYaw { get; set; } = 1.0;
    public double CurvePitch { get; set; } = 1.0;
    public double CurveRoll { get; set; } = 1.0;

    /// <summary>Zona muerta de giro en grados por eje (0 = sin zona muerta).</summary>
    public double DeadzoneYawDeg { get; set; } = 0.0;
    public double DeadzonePitchDeg { get; set; } = 0.0;
    public double DeadzoneRollDeg { get; set; } = 0.0;

    /// <summary>Predicción (extrapolación corta) aplicada a la salida, en milisegundos (0-120).</summary>
    public double PredictionMs { get; set; } = 0.0;

    /// <summary>Focal efectiva (px) de la cámara del Kinect; 533 = valor por defecto.</summary>
    public double FocalPx { get; set; } = 533.0;

    /// <summary>Calcular la focal automaticamente con la profundidad (host --auto-focal).</summary>
    public bool FocalAuto { get; set; } = true;

    /// <summary>Mostrar tambien los ajustes avanzados en la ventana PROBAR (5.2).</summary>
    public bool AdvancedMode { get; set; } = false;

    /// <summary>Umbral de confianza (0..1): las poses por debajo se descartan.</summary>
    public double MinQuality { get; set; } = 0.0;

    /// <summary>Salida UDP opcional (paquete de 48 B, 6 double LE: cm y grados).</summary>
    public bool UdpOutputEnabled { get; set; } = false;

    /// <summary>Host/port destino de la salida UDP.</summary>
    public string UdpOutputHost { get; set; } = "127.0.0.1";
    public int UdpOutputPort { get; set; } = 4252;

    /// <summary>Unidades de posición del tracker externo (UDP 4247): "m" o "cm".</summary>
    public string ExternalPositionUnit { get; set; } = "m";

    /// <summary>Unidades de ángulo del tracker externo (UDP 4247): "rad" o "deg".</summary>
    public string ExternalAngleUnit { get; set; } = "rad";

    /// <summary>Camara del Kinect: "ir" (infrarrojos) o "rgb" (color).</summary>
    public string KinectCamera { get; set; } = "ir";

    /// <summary>Guarda en CSV las poses crudas de cada fuente (para comparar).</summary>
    public bool LogCsv { get; set; }
}

/// <summary>
/// Convierte y normaliza la pose de la fuente.
///
/// El paquete de la fuente trae grados + centímetros ya relativos a su propia
/// referencia de recentrado, así que aquí solo hay que:
///   1. pasar grados a radianes,
///   2. aplicar inversiones y ganancias de eje,
///   3. restar la referencia de recentrado del lado Windows,
///   4. suavizar para quitar el temblor del tracking facial.
///
/// El suavizado es exponencial con constante de tiempo FIJA: el factor por
/// muestra se calcula a partir del tiempo transcurrido, así que a 30 Hz (RGB)
/// o ~10 Hz (IR) la latencia percibida es la misma.
/// </summary>
public sealed class PoseFusion
{
    /// <summary>Frecuencia de referencia de los ajustes de suavizado (Hz).</summary>
    private const double ReferenceHz = 60.0;

    private readonly object _gate = new();

    private PoseSample _raw = PoseSample.Zero;
    private PoseSample _smoothed = PoseSample.Zero;
    private PoseSample _recenterOffset = PoseSample.Zero;
    private bool _baselineCaptured;
    private double _quality = 1.0;
    private double _qualityYaw = 1.0, _qualityPitch = 1.0, _qualityRoll = 1.0;

    // Velocidad de la pose ya suavizada (para la predicción corta de salida).
    private double _velYaw, _velPitch, _velRoll, _velX, _velY, _velZ;

    // Recentrado gradual: al cambiar el offset se interpola en ~250 ms.
    private PoseSample _recenterFrom = PoseSample.Zero;
    private PoseSample _recenterTo = PoseSample.Zero;
    private DateTime _recenterBlendStart = DateTime.MinValue;
    private const double RecenterBlendSeconds = 0.25;

    // Recentrado promediado: el offset se calcula con ~0,5 s de muestras,
    // no con la muestra suelta del instante del clic (que puede estar en un
    // pico y dejar la vista torcida para siempre).
    private bool _recenterPending;
    private bool _recenterPos = true;
    private bool _recenterRot = true;
    private int _recenterCount;
    private DateTime _recenterStart;
    private double _rYaw, _rPitch, _rRoll, _rX, _rY, _rZ;

    private DateTime _lastSampleAt = DateTime.MinValue;
    private DateTime? _lastCaptureAt;
    private bool _hasPreviousSample;

    private long _sampleCount;

    public PoseSettings Settings { get; } = new();

    /// <summary>Se considera que la fuente está conectada si llegó algo en este margen.</summary>
    /// <remarks>
    /// 600 ms cubre el Kinect en infrarrojos (6-8 Hz = 125-166 ms entre pose y
    /// pose) con margen para dos fotogramas perdidos. Por debajo de 300 ms el
    /// modo IR parpadearía.
    /// </remarks>
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromMilliseconds(600);

    public long SampleCount
    {
        get { lock (_gate) { return _sampleCount; } }
    }

    public DateTime LastSampleAt
    {
        get { lock (_gate) { return _lastSampleAt; } }
    }

    /// <summary>Calidad 0..1 de la última muestra aplicada.</summary>
    public double CurrentQuality
    {
        get { lock (_gate) { return _quality; } }
    }

    public double CurrentQualityYaw
    {
        get { lock (_gate) { return _qualityYaw; } }
    }

    public double CurrentQualityPitch
    {
        get { lock (_gate) { return _qualityPitch; } }
    }

    public double CurrentQualityRoll
    {
        get { lock (_gate) { return _qualityRoll; } }
    }

    public bool HasFreshPose
    {
        get
        {
            lock (_gate)
            {
                return _lastSampleAt != DateTime.MinValue &&
                       DateTime.UtcNow - _lastSampleAt <= StaleAfter;
            }
        }
    }

    /// <summary>
    /// Pose final que se escribe en FreeTrack (radianes + centímetros).
    /// Las rotaciones se envuelven a (-π, π] para que cruzar los 180° no
    /// produzca un salto de 360° en el juego.
    /// </summary>
    public PoseSample CurrentPose
    {
        get
        {
            lock (_gate)
            {
                PoseSettings settings = Settings;
                PoseSample offset = OffsetNow(DateTime.UtcNow);

                double yaw = WrapAngle(_smoothed.Yaw - offset.Yaw);
                double pitch = WrapAngle(_smoothed.Pitch - offset.Pitch);
                double roll = WrapAngle(_smoothed.Roll - offset.Roll);
                double x = _smoothed.X - offset.X;
                double y = _smoothed.Y - offset.Y;
                double z = _smoothed.Z - offset.Z;

                yaw = ApplySoftDeadzone(yaw, settings.DeadzoneYawDeg);
                pitch = ApplySoftDeadzone(pitch, settings.DeadzonePitchDeg);
                roll = ApplySoftDeadzone(roll, settings.DeadzoneRollDeg);

                yaw = ApplyCurve(yaw, settings.CurveYaw);
                pitch = ApplyCurve(pitch, settings.CurvePitch);
                roll = ApplyCurve(roll, settings.CurveRoll);

                double pred = Math.Clamp(settings.PredictionMs, 0.0, 120.0) / 1000.0;

                if (pred > 0.0)
                {
                    yaw = WrapAngle(yaw + Math.Clamp(_velYaw, -12.0, 12.0) * pred);
                    pitch = WrapAngle(pitch + Math.Clamp(_velPitch, -12.0, 12.0) * pred);
                    roll = WrapAngle(roll + Math.Clamp(_velRoll, -12.0, 12.0) * pred);
                    x += Math.Clamp(_velX, -300.0, 300.0) * pred;
                    y += Math.Clamp(_velY, -300.0, 300.0) * pred;
                    z += Math.Clamp(_velZ, -300.0, 300.0) * pred;
                }

                return new PoseSample(yaw, pitch, roll, x, y, z)
                {
                    CaptureAt = _lastCaptureAt
                };
            }
        }
    }

    /// <summary>Offset de recentrado interpolado suavemente durante el fundido.</summary>
    private PoseSample OffsetNow(DateTime now)
    {
        if (_recenterBlendStart == DateTime.MinValue)
            return _recenterOffset;

        double t = (now - _recenterBlendStart).TotalSeconds / RecenterBlendSeconds;

        if (t >= 1.0)
        {
            _recenterOffset = _recenterTo;
            _recenterBlendStart = DateTime.MinValue;
            return _recenterOffset;
        }

        if (t < 0.0) t = 0.0;
        double s = t * t * (3.0 - 2.0 * t);

        return new PoseSample(
            WrapAngle(_recenterFrom.Yaw + WrapAngle(_recenterTo.Yaw - _recenterFrom.Yaw) * s),
            WrapAngle(_recenterFrom.Pitch + WrapAngle(_recenterTo.Pitch - _recenterFrom.Pitch) * s),
            WrapAngle(_recenterFrom.Roll + WrapAngle(_recenterTo.Roll - _recenterFrom.Roll) * s),
            _recenterFrom.X + (_recenterTo.X - _recenterFrom.X) * s,
            _recenterFrom.Y + (_recenterTo.Y - _recenterFrom.Y) * s,
            _recenterFrom.Z + (_recenterTo.Z - _recenterFrom.Z) * s);
    }

    /// <summary>Pose de la fuente tal cual (radianes + cm), sin recentrado ni suavizado.</summary>
    public PoseSample RawPose
    {
        get { lock (_gate) { return _raw; } }
    }

    public void ApplySourcePose(HeadPose pose)
    {
        ApplyPose(pose, null);
    }

    /// <summary>
    /// Igual que <see cref="ApplySourcePose(HeadPose)"/> pero con un paso de
    /// tiempo explícito. Solo para pruebas: permite simular 7 Hz o 60 Hz sin
    /// depender del reloj.
    /// </summary>
    public void ApplySourcePose(HeadPose pose, TimeSpan elapsed)
    {
        ApplyPose(pose, elapsed);
    }

    private void ApplyPose(HeadPose pose, TimeSpan? elapsed)
    {
        if (pose is null)
            return;

        const double degToRad = Math.PI / 180.0;

        PoseSettings settings = Settings;

        // Umbral de confianza: por debajo se descarta (se mantiene la ultima pose).
        if (pose.Quality < settings.MinQuality)
            return;

        double yaw = pose.YawDeg * degToRad * settings.GainYaw;
        double pitch = pose.PitchDeg * degToRad * settings.GainPitch;
        double roll = pose.RollDeg * degToRad * settings.GainRoll;
        double x = pose.X * settings.GainX;
        double y = pose.Y * settings.GainY;
        double z = pose.Z * settings.GainZ;

        if (settings.InvertYaw) yaw = -yaw;
        if (settings.InvertPitch) pitch = -pitch;
        if (settings.InvertRoll) roll = -roll;
        if (settings.InvertX) x = -x;
        if (settings.InvertY) y = -y;
        if (settings.InvertZ) z = -z;

        // Validacion: una muestra no finita o absurda no debe envenenar el
        // suavizado (quedaria en NaN para siempre) ni salir como (float).
        if (!double.IsFinite(yaw) || !double.IsFinite(pitch) || !double.IsFinite(roll) ||
            !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
            return;

        yaw = WrapAngle(yaw);
        pitch = WrapAngle(pitch);
        roll = WrapAngle(roll);
        x = Math.Clamp(x, -200.0, 200.0);
        y = Math.Clamp(y, -200.0, 200.0);
        z = Math.Clamp(z, -100.0, 300.0);

        var sample = new PoseSample(yaw, pitch, roll, x, y, z);

        DateTime now = DateTime.UtcNow;

        lock (_gate)
        {
            double oldYaw = _smoothed.Yaw;
            double oldPitch = _smoothed.Pitch;
            double oldRoll = _smoothed.Roll;
            double oldX = _smoothed.X;
            double oldY = _smoothed.Y;
            double oldZ = _smoothed.Z;

            _raw = sample;

            double rotationAlpha = Math.Clamp(settings.RotationSmoothing, 0.0, 0.95);
            double positionAlpha = Math.Clamp(settings.PositionSmoothing, 0.0, 0.95);

            double dt = elapsed?.TotalSeconds
                        ?? (_hasPreviousSample ? (now - _lastSampleAt).TotalSeconds : 1.0 / ReferenceHz);

            double rotationWeight = Weight(rotationAlpha, dt);
            double positionWeight = Weight(positionAlpha, dt);

            // Calidad baja = más suavizado en rotación (se confía menos en el PnP).
            double quality = Math.Clamp(pose.Quality, 0.05, 1.0);
            _quality = quality;

            // Confianza por eje (cae a la global si la fuente no la manda).
            double yawQuality = Math.Clamp(pose.QualityFor(pose.QualityYaw), 0.05, 1.0);
            double pitchQuality = Math.Clamp(pose.QualityFor(pose.QualityPitch), 0.05, 1.0);
            double rollQuality = Math.Clamp(pose.QualityFor(pose.QualityRoll), 0.05, 1.0);
            _qualityYaw = yawQuality;
            _qualityPitch = pitchQuality;
            _qualityRoll = rollQuality;

            if (!_baselineCaptured)
            {
                // Primera muestra: se toma como cero para que la pose empiece
                // centrada (el Kinect manda coordenadas absolutas del sensor).
                // Se parte de la MUESTRA CRUDA, no del filtro: si se parte de
                // cero, el filtro deja un sesgo de alpha*coordenada que dura
                // toda la sesión (25 % de la posición inicial).
                _smoothed = sample;
                _recenterOffset = sample;
                _recenterTo = sample;
                _recenterFrom = sample;
                _recenterBlendStart = DateTime.MinValue;
                _baselineCaptured = true;
                _recenterCount = 0;
                _recenterStart = DateTime.MinValue;
            }
            else
            {
                _smoothed = new PoseSample(
                    SmoothAngle(_smoothed.Yaw, sample.Yaw, rotationWeight * yawQuality),
                    SmoothAngle(_smoothed.Pitch, sample.Pitch, rotationWeight * pitchQuality),
                    SmoothAngle(_smoothed.Roll, sample.Roll, rotationWeight * rollQuality),
                    _smoothed.X + (sample.X - _smoothed.X) * positionWeight,
                    _smoothed.Y + (sample.Y - _smoothed.Y) * positionWeight,
                    _smoothed.Z + (sample.Z - _smoothed.Z) * positionWeight);
            }

            // Velocidad de la pose suavizada (rad/s y cm/s), acotada.
            {
                double vdt = dt > 0.0005 ? dt : 0.0005;

                _velYaw = Math.Clamp(WrapAngle(_smoothed.Yaw - oldYaw) / vdt, -12.0, 12.0);
                _velPitch = Math.Clamp(WrapAngle(_smoothed.Pitch - oldPitch) / vdt, -12.0, 12.0);
                _velRoll = Math.Clamp(WrapAngle(_smoothed.Roll - oldRoll) / vdt, -12.0, 12.0);
                _velX = Math.Clamp((_smoothed.X - oldX) / vdt, -300.0, 300.0);
                _velY = Math.Clamp((_smoothed.Y - oldY) / vdt, -300.0, 300.0);
                _velZ = Math.Clamp((_smoothed.Z - oldZ) / vdt, -300.0, 300.0);
            }

            // Primer arranque: el offset inicial tambien se promedia.
            if (_baselineCaptured && !_recenterPending && _recenterCount == 0 && _recenterStart == DateTime.MinValue)
            {
                _recenterPending = true;
                _recenterStart = now;
            }

            if (_recenterPending)
            {
                _rYaw += sample.Yaw;
                _rPitch += sample.Pitch;
                _rRoll += sample.Roll;
                _rX += sample.X;
                _rY += sample.Y;
                _rZ += sample.Z;
                _recenterCount++;

                bool enoughSamples = _recenterCount >= 40;
                bool enoughTime = _recenterCount >= 5 && (now - _recenterStart).TotalMilliseconds >= 500;

                if (enoughSamples || enoughTime)
                {
                    double n = _recenterCount;
                    _recenterFrom = _recenterOffset;
                    PoseSample avg = new PoseSample(
                        _rYaw / n, _rPitch / n, _rRoll / n,
                        _rX / n, _rY / n, _rZ / n);

                    // Recentrado parcial: solo se mueve el grupo pedido.
                    _recenterTo = new PoseSample(
                        _recenterRot ? avg.Yaw : _recenterTo.Yaw,
                        _recenterRot ? avg.Pitch : _recenterTo.Pitch,
                        _recenterRot ? avg.Roll : _recenterTo.Roll,
                        _recenterPos ? avg.X : _recenterTo.X,
                        _recenterPos ? avg.Y : _recenterTo.Y,
                        _recenterPos ? avg.Z : _recenterTo.Z);
                    _recenterBlendStart = now;
                    _recenterPending = false;
                    _recenterPos = true;
                    _recenterRot = true;
                }
            }

            _sampleCount++;
            _lastSampleAt = now;

            if (pose.CaptureAt is DateTime captura)
                _lastCaptureAt = captura;
            _hasPreviousSample = true;
        }
    }

    /// <summary>
    /// Marca la orientación actual como centro. La app iOS ya recentra por su
    /// cuenta; esto vuelve a centrar en el lado Windows (útil si se ha movido
    /// el móvil o si la pose llega desplazada).
    /// </summary>
    public void Recenter()
    {
        RequestRecenter(true, true);
    }

    /// <summary>Recentra solo la posicion; el giro actual se conserva.</summary>
    public void RecenterPosition()
    {
        RequestRecenter(true, false);
    }

    /// <summary>Recentra solo la rotacion; la posicion actual se conserva.</summary>
    public void RecenterRotation()
    {
        RequestRecenter(false, true);
    }

    /// <summary>
    /// Reset total del filtro: olvida suavizado, baseline, recentrado y
    /// velocidad. La próxima muestra vuelve a capturar la baseline desde cruda
    /// (como en el primer arranque), así que la salida empieza centrada.
    /// Se usa antes de cada grabación de referencia para que el resultado
    /// dependa solo de esa sesión: nada de estado arrastrado de grabaciones
    /// o sesiones anteriores (regla de reset total, PRUEBAS §25).
    /// </summary>
    public void Reset()
    {
        lock (_gate)
        {
            _raw = PoseSample.Zero;
            _smoothed = PoseSample.Zero;
            _recenterOffset = PoseSample.Zero;
            _recenterFrom = PoseSample.Zero;
            _recenterTo = PoseSample.Zero;
            _recenterBlendStart = DateTime.MinValue;
            _baselineCaptured = false;
            _recenterPending = false;
            _recenterPos = true;
            _recenterRot = true;
            _recenterCount = 0;
            _recenterStart = DateTime.MinValue;
            _rYaw = _rPitch = _rRoll = _rX = _rY = _rZ = 0.0;
            _quality = 1.0;
            _qualityYaw = 1.0;
            _qualityPitch = 1.0;
            _qualityRoll = 1.0;
            _velYaw = _velPitch = _velRoll = _velX = _velY = _velZ = 0.0;
            _lastSampleAt = DateTime.MinValue;
            _lastCaptureAt = null;
            _hasPreviousSample = false;
            _sampleCount = 0;
        }
    }

    private void RequestRecenter(bool position, bool rotation)
    {
        lock (_gate)
        {
            _recenterPos = position;
            _recenterRot = rotation;
            _recenterPending = true;
            _recenterCount = 0;
            _recenterStart = DateTime.UtcNow;
            _rYaw = _rPitch = _rRoll = _rX = _rY = _rZ = 0.0;
            _baselineCaptured = true;
        }
    }

    /// <summary>
    /// Factor que se aplica a la muestra nueva, para que el ajuste configurado
    /// (valor por muestra a 60 Hz) equivalga siempre a la misma constante de
    /// tiempo: a 7 Hz cada muestra pesa mucho más que a 60 Hz.
    /// </summary>
    private static double Weight(double alpha, double dtSeconds)
    {
        if (alpha <= 0.0)
            return 1.0;

        double dt = Math.Clamp(dtSeconds, 1.0 / 1000.0, 0.5);

        // alpha es la fracción que sobrevive a una muestra de 1/60 s; elevarlo
        // a dt·60 da la fracción que sobrevive a este paso de tiempo. A 60 Hz
        // el resultado es exactamente 1 - alpha, como antes.
        return 1.0 - Math.Pow(alpha, dt * ReferenceHz);
    }

    /// <summary>
    /// Filtro exponencial de un ángulo, interpolando por el camino corto para
    /// no girar 359° cuando la fuente cruza ±180°.
    /// </summary>
    private static double SmoothAngle(double previous, double next, double weight)
    {
        return previous + WrapAngle(next - previous) * weight;
    }

    /// <summary>
    /// Zona neutra suave (FaceTrackNoIR/LookPilot): dentro de +-deadzone la
    /// ganancia crece con smoothstep desde 0, sin el salto de la zona muerta
    /// binaria ni la retencion por delta anterior. Fuera de 2*deadzone la
    /// salida es el angulo menos la meseta (continuidad en el borde).
    /// </summary>
    private static double ApplySoftDeadzone(double angle, double deadzoneDeg)
    {
        if (!double.IsFinite(deadzoneDeg) || deadzoneDeg <= 0.0)
            return angle;

        double dz = deadzoneDeg * Math.PI / 180.0;
        double a = Math.Abs(angle);
        if (a >= 2.0 * dz)
            return Math.Sign(angle) * (a - dz);

        double t = a / (2.0 * dz);
        double gain = t * t * (3.0 - 2.0 * t);
        return angle * gain;
    }

    /// <summary>Curva de respuesta de un ángulo: signo * (|a|/π)^curva * π.</summary>
    private static double ApplyCurve(double angle, double curve)
    {
        if (!double.IsFinite(curve) || curve <= 0.0 || Math.Abs(curve - 1.0) < 0.001)
            return angle;

        double n = angle / Math.PI;
        double s = n < 0.0 ? -1.0 : 1.0;
        double a = Math.Pow(Math.Abs(n), curve);
        if (a > 1.0) a = 1.0;
        return s * a * Math.PI;
    }

    /// <summary>Envuelve un ángulo a (-π, π].</summary>
    private static double WrapAngle(double radians)
    {
        const double twoPi = 2.0 * Math.PI;

        double wrapped = radians % twoPi;

        if (wrapped <= -Math.PI)
            wrapped += twoPi;
        else if (wrapped > Math.PI)
            wrapped -= twoPi;

        return wrapped;
    }
}
