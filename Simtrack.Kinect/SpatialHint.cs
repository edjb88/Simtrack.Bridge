using System;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Hint espacial con prediccion de velocidad (FASE 2, hueco T1 de
    /// AUDITORIA_TRACKING). El ultimo centro aceptado envejece en movimiento
    /// rapido: el detector acaba buscando donde la cara ESTUVO, no donde esta.
    /// Esta clase mantiene una EMA de la velocidad del centro (recortada por
    /// eje) y predice el centro del siguiente frame como ultimo centro +
    /// velocidad. En perdida de deteccion la velocidad se reinicia (el hint se
    /// queda con el ultimo valor predicho): una velocidad obsoleta es peor que
    /// ninguna.
    /// </summary>
    internal sealed class SpatialHint
    {
        /// <summary>Recorte de la velocidad por eje y por frame (px).</summary>
        public const double MaxSpeedPx = 60;

        /// <summary>Coeficiente de la EMA de la velocidad.</summary>
        public const double EmaAlpha = 0.5;

        /// <summary>Centro predicho para el siguiente frame (NaN si no hay dato).</summary>
        public double HintX = double.NaN;
        public double HintY = double.NaN;

        private double _vx, _vy;
        private double _lastCx = double.NaN, _lastCy = double.NaN;

        /// <summary>
        /// Registra el centro de la cara aceptada del frame actual y deja en
        /// HintX/HintY el centro predicho para el siguiente frame.
        /// </summary>
        public void Update(double cx, double cy)
        {
            if (!double.IsNaN(_lastCx))
            {
                _vx = _vx + ((cx - _lastCx) - _vx) * EmaAlpha;
                _vy = _vy + ((cy - _lastCy) - _vy) * EmaAlpha;
                _vx = Clamp(_vx);
                _vy = Clamp(_vy);
            }

            _lastCx = cx;
            _lastCy = cy;
            HintX = cx + _vx;
            HintY = cy + _vy;
        }

        /// <summary>Reinicia la velocidad en perdida de deteccion.</summary>
        public void NotifyLoss()
        {
            _vx = 0;
            _vy = 0;
            _lastCx = double.NaN;
            _lastCy = double.NaN;
        }

        private static double Clamp(double v)
        {
            if (v > MaxSpeedPx) return MaxSpeedPx;
            if (v < -MaxSpeedPx) return -MaxSpeedPx;
            return v;
        }
    }
}