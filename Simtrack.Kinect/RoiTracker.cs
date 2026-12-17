using System;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Rastreador de ROI para YuNet (fase 1 de docs/ADAPTIVE_TRACKING_KINECT_V1.md).
    /// Mantiene una prediccion de la caja facial (centro y tamano suavizados +
    /// velocidad EMA) y propone una ventana de busqueda en coordenadas GLOBALES
    /// del frame (640x480). La ROI solo decide donde buscar: la pose siempre se
    /// calcula en el sistema de coordenadas de la imagen completa, de modo que
    /// el movimiento real de la cabeza no se ve alterado.
    ///
    /// Logica pura, sin OpenCV, para poder probarla en Simtrack.Tests.
    /// </summary>
    internal sealed class RoiTracker
    {
        public const int FrameWidth = 640;
        public const int FrameHeight = 480;

        /// <summary>Si es false, TryPredict siempre falla (busqueda global).</summary>
        public bool Enabled = true;

        /// <summary>
        /// Margen base del ROI como fraccion del tamano de la caja. Medido en
        /// el A/B de PRUEBAS 29: 0.15 da el mejor error de reproyeccion (la
        /// cara mas proxima a un recorte natural); margenes mayores meten mas
        /// fondo negro en el letterbox y YuNet devuelve cajas mas holgadas.
        /// </summary>
        public double BaseMarginFraction = 0.15;

        /// <summary>Margen extra por px de velocidad (px/frame).</summary>
        public double SpeedGainPx = 2.5;

        /// <summary>Margen extra por frame perdido (px).</summary>
        public double MissGainPx = 12.0;

        /// <summary>Frames perdidos antes de invalidar el estado (fuerza global).</summary>
        public int MaxMissed = 4;

        /// <summary>Frames sin actualizacion antes de considerar el estado rancio.</summary>
        public int MaxStaleFrames = 3;

        /// <summary>Si el ROI propuesto supera esta fraccion del frame, mejor global.</summary>
        public double MaxRoiFraction = 0.9;

        // --- contadores (telemetria) ---
        /// <summary>Frames en los que la busqueda se hizo sobre la ROI.</summary>
        public long RoiFrames;

        /// <summary>Frames en los que la busqueda se hizo sobre el frame completo.</summary>
        public long GlobalFrames;

        /// <summary>Busquedas sobre la ROI que no encontraron cara.</summary>
        public long RoiMisses;

        /// <summary>Actualizaciones del estado con una deteccion.</summary>
        public long Updates;

        private bool _hasFace;
        private double _cx, _cy;   // centro suavizado de la caja
        private double _w, _h;     // tamano suavizado de la caja
        private double _vx, _vy;   // velocidad (px/frame)
        private int _missed;
        private int _stale;

        public void Reset()
        {
            _hasFace = false;
            _cx = _cy = _w = _h = 0;
            _vx = _vy = 0;
            _missed = 0;
            _stale = 0;
        }

        /// <summary>
        /// Actualiza el estado con la caja global de una deteccion exitosa.
        /// La primera deteccion inicializa; las siguientes suavizan centro y
        /// tamano y estiman la velocidad por EMA.
        /// </summary>
        public void Update(double boxX, double boxY, double boxW, double boxH)
        {
            if (boxW <= 0 || boxH <= 0) return;

            double ncx = boxX + boxW / 2.0;
            double ncy = boxY + boxH / 2.0;

            if (!_hasFace)
            {
                _hasFace = true;
                _cx = ncx;
                _cy = ncy;
                _w = boxW;
                _h = boxH;
                _vx = 0;
                _vy = 0;
            }
            else
            {
                double ivx = ncx - _cx;
                double ivy = ncy - _cy;

                _vx = 0.6 * _vx + 0.4 * ivx;
                _vy = 0.6 * _vy + 0.4 * ivy;
                _cx = 0.7 * _cx + 0.3 * ncx;
                _cy = 0.7 * _cy + 0.3 * ncy;
                _w = 0.8 * _w + 0.2 * boxW;
                _h = 0.8 * _h + 0.2 * boxH;
            }

            _missed = 0;
            _stale = 0;
            Updates++;
        }

        /// <summary>
        /// Registra un frame sin deteccion util. Tras MaxMissed frames perdidos
        /// el estado se invalida y la busqueda vuelve a ser global.
        /// </summary>
        public void NotifyMiss()
        {
            _missed++;
            if (_missed > MaxMissed)
                _hasFace = false;
        }

        /// <summary>
        /// Propone la ventana de busqueda del frame siguiente (coordenadas
        /// globales, recortada al frame). Devuelve false si no hay estado
        /// fiable (deshabilitado, sin cara, rancio o demasiado grande) y quien
        /// llama debe buscar en el frame completo.
        /// </summary>
        public bool TryPredict(out int x, out int y, out int w, out int h)
        {
            x = 0;
            y = 0;
            w = 0;
            h = 0;
            _stale++;

            if (!Enabled || !_hasFace || _missed > MaxMissed || _stale > MaxStaleFrames)
                return false;

            double speed = Math.Sqrt(_vx * _vx + _vy * _vy);
            double margin = BaseMarginFraction * Math.Max(_w, _h)
                + SpeedGainPx * speed
                + MissGainPx * _missed;

            double rw = _w + 2.0 * margin;
            double rh = _h + 2.0 * margin;

            // El recorte se lleva a 4:3 (la relacion de entrenamiento de
            // YuNet) antes de redimensionarlo a 416x312: si no, la cara se
            // deforma y el detector devuelve cajas holgadas (medido en el A/B
            // de PRUEBAS 29: caja de 193 px de alto para una cara de 133).
            // Se expande el lado menor, centrado.
            if (rw * 3.0 < rh * 4.0)
            {
                double nw = rh * 4.0 / 3.0;
                double dx = (nw - rw) / 2.0;
                rw = nw;
                // el centro no cambia (expansion simetrica)
            }
            else if (rw * 3.0 > rh * 4.0)
            {
                double nh = rw * 3.0 / 4.0;
                rh = nh;
            }

            // Prediccion a un frame: el centro mas la velocidad estimada.
            double pcx = _cx + _vx;
            double pcy = _cy + _vy;

            double x0 = pcx - rw / 2.0;
            double y0 = pcy - rh / 2.0;
            double x1 = pcx + rw / 2.0;
            double y1 = pcy + rh / 2.0;

            // Recorte al frame: la ROI nunca sale de la imagen.
            if (x0 < 0) x0 = 0;
            if (y0 < 0) y0 = 0;
            if (x1 > FrameWidth) x1 = FrameWidth;
            if (y1 > FrameHeight) y1 = FrameHeight;

            int rx = (int)Math.Floor(x0);
            int ry = (int)Math.Floor(y0);
            int rw2 = (int)Math.Ceiling(x1) - rx;
            int rh2 = (int)Math.Ceiling(y1) - ry;

            if (rw2 < 16 || rh2 < 16)
                return false;

            // Un ROI casi tan grande como el frame no ahorra nada: global.
            if ((double)rw2 * rh2 > MaxRoiFraction * FrameWidth * FrameHeight)
                return false;

            x = rx;
            y = ry;
            w = rw2;
            h = rh2;
            return true;
        }
    }
}
