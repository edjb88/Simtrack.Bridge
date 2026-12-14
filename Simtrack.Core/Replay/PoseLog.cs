using System.Globalization;

namespace Simtrack.Core.Replay;

/// <summary>Una muestra leída de un fichero de pose grabado.</summary>
public readonly record struct ReplaySample(
    long Ms,
    double YawDeg,
    double PitchDeg,
    double RollDeg,
    double Quality,
    double X,
    double Y,
    double Z);

/// <summary>
/// Lectores de los ficheros de pose grabados para el banco de regresión:
///  - rawlog del host: "ms;yaw;pitch;roll;calidad;ancho_cara" (grados; sin
///    traslación).
///  - poses.csv de la app: cabecera con "utc;ms;source;..." y filas de
///    kinect/external en cm y grados; se usa la pose cruda (primeras columnas).
/// </summary>
public static class PoseLog
{
    public static bool TryParseRawLogLine(string line, out ReplaySample sample)
    {
        sample = default;

        if (string.IsNullOrWhiteSpace(line))
            return false;

        string[] p = line.Split(';');

        if (p.Length < 5)
            return false;

        if (!double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double ms) ||
            !double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double yaw) ||
            !double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double pitch) ||
            !double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double roll) ||
            !double.TryParse(p[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double quality))
            return false;

        sample = new ReplaySample((long)Math.Round(ms), yaw, pitch, roll, quality, 0, 0, 0);
        return true;
    }

    public static bool TryParsePoseCsvLine(string line, out ReplaySample sample)
    {
        sample = default;

        if (string.IsNullOrWhiteSpace(line) || line.StartsWith("utc;", StringComparison.OrdinalIgnoreCase))
            return false;

        string[] p = line.Split(';');

        if (p.Length < 9)
            return false;

        if (p[2] != "kinect" && p[2] != "external")
            return false;

        if (!double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double ms) ||
            !double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
            !double.TryParse(p[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) ||
            !double.TryParse(p[5], NumberStyles.Float, CultureInfo.InvariantCulture, out double z) ||
            !double.TryParse(p[6], NumberStyles.Float, CultureInfo.InvariantCulture, out double yaw) ||
            !double.TryParse(p[7], NumberStyles.Float, CultureInfo.InvariantCulture, out double pitch) ||
            !double.TryParse(p[8], NumberStyles.Float, CultureInfo.InvariantCulture, out double roll))
            return false;

        sample = new ReplaySample((long)Math.Round(ms), yaw, pitch, roll, 1.0, x, y, z);
        return true;
    }
}
