using System;

namespace Simtrack.Kinect
{
    /// <summary>Predictores de la caja facial comparables (fase 2 de la propuesta).</summary>
    internal enum RoiPredictor
    {
        /// <summary>EMA de posicion + velocidad (comportamiento de la fase 1).</summary>
        Ema,

        /// <summary>Filtro alpha-beta (sin retardo en regime permanente).</summary>
        AlphaBeta,

        /// <summary>Kalman constante-velocidad de 8 estados [cx,cy,vx,vy,w,h,vw,vh].</summary>
        KalmanCv
    }

    /// <summary>Estados del rastreador (propuesta, seccion 3.2).</summary>
    internal enum RoiState
    {
        /// <summary>Sin estado fiable: busqueda global.</summary>
        Searching,

        /// <summary>Estado inicializado pero aun sin confirmar (pocas detecciones).</summary>
        Acquiring,

        /// <summary>Seguimiento confirmado.</summary>
        Tracking,

        /// <summary>Deteccion debil o reciente perdida: ROI ampliada, global pronto.</summary>
        Uncertain,

        /// <summary>Perdida: busqueda global hasta reacquisicion progresiva.</summary>
        Lost
    }

    /// <summary>
    /// Rastreador de ROI para YuNet (fases 1 y 2 de docs/ADAPTIVE_TRACKING_KINECT_V1.md).
    /// Mantiene una prediccion de la caja facial y propone una ventana de busqueda en
    /// coordenadas GLOBALES del frame (640x480). La ROI solo decide donde buscar: la
    /// pose siempre se calcula en el sistema de coordenadas de la imagen completa, de
    /// modo que el movimiento real de la cabeza no se ve alterado.
    ///
    /// Fase 2: predictores intercambiables (EMA/alpha-beta/Kalman), maquina de estados
    /// con reacquisicion progresiva (no se salta a una deteccion aislada) y margen
    /// que crece con la velocidad, las perdidas y el cambio de escala.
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

        /// <summary>Margen extra por px/frame de cambio de anchura (|vw|).</summary>
        public double ScaleGainPx = 3.0;

        /// <summary>Frames perdidos antes de invalidar el estado (fuerza global).</summary>
        public int MaxMissed = 4;

        /// <summary>Frames sin actualizacion antes de considerar el estado rancio.</summary>
        public int MaxStaleFrames = 3;

        /// <summary>Si el ROI propuesto supera esta fraccion del frame, mejor global.</summary>
        public double MaxRoiFraction = 0.9;

        /// <summary>Predictor activo (defecto: EMA, el de la fase 1).</summary>
        public RoiPredictor Predictor = RoiPredictor.Ema;

        /// <summary>Ganancias del filtro alpha-beta (correccion de posicion/velocidad).</summary>
        public double Alpha = 0.4;
        public double Beta = 0.3;

        /// <summary>Detecciones limpias consecutivas para pasar de Acquiring a Tracking.</summary>
        public int AcquireHits = 3;

        /// <summary>
        /// Fraccion con la que el estado se acerca a una deteccion tras una
        /// perdida (reacquisition progresiva, propuesta 3.2: no saltar a una
        /// deteccion aislada).
        /// </summary>
        public double RecenterGain = 0.5;

        /// <summary>
        /// Cadencia de busqueda global periodica en frames (propuesta 3.5,
        /// perfil Extended FOV: global periodico o por incertidumbre). 0 =
        /// apagada, el comportamiento de referencia: global solo cuando la ROI
        /// no es fiable (perdida, rancia o demasido grande).
        /// </summary>
        public int GlobalSearchEveryFrames;

        // --- contadores (telemetria) ---
        /// <summary>Frames en los que la busqueda se hizo sobre la ROI.</summary>
        public long RoiFrames;

        /// <summary>Frames en los que la busqueda se hizo sobre el frame completo.</summary>
        public long GlobalFrames;

        /// <summary>Busquedas sobre la ROI que no encontraron cara.</summary>
        public long RoiMisses;

        /// <summary>Actualizaciones del estado con una deteccion.</summary>
        public long Updates;

        /// <summary>Frames perdidos acumulados (contadores de diagnostico, fase 4).</summary>
        public long Misses;

        /// <summary>Reacquisiciones completadas tras una perdida.</summary>
        public long Reacquires;

        /// <summary>
        /// Motivo del ultimo fallo de prediccion (fase 4, propuesta 6: por que
        /// se amplio o se busco en global). "-" cuando la ultima prediccion
        /// tuvo exito.
        /// </summary>
        public string LastGlobalReason = "-";

        /// <summary>
        /// Ultima ventana de ROI propuesta (coordinadas globales del frame,
        /// -1 si nunca hubo una). La usa el preview para dibujar el rectangulo
        /// de ROI (fase 4, propuesta 6).
        /// </summary>
        public int LastRoiX = -1;
        public int LastRoiY = -1;
        public int LastRoiW = -1;
        public int LastRoiH = -1;

        /// <summary>Estado actual del rastreador.</summary>
        public RoiState State { get { return _state; } }

        /// <summary>Detecciones limpias consecutivas.</summary>
        public int CleanHits { get { return _cleanHits; } }

        private RoiState _state = RoiState.Searching;
        private bool _hasFace;
        private bool _lost;
        private int _cleanHits;
        private double _cx, _cy;   // centro del estado
        private double _w, _h;     // tamano del estado
        private double _vx, _vy;   // velocidad (px/frame)
        private double _vw, _vh;   // cambio de tamano (px/frame)
        private int _missed;
        private int _stale;
        private int _framesSinceGlobal;

        // Kalman constante-velocidad de 8 estados: [cx,cy,vx,vy,w,h,vw,vh],
        // medicion de [cx,cy,w,h]. Matrices planas; sin dependencias externas.
        private readonly double[] _kx = new double[8];
        private readonly double[] _kp = new double[64];
        private bool _kInit;

        // Ruido de medicion (sigma^2): centro ~2 px, tamano ~3 px.
        private readonly double[] _kr = new double[] { 4.0, 4.0, 9.0, 9.0 };
        // Ruido de proceso: permite seguir movimiento y cambio de escala.
        private const double KqPos = 0.25;
        private const double KqVel = 0.02;
        private const double KqSize = 0.25;
        private const double KqVSize = 0.02;

        public void Reset()
        {
            _hasFace = false;
            _lost = false;
            _cleanHits = 0;
            _cx = _cy = _w = _h = 0;
            _vx = _vy = _vw = _vh = 0;
            _missed = 0;
            _stale = 0;
            _framesSinceGlobal = 0;
            _kInit = false;
            _state = RoiState.Searching;
        }

        /// <summary>
        /// Actualiza el estado con la caja global de una deteccion exitosa.
        /// Tras una perdida, el estado se acerca progresivamente a la nueva
        /// deteccion (no salta); con el predictor activo, el resto de frames
        /// suavizan/predicen centro, tamano y velocidades.
        /// </summary>
        public void Update(double boxX, double boxY, double boxW, double boxH)
        {
            if (boxW <= 0 || boxH <= 0) return;

            double ncx = boxX + boxW / 2.0;
            double ncy = boxY + boxH / 2.0;

            if (!_hasFace)
            {
                // Primera deteccion: inicializa (estado Acquiring, sin confirmar).
                _hasFace = true;
                _lost = false;
                _cx = ncx;
                _cy = ncy;
                _w = boxW;
                _h = boxH;
                _vx = _vy = _vw = _vh = 0;
                _cleanHits = 1;
                _state = RoiState.Acquiring;
                _kInit = false;
            }
            else if (_lost)
            {
                // Reacquisition progresiva: acerca el estado viejo a la deteccion
                // una fraccion (RecenterGain), no lo reemplaza de golpe.
                Reacquires++;
                _cx += RecenterGain * (ncx - _cx);
                _cy += RecenterGain * (ncy - _cy);
                _w += RecenterGain * (boxW - _w);
                _h += RecenterGain * (boxH - _h);
                _vx = _vy = _vw = _vh = 0;
                _cleanHits = 1;
                _lost = false;
                _state = RoiState.Acquiring;
                _kInit = false;
            }
            else
            {
                UpdatePredictor(ncx, ncy, boxW, boxH);
                _cleanHits++;
                _state = _cleanHits >= AcquireHits ? RoiState.Tracking : RoiState.Acquiring;
            }

            _missed = 0;
            _stale = 0;
            _framesSinceGlobal = 0;
            Updates++;
        }

        private void UpdatePredictor(double ncx, double ncy, double boxW, double boxH)
        {
            switch (Predictor)
            {
                case RoiPredictor.AlphaBeta:
                    UpdateAlphaBeta(ncx, ncy, boxW, boxH);
                    break;

                case RoiPredictor.KalmanCv:
                    UpdateKalman(ncx, ncy, boxW, boxH);
                    break;

                default:
                    UpdateEma(ncx, ncy, boxW, boxH);
                    break;
            }
        }

        // --- EMA (fase 1, comportamiento de referencia) ---
        private void UpdateEma(double ncx, double ncy, double boxW, double boxH)
        {
            _vx = 0.6 * _vx + 0.4 * (ncx - _cx);
            _vy = 0.6 * _vy + 0.4 * (ncy - _cy);
            _vw = 0.6 * _vw + 0.4 * (boxW - _w);
            _vh = 0.6 * _vh + 0.4 * (boxH - _h);
            _cx = 0.7 * _cx + 0.3 * ncx;
            _cy = 0.7 * _cy + 0.3 * ncy;
            _w = 0.8 * _w + 0.2 * boxW;
            _h = 0.8 * _h + 0.2 * boxH;
        }

        // --- Alpha-beta: prediccion con correccion de residuo. En regime
        // permanente (velocidad constante) el residuo medio es cero y la
        // velocidad converge a la real: sin el retardo de la EMA. ---
        private void UpdateAlphaBeta(double ncx, double ncy, double boxW, double boxH)
        {
            double px = _cx + _vx;
            double py = _cy + _vy;

            double rx = ncx - px;
            double ry = ncy - py;

            _vx += Beta * rx;
            _vy += Beta * ry;
            _cx = px + Alpha * rx;
            _cy = py + Alpha * ry;

            _vw = 0.6 * _vw + 0.4 * (boxW - _w);
            _vh = 0.6 * _vh + 0.4 * (boxH - _h);
            _w = 0.8 * _w + 0.2 * boxW;
            _h = 0.8 * _h + 0.2 * boxH;
        }

        // --- Kalman constante-velocidad de 8 estados ---
        private void UpdateKalman(double ncx, double ncy, double boxW, double boxH)
        {
            if (!_kInit)
            {
                // Inicializa con la medicion; covarianza = ruido de medicion.
                _kx[0] = ncx; _kx[1] = ncy; _kx[2] = 0; _kx[3] = 0;
                _kx[4] = boxW; _kx[5] = boxH; _kx[6] = 0; _kx[7] = 0;

                for (var i = 0; i < 64; i++) _kp[i] = 0;
                _kp[0 * 8 + 0] = _kr[0];
                _kp[1 * 8 + 1] = _kr[1];
                _kp[4 * 8 + 4] = _kr[2];
                _kp[5 * 8 + 5] = _kr[3];
                _kInit = true;
                return;
            }

            // Prediccion: x = F x (pos += vel, tam += vtam).
            double nx0 = _kx[0] + _kx[2];
            double nx1 = _kx[1] + _kx[3];
            double nx4 = _kx[4] + _kx[6];
            double nx5 = _kx[5] + _kx[7];

            // P = F P F^T + Q. Con F = I + N (N acopla vel->pos y vtam->tam):
            // F P F^T = P + N P + (N P)^T + N P N^T.
            double[] np = new double[64];
            for (var r = 0; r < 8; r++)
                for (var c = 0; c < 8; c++)
                    np[r * 8 + c] = 0;

            // N tiene unos en (0,2),(1,3),(4,6),(5,7): N P copia filas.
            for (var c = 0; c < 8; c++)
            {
                np[0 * 8 + c] = _kp[2 * 8 + c];
                np[1 * 8 + c] = _kp[3 * 8 + c];
                np[4 * 8 + c] = _kp[6 * 8 + c];
                np[5 * 8 + c] = _kp[7 * 8 + c];
            }

            // N P N^T: solo conserva las entradas (r,c) en {0,1,4,5}^2 y vale
            // P[src(r), src(c)], con src = {0->2, 1->3, 4->6, 5->7}.
            int[] src = new int[] { 2, 3, -1, -1, 6, 7, -1, -1 };
            double[] npnt = new double[64];
            for (var r = 0; r < 8; r++)
                for (var c = 0; c < 8; c++)
                    npnt[r * 8 + c] = (src[r] >= 0 && src[c] >= 0) ? _kp[src[r] * 8 + src[c]] : 0;

            // P + N P + (N P)^T + N P N^T + Q. P es simetrica, asi que el
            // termino (N P)^T se indexa como np[c, r].
            for (var r = 0; r < 8; r++)
                for (var c = 0; c < 8; c++)
                {
                    double v = _kp[r * 8 + c] + np[r * 8 + c] + np[c * 8 + r] + npnt[r * 8 + c];
                    _kp[r * 8 + c] = v;
                }

            _kp[0 * 8 + 0] += KqPos;
            _kp[1 * 8 + 1] += KqPos;
            _kp[2 * 8 + 2] += KqVel;
            _kp[3 * 8 + 3] += KqVel;
            _kp[4 * 8 + 4] += KqSize;
            _kp[5 * 8 + 5] += KqSize;
            _kp[6 * 8 + 6] += KqVSize;
            _kp[7 * 8 + 7] += KqVSize;

            _kx[0] = nx0;
            _kx[1] = nx1;
            _kx[4] = nx4;
            _kx[5] = nx5;

            // Actualizacion con z = [ncx, ncy, boxW, boxH].
            // S = H P H^T + R (4x4 sobre las filas/cols 0,1,4,5).
            int[] rows = new int[] { 0, 1, 4, 5 };
            double[] s = new double[16];
            for (var a = 0; a < 4; a++)
                for (var b = 0; b < 4; b++)
                    s[a * 4 + b] = _kp[rows[a] * 8 + rows[b]] + (a == b ? _kr[a] : 0);

            double[] sInv = Inv4(s);

            // P H^T (8x4): columnas de P en las filas medidas.
            double[] phT = new double[32];
            for (var r = 0; r < 8; r++)
                for (var a = 0; a < 4; a++)
                    phT[r * 4 + a] = _kp[r * 8 + rows[a]];

            // K = P H^T S^-1 (8x4).
            double[] k = new double[32];
            for (var r = 0; r < 8; r++)
                for (var a = 0; a < 4; a++)
                {
                    double acc = 0;
                    for (var bb = 0; bb < 4; bb++)
                        acc += phT[r * 4 + bb] * sInv[bb * 4 + a];
                    k[r * 4 + a] = acc;
                }

            // Residuo y = z - H x.
            double[] y = new double[]
            {
                ncx - _kx[0],
                ncy - _kx[1],
                boxW - _kx[4],
                boxH - _kx[5]
            };

            for (var r = 0; r < 8; r++)
            {
                double acc = 0;
                for (var a = 0; a < 4; a++)
                    acc += k[r * 4 + a] * y[a];
                _kx[r] += acc;
            }

            // P = (I - K H) P = P - K (H P). H P = filas medidas de P (4x8).
            double[] hp = new double[32];
            for (var a = 0; a < 4; a++)
                for (var c = 0; c < 8; c++)
                    hp[a * 8 + c] = _kp[rows[a] * 8 + c];

            double[] kp = new double[64];
            for (var r = 0; r < 8; r++)
                for (var c = 0; c < 8; c++)
                {
                    double acc = 0;
                    for (var a = 0; a < 4; a++)
                        acc += k[r * 4 + a] * hp[a * 8 + c];
                    kp[r * 8 + c] = acc;
                }

            for (var i = 0; i < 64; i++)
                _kp[i] -= kp[i];

            // Devuelve el estado a los campos del rastreador.
            _cx = _kx[0];
            _cy = _kx[1];
            _vx = _kx[2];
            _vy = _kx[3];
            _w = _kx[4];
            _h = _kx[5];
            _vw = _kx[6];
            _vh = _kx[7];
        }

        /// <summary>Inversion 4x4 por Gauss-Jordan con pivote parcial. Recibe
        /// la matriz 4x4 empaquetada fila a fila (double[16]).</summary>
        private static double[] Inv4(double[] m)
        {
            double[,] a = new double[4, 8];
            for (var r = 0; r < 4; r++)
                for (var c = 0; c < 4; c++)
                    a[r, c] = m[r * 4 + c];

            for (var r = 0; r < 4; r++)
                a[r, 4 + r] = 1;

            for (var col = 0; col < 4; col++)
            {
                // Pivote.
                int piv = col;
                for (var r = col + 1; r < 4; r++)
                    if (Math.Abs(a[r, col]) > Math.Abs(a[piv, col]))
                        piv = r;

                if (Math.Abs(a[piv, col]) < 1e-12)
                    continue;

                if (piv != col)
                    for (var c = 0; c < 8; c++)
                    {
                        double t = a[col, c]; a[col, c] = a[piv, c]; a[piv, c] = t;
                    }

                double d = a[col, col];
                for (var c = 0; c < 8; c++)
                    a[col, c] /= d;

                for (var r = 0; r < 4; r++)
                {
                    if (r == col) continue;
                    double f = a[r, col];
                    if (f == 0) continue;
                    for (var c = 0; c < 8; c++)
                        a[r, c] -= f * a[col, c];
                }
            }

            double[] inv = new double[16];
            for (var r = 0; r < 4; r++)
                for (var c = 0; c < 4; c++)
                    inv[r * 4 + c] = a[r, 4 + c];
            return inv;
        }

        /// <summary>
        /// Registra un frame sin deteccion util. Tras MaxMissed frames perdidos
        /// el estado pasa a Lost (busqueda global) hasta una reacquisicion
        /// progresiva.
        /// </summary>
        public void NotifyMiss()
        {
            _missed++;
            _cleanHits = 0;
            Misses++;

            if (_missed > MaxMissed)
            {
                _lost = true;
                _state = RoiState.Lost;
            }
            else if (_hasFace)
            {
                _state = RoiState.Uncertain;
            }
        }

        /// <summary>
        /// Propone la ventana de busqueda del frame siguiente (coordenadas
        /// globales, recortada al frame). Devuelve false si no hay estado
        /// fiable (deshabilitado, sin cara, perdido, rancio o demasiado
        /// grande) y quien llama debe buscar en el frame completo.
        /// </summary>
        public bool TryPredict(out int x, out int y, out int w, out int h)
        {
            x = 0;
            y = 0;
            w = 0;
            h = 0;
            _stale++;

            if (!Enabled || !_hasFace || _lost || _missed > MaxMissed || _stale > MaxStaleFrames)
            {
                LastGlobalReason = !Enabled ? "disabled"
                    : !_hasFace ? "no-face"
                    : _lost ? "lost"
                    : _missed > MaxMissed ? "missed"
                    : "stale";
                return false;
            }

            // Global programado (perfil Extended FOV): cada N frames se fuerza
            // busqueda global aunque la ROI sea fiable, para no perderse un
            // desplazamiento amplio que el predictor no ve.
            if (GlobalSearchEveryFrames > 0)
            {
                _framesSinceGlobal++;

                if (_framesSinceGlobal >= GlobalSearchEveryFrames)
                {
                    _framesSinceGlobal = 0;
                    LastGlobalReason = "scheduled";
                    return false;
                }
            }

            double speed = Math.Sqrt(_vx * _vx + _vy * _vy);
            double margin = BaseMarginFraction * Math.Max(_w, _h)
                + SpeedGainPx * speed
                + MissGainPx * _missed
                + ScaleGainPx * (Math.Abs(_vw) + Math.Abs(_vh));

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
            {
                LastGlobalReason = "too-small";
                return false;
            }

            // Un ROI casi tan grande como el frame no ahorra nada: global.
            if ((double)rw2 * rh2 > MaxRoiFraction * FrameWidth * FrameHeight)
            {
                LastGlobalReason = "too-big";
                return false;
            }

            x = rx;
            y = ry;
            w = rw2;
            h = rh2;
            LastGlobalReason = "-";
            LastRoiX = rx;
            LastRoiY = ry;
            LastRoiW = rw2;
            LastRoiH = rh2;
            return true;
        }
    }
}
