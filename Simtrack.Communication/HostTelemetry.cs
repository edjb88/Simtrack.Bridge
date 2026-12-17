using System.Globalization;

namespace Simtrack.Communication;

/// <summary>
/// Telemetría por segundo que envía el host del Kinect por UDP 4251 (loopback):
/// fps reales, tiempos por etapa (mediana y p95 en ms), edad del frame y
/// poses aceptadas/rechazadas por motivo.
/// Formato: "clave=valor;clave=valor;...".
/// </summary>
public sealed class HostTelemetry
{
    public double Fps { get; init; }
    public double Poses { get; init; }
    public double Accepted { get; init; }
    public double NoFace { get; init; }
    public double Err { get; init; }
    public double Gate { get; init; }
    public double Range { get; init; }
    public double Spike { get; init; }

    public double DetectP50Ms { get; init; }
    public double DetectP95Ms { get; init; }
    public double LbfP50Ms { get; init; }
    public double LbfP95Ms { get; init; }
    public double PnpP50Ms { get; init; }
    public double PnpP95Ms { get; init; }
    public double FilterP50Ms { get; init; }
    public double FilterP95Ms { get; init; }
    public double AgeP50Ms { get; init; }
    public double AgeP95Ms { get; init; }

    public double DistanceCm { get; init; }
    public double FocalPx { get; init; }
    public double FocalSpreadPx { get; init; }

    public string Mode { get; init; } = string.Empty;

    // Contadores del rastreador de ROI (fase 4, propuesta 6): busquedas
    // globales, frames perdidos, reacquisiciones y motivo del ultimo fallo.
    public double GlobalFrames { get; init; }
    public double Misses { get; init; }
    public double Reacquires { get; init; }
    public string GlobalReason { get; init; } = string.Empty;

    // Riesgos 5-6 de la auditoria de captura: frames perdidos detectados por
    // hueco en los timestamps nativos y retraso del frame entregado respecto
    // al ultimo capturado (ms del reloj del dispositivo).
    public double DroppedFrames { get; init; }
    public double NativeLagMs { get; init; }

    public DateTime ReceivedAt { get; init; } = DateTime.UtcNow;

    public static HostTelemetry? TryParse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        double fps = 0, poses = 0, acc = 0, noface = 0, err = 0, gate = 0, range = 0, spike = 0;
        double det50 = 0, det95 = 0, lbf50 = 0, lbf95 = 0, pnp50 = 0, pnp95 = 0;
        double filt50 = 0, filt95 = 0, age50 = 0, age95 = 0;
        double dist = 0;
        double focal = 0;
        double focalErr = 0;
        string mode = string.Empty;
        double g = 0, m = 0, r = 0;
        string gr = string.Empty;
        double df = 0, nl = 0;
        int known = 0;

        foreach (string part in text.Split(';'))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0)
                continue;

            string key = part.Substring(0, eq).Trim();
            string value = part.Substring(eq + 1).Trim();
            double number;

            switch (key)
            {
                case "fps": if (TryNumber(value, out number)) { fps = number; known++; } break;
                case "poses": if (TryNumber(value, out number)) { poses = number; known++; } break;
                case "acc": if (TryNumber(value, out number)) { acc = number; known++; } break;
                case "noface": if (TryNumber(value, out number)) { noface = number; known++; } break;
                case "err": if (TryNumber(value, out number)) { err = number; known++; } break;
                case "gate": if (TryNumber(value, out number)) { gate = number; known++; } break;
                case "range": if (TryNumber(value, out number)) { range = number; known++; } break;
                case "spike": if (TryNumber(value, out number)) { spike = number; known++; } break;
                case "det50": if (TryNumber(value, out number)) { det50 = number; known++; } break;
                case "det95": if (TryNumber(value, out number)) { det95 = number; known++; } break;
                case "lbf50": if (TryNumber(value, out number)) { lbf50 = number; known++; } break;
                case "lbf95": if (TryNumber(value, out number)) { lbf95 = number; known++; } break;
                case "pnp50": if (TryNumber(value, out number)) { pnp50 = number; known++; } break;
                case "pnp95": if (TryNumber(value, out number)) { pnp95 = number; known++; } break;
                case "filt50": if (TryNumber(value, out number)) { filt50 = number; known++; } break;
                case "filt95": if (TryNumber(value, out number)) { filt95 = number; known++; } break;
                case "age50": if (TryNumber(value, out number)) { age50 = number; known++; } break;
                case "age95": if (TryNumber(value, out number)) { age95 = number; known++; } break;
                case "dist": if (TryNumber(value, out number)) { dist = number; known++; } break;
                case "focal": if (TryNumber(value, out number)) { focal = number; known++; } break;
                case "focalerr": if (TryNumber(value, out number)) { focalErr = number; known++; } break;
                case "mode": mode = value; known++; break;
                case "g": if (TryNumber(value, out number)) { g = number; known++; } break;
                case "m": if (TryNumber(value, out number)) { m = number; known++; } break;
                case "r": if (TryNumber(value, out number)) { r = number; known++; } break;
                case "gr": gr = value; known++; break;
                case "df": if (TryNumber(value, out number)) { df = number; known++; } break;
                case "nl": if (TryNumber(value, out number)) { nl = number; known++; } break;
            }
        }

        if (known < 3)
            return null;

        return new HostTelemetry
        {
            Fps = fps,
            Poses = poses,
            Accepted = acc,
            NoFace = noface,
            Err = err,
            Gate = gate,
            Range = range,
            Spike = spike,
            DetectP50Ms = det50,
            DetectP95Ms = det95,
            LbfP50Ms = lbf50,
            LbfP95Ms = lbf95,
            PnpP50Ms = pnp50,
            PnpP95Ms = pnp95,
            FilterP50Ms = filt50,
            FilterP95Ms = filt95,
            AgeP50Ms = age50,
            AgeP95Ms = age95,
            DistanceCm = dist,
            FocalPx = focal,
            FocalSpreadPx = focalErr,
            Mode = mode,
            GlobalFrames = g,
            Misses = m,
            Reacquires = r,
            GlobalReason = gr,
            DroppedFrames = df,
            NativeLagMs = nl
        };
    }

    private static bool TryNumber(string value, out double number)
    {
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }
}
