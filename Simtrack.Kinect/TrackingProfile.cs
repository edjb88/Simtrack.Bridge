using System;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Perfiles de comportamiento del rastreador (propuesta 3.5 de
    /// docs/ADAPTIVE_TRACKING_KINECT_V1.md, fase 4). Comparten el mismo motor:
    /// solo cambian margenes y cadencias; la pose, las validaciones y el
    /// protocolo de salida no se tocan.
    ///
    /// Precision reproduce los defaults medidos del host (PRUEBAS 29: margen
    /// base 0.15 da el mejor error de reproyeccion; PRUEBAS 30: Kalman es el
    /// mejor predictor). Los valores de Extended FOV son de partida: deben
    /// salir del A/B de la fase 4 antes de activarlos por defecto (criterio
    /// del plan: reducir perdidas y reacquisicion en desplazamientos amplios
    /// sin falsas asociaciones).
    /// </summary>
    internal static class TrackingProfile
    {
        public const string PrecisionName = "precision";
        public const string ExtendedFovName = "extended";

        /// <summary>
        /// Aplica el perfil al rastreador. Devuelve false si el nombre es
        /// desconocido (el caller conserva los defaults y lo registra).
        /// </summary>
        public static bool Apply(RoiTracker roi, string name)
        {
            if (roi == null || string.IsNullOrEmpty(name))
                return false;

            if (string.Equals(name, PrecisionName, StringComparison.OrdinalIgnoreCase))
            {
                roi.BaseMarginFraction = 0.15;
                roi.SpeedGainPx = 2.5;
                roi.MissGainPx = 12.0;
                roi.ScaleGainPx = 3.0;
                roi.MaxMissed = 4;
                roi.MaxStaleFrames = 3;
                roi.MaxRoiFraction = 0.9;
                roi.AcquireHits = 3;
                roi.RecenterGain = 0.5;
                roi.Predictor = RoiPredictor.KalmanCv;
                roi.GlobalSearchEveryFrames = 0;
                return true;
            }

            if (string.Equals(name, ExtendedFovName, StringComparison.OrdinalIgnoreCase))
            {
                // Margen adaptativo mas amplio y crecimiento mas rapido ante
                // incertidumbre; global programado cada 30 frames (~1 s).
                roi.BaseMarginFraction = 0.25;
                roi.SpeedGainPx = 4.0;
                roi.MissGainPx = 20.0;
                roi.ScaleGainPx = 5.0;
                roi.MaxMissed = 6;
                roi.MaxStaleFrames = 5;
                roi.MaxRoiFraction = 0.95;
                roi.AcquireHits = 2;
                roi.RecenterGain = 0.5;
                roi.Predictor = RoiPredictor.KalmanCv;
                roi.GlobalSearchEveryFrames = 30;
                return true;
            }

            return false;
        }
    }
}
