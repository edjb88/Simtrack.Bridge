using Simtrack.Core.Models;

namespace Simtrack.Core.Tracking;

/// <summary>Ajustes de mapeo entre ARKit (iPhone) y la convención de TrackIR.</summary>
public sealed class PoseSettings
{
    /// <summary>
    /// ARKit usa "X a la derecha de la cámara": al girar la cabeza hacia tu
    /// derecha la X disminuye. TrackIR espera lo contrario, así que por
    /// defecto se invierte.
    /// </summary>
    public bool InvertX { get; set; } = true;

    public bool InvertY { get; set; }
    public bool InvertZ { get; set; }
    public bool InvertYaw { get; set; }
    public bool InvertPitch { get; set; }
    public bool InvertRoll { get; set; }

    /// <summary>
    /// Ganancia por eje (1 = sin cambios). El signo se controla con Invert*;
    /// esto corrige ejes que miden de menos o de más (en la comparación con
    /// ARKit la X daba 0,55 de la real). Se aplica antes del suavizado.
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

    /// <summary>
    /// Modo de fusión: "auto" (posición del Kinect + rotación del iPhone si
    /// están los dos), "kinect" (todo del Kinect) o "iphone" (todo del iPhone).
    /// </summary>
    public string FusionMode { get; set; } = "auto";

    /// <summary>
    /// Fuente del Kinect: "sdk" (esqueleto + color) o "ir" (infrarrojos por API
    /// nativa, funciona a oscuras).
    /// </summary>
    public string KinectMode { get; set; } = "freenect";

    /// <summary>Camara del Kinect: "ir" (infrarrojos) o "rgb" (color).</summary>
    public string KinectCamera { get; set; } = "ir";

    /// <summary>Guarda en CSV las poses crudas de cada fuente (para comparar).</summary>
    public bool LogCsv { get; set; }
}

/// <summary>
/// Convierte y normaliza la pose del iPhone.
///
/// El paquete del iPhone trae grados + centímetros ya relativos a su propia
/// referencia de recentrado, así que aquí solo hay que:
///   1. pasar grados a radianes,
///   2. aplicar inversiones y ganancias de eje,
///   3. restar la referencia de recentrado del lado Windows,
///   4. suavizar para quitar el temblor del tracking facial.
///
/// El suavizado es exponencial con constante de tiempo FIJA: el factor por
/// muestra se calcula a partir del tiempo transcurrido, así que a 60 Hz (iPhone)
/// y a 7 Hz (Kinect en infrarrojos) la latencia percibida es la misma.
///
/// La fusión real con la IMU de los auriculares (filtro complementario) se
/// añadirá en <see cref="ApplyImu"/> cuando exista la fuente Sony.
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

    private DateTime _lastSampleAt = DateTime.MinValue;
    private DateTime? _lastCaptureAt;
    private bool _hasPreviousSample;

    private long _sampleCount;

    public PoseSettings Settings { get; } = new();

    /// <summary>Se considera que el iPhone está conectado si llegó algo en este margen.</summary>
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
                return new PoseSample(
                    WrapAngle(_smoothed.Yaw - _recenterOffset.Yaw),
                    WrapAngle(_smoothed.Pitch - _recenterOffset.Pitch),
                    WrapAngle(_smoothed.Roll - _recenterOffset.Roll),
                    _smoothed.X - _recenterOffset.X,
                    _smoothed.Y - _recenterOffset.Y,
                    _smoothed.Z - _recenterOffset.Z)
                {
                    CaptureAt = _lastCaptureAt
                };
            }
        }
    }

    /// <summary>Pose del iPhone tal cual (radianes + cm), sin recentrado ni suavizado.</summary>
    public PoseSample RawPose
    {
        get { lock (_gate) { return _raw; } }
    }

    public void ApplyIphonePose(HeadPose pose)
    {
        ApplyPose(pose, null);
    }

    /// <summary>
    /// Igual que <see cref="ApplyIphonePose(HeadPose)"/> pero con un paso de
    /// tiempo explícito. Solo para pruebas: permite simular 7 Hz o 60 Hz sin
    /// depender del reloj.
    /// </summary>
    public void ApplyIphonePose(HeadPose pose, TimeSpan elapsed)
    {
        ApplyPose(pose, elapsed);
    }

    private void ApplyPose(HeadPose pose, TimeSpan? elapsed)
    {
        if (pose is null)
            return;

        const double degToRad = Math.PI / 180.0;

        PoseSettings settings = Settings;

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

        var sample = new PoseSample(yaw, pitch, roll, x, y, z);

        DateTime now = DateTime.UtcNow;

        lock (_gate)
        {
            _raw = sample;

            double rotationAlpha = Math.Clamp(settings.RotationSmoothing, 0.0, 0.95);
            double positionAlpha = Math.Clamp(settings.PositionSmoothing, 0.0, 0.95);

            double dt = elapsed?.TotalSeconds
                        ?? (_hasPreviousSample ? (now - _lastSampleAt).TotalSeconds : 1.0 / ReferenceHz);

            double rotationWeight = Weight(rotationAlpha, dt);
            double positionWeight = Weight(positionAlpha, dt);

            if (!_baselineCaptured)
            {
                // Primera muestra: se toma como cero para que la pose empiece
                // centrada (el Kinect manda coordenadas absolutas del sensor).
                // Se parte de la MUESTRA CRUDA, no del filtro: si se parte de
                // cero, el filtro deja un sesgo de alpha*coordenada que dura
                // toda la sesión (25 % de la posición inicial).
                _smoothed = sample;
                _recenterOffset = sample;
                _baselineCaptured = true;
            }
            else
            {
                _smoothed = new PoseSample(
                    SmoothAngle(_smoothed.Yaw, sample.Yaw, rotationWeight),
                    SmoothAngle(_smoothed.Pitch, sample.Pitch, rotationWeight),
                    SmoothAngle(_smoothed.Roll, sample.Roll, rotationWeight),
                    _smoothed.X + (sample.X - _smoothed.X) * positionWeight,
                    _smoothed.Y + (sample.Y - _smoothed.Y) * positionWeight,
                    _smoothed.Z + (sample.Z - _smoothed.Z) * positionWeight);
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
        lock (_gate)
        {
            _recenterOffset = _smoothed;
            _baselineCaptured = true;
        }
    }

    /// <summary>
    /// Reservado para la fase Sony: rotación de la IMU de baja latencia.
    /// Sin fuente real todavía, no altera la salida.
    /// </summary>
    public void ApplyImu(ImuData imu)
    {
        _ = imu;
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
