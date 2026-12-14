using System.Collections.Generic;

namespace Simtrack.Core.Tracking;

/// <summary>Presets de arranque del modo de prueba (5.2).</summary>
public enum PresetKind
{
    Suave,
    Equilibrado,
    Agil,
    Simracing
}

/// <summary>
/// Valores de partida para el suavizado y la respuesta de giro. Solo tocan
/// ganancias, suavizado, curvas, zona muerta, predicción y confianza mínima:
/// no cambian inversiones, focal, unidades, salida UDP ni perfiles.
/// </summary>
public static class PresetLibrary
{
    public static readonly IReadOnlyList<string> Names = new[] { "Suave", "Equilibrado", "Ágil", "Simracing" };

    public static void Apply(PoseSettings settings, PresetKind kind)
    {
        if (settings is null)
            return;

        switch (kind)
        {
            case PresetKind.Suave:
                Set(settings, 1.0, 1.0, 1.0, 0.35, 0.45, 1.0, 1.0, 1.0, 0.0, 0.0, 0.0);
                break;

            case PresetKind.Equilibrado:
                Set(settings, 1.0, 1.0, 1.0, 0.15, 0.25, 1.0, 1.0, 1.0, 0.0, 0.0, 0.0);
                break;

            case PresetKind.Agil:
                Set(settings, 1.0, 1.0, 1.0, 0.04, 0.10, 1.0, 1.0, 1.0, 0.0, 0.0, 0.0);
                break;

            case PresetKind.Simracing:
                Set(settings, 1.15, 1.0, 1.0, 0.12, 0.20, 1.5, 1.2, 1.2, 0.15, 8.0, 0.15);
                break;
        }
    }

    private static void Set(PoseSettings s,
        double gainYaw, double gainPitch, double gainRoll,
        double rotationSmoothing, double positionSmoothing,
        double curveYaw, double curvePitch, double curveRoll,
        double deadzoneDeg, double predictionMs, double minQuality)
    {
        s.GainYaw = gainYaw;
        s.GainPitch = gainPitch;
        s.GainRoll = gainRoll;
        s.RotationSmoothing = rotationSmoothing;
        s.PositionSmoothing = positionSmoothing;
        s.CurveYaw = curveYaw;
        s.CurvePitch = curvePitch;
        s.CurveRoll = curveRoll;
        s.DeadzoneYawDeg = deadzoneDeg;
        s.DeadzonePitchDeg = deadzoneDeg;
        s.DeadzoneRollDeg = deadzoneDeg;
        s.PredictionMs = predictionMs;
        s.MinQuality = minQuality;
    }
}
