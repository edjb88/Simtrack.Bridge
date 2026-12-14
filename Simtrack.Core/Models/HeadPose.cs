namespace Simtrack.Core.Models;

/// <summary>
/// Pose tal y como la envía el puente del sensor.
/// Unidades del paquete UDP de 48 bytes:
///   X, Y, Z  → centímetros
///   Yaw, Pitch, Roll → GRADOS (no radianes)
/// La app iOS ya las envía relativas a su referencia de recentrado.
/// </summary>
public sealed class HeadPose
{
    public double X { get; init; }
    public double Y { get; init; }
    public double Z { get; init; }

    public double YawDeg { get; init; }
    public double PitchDeg { get; init; }
    public double RollDeg { get; init; }

    public DateTime ReceivedAt { get; init; }

    /// <summary>Instante en que se capturo el frame (si la fuente lo manda).</summary>
    public DateTime? CaptureAt { get; init; }

    /// <summary>Captura -> recepcion, en ms. NaN si la fuente no marca la hora.</summary>
    public double LatencyMs => CaptureAt is DateTime c ? (ReceivedAt - c).TotalMilliseconds : double.NaN;

    public string Source { get; init; } = "sensor";

    /// <summary>Calidad 0..1 de la pose (1 = perfecta).</summary>
    public double Quality { get; init; } = 1.0;

    /// <summary>Calidad 0..1 por eje de rotación; NaN = usar Quality.</summary>
    public double QualityYaw { get; init; } = double.NaN;
    public double QualityPitch { get; init; } = double.NaN;
    public double QualityRoll { get; init; } = double.NaN;

    /// <summary>Confianza efectiva de un eje (cae a Quality si no viene).</summary>
    public double QualityFor(double perAxis)
    {
        return double.IsFinite(perAxis) ? Math.Clamp(perAxis, 0.0, 1.0) : Math.Clamp(Quality, 0.0, 1.0);
    }

    public override string ToString()
    {
        return $"X: {X:F2} cm | Y: {Y:F2} cm | Z: {Z:F2} cm | " +
               $"Yaw: {YawDeg:F1}° | Pitch: {PitchDeg:F1}° | Roll: {RollDeg:F1}°";
    }
}
