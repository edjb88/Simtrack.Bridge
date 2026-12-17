using System;
using OpenCvSharp;
using OpenCvSharp.Face;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Head pose a partir de imagen (RGB o infrarrojos del Kinect), sin esqueleto.
    /// Haar + Facemark LBF (68 puntos) + solvePnP.
    /// </summary>
    internal sealed class RgbHeadPose : IDisposable
    {
        private readonly CascadeClassifier _cascade;
        private readonly FacemarkLBF _facemark;
        private FaceDetectorYN _yunet;

        /// <summary>Pitch geometrico por proporciones del rostro (grados).</summary>
        private const int YunetWidth = 416;
        private const int YunetHeight = 312;
        private readonly int _width;
        private readonly int _height;
        private readonly byte[] _bgr;
        private readonly double[,] _camera;
        private readonly double[] _distortion;


        public double LastCenterX { get; private set; }
        public double LastCenterY { get; private set; }
        public double LastMeshCenterX { get; private set; }
        public double LastMeshCenterY { get; private set; }
        public bool HasMeshCenter { get; private set; }
        public double LastFaceWidth { get; private set; }

        /// <summary>
        /// Centro donde se espera la cara (px). Lo pone el host con la ultima
        /// pose aceptada; sirve para no saltar a otra deteccion cuando YuNet
        /// devuelve varias.
        /// </summary>
        public double HintX = double.NaN;
        public double HintY = double.NaN;

        /// <summary>
        /// Rastreador de ROI (fase 1 de docs/ADAPTIVE_TRACKING_KINECT_V1.md).
        /// Si no es null y esta habilitado, YuNet se ejecuta sobre una ventana
        /// predictiva del frame con respaldo global; la pose siempre se calcula
        /// en coordenadas globales. El host lo activa con --roi.
        /// </summary>
        public RoiTracker Roi;

        /// <summary>Error de reproyeccion (px) de la ultima pose calculada.</summary>
        public double LastReprojectionError = 999;

        /// <summary>Calidad 0..1 de la última pose estables (según error de reproyección).</summary>
        public double LastQuality = 1.0;

        /// <summary>Tiempos (ms) de la última estimación: detector, LBF y PnP.</summary>
        public double LastDetectMs, LastLbfMs, LastPnpMs;

        /// <summary>Yaw del PnP actual (contraste con el yaw 2D) y PnP alternativo ponderado.</summary>
        public double LastPnpYawDeg, LastAltYawDeg, LastAltPitchDeg, LastAltRollDeg, LastAltError;

        /// <summary>Calcula tambien el PnP ponderado (duplicar nariz/ojos pesa mas que boca/barbilla).</summary>
        public bool ComputeAltPnp;

        private long _lastGoodTicks;

        /// <summary>Descomposicion ZYX (R = Rz*Ry*Rx) en vez de la historica.</summary>
        public static bool UseZyx = true;

        /// <summary>Si no es null, se vuelca cada frame con las dos descomposiciones.</summary>
        public static System.IO.StreamWriter Dump;

        /// <summary>
        /// Si no es null, vuelca una linea por frame con la ROI usada, la caja
        /// global seleccionada y el error de reproyeccion (debug de --roi).
        /// </summary>
        public static System.IO.StreamWriter RoiDebug;

        private readonly double[] _lastRvec = new double[3];
        private readonly double[] _lastTvec = new double[3];
        private bool _hasLastRotation;
        public Point2f[] LastPoints { get; private set; }
        public Rect LastFaceRect { get; private set; }

        // Convencion OpenCV: X derecha, Y abajo, Z hacia el fondo.
        // Convencion OpenCV: X derecha, Y abajo, Z hacia el fondo.
        private static readonly Point3f[] ModelPoints =
        {
            new Point3f(0f, 0f, 0f),           // 30 nariz
            new Point3f(-225f, -170f, 135f),   // 36 ojo
            new Point3f(225f, -170f, 135f),    // 45 ojo
            new Point3f(-150f, 150f, 125f),    // 48 boca
            new Point3f(150f, 150f, 125f),     // 54 boca
            new Point3f(0f, 330f, 65f)         // 8 barbilla
        };

        private double _focalPx = 533.0;

        /// <summary>Focal efectiva (px) de la camara RGB. Ajustable desde el host (--focal=).</summary>
        public void SetFocal(double focalPx)
        {
            if (!(focalPx > 200 && focalPx < 2000))
                return;

            _focalPx = focalPx;
            _camera[0, 0] = focalPx;
            _camera[1, 1] = focalPx;
        }

        public RgbHeadPose(string cascadePath, string facemarkPath, int width, int height)
        {
            _width = width;
            _height = height;
            _bgr = new byte[width * height * 3];

            _cascade = new CascadeClassifier(cascadePath);
            _facemark = FacemarkLBF.Create(new FacemarkLBF.Params());
            _facemark.LoadModel(facemarkPath);

            const double focal = 533.0;

            _camera = new double[3, 3];
            _camera[0, 0] = focal;
            _camera[1, 1] = focal;
            _camera[0, 2] = width / 2.0;
            _camera[1, 2] = height / 2.0;
            _camera[2, 2] = 1.0;

            _distortion = new double[5];
        }

/// <summary>Activa el detector YuNet (funciona con imagen RGB normal).</summary>
        public void EnableYuNet(string modelPath)
        {
            try
            {
                _yunet = FaceDetectorYN.Create(modelPath, string.Empty, new Size(YunetWidth, YunetHeight), 0.6f, 0.5f, 50);
                Console.WriteLine("YuNet: cargado.");
            }
            catch (Exception ex)
            {
                _yunet = null;
                Console.WriteLine("YuNet no disponible: " + ex.Message);
            }
        }

        public bool YuNetEnabled { get { return _yunet != null; } }

        /// <summary>
        /// Deteccion con YuNet sobre imagen BGR (RGB de libfreenect ya convertida).
        /// UNIDADES de las salidas: x/y/z en milimetros; yaw/pitch/roll en GRADOS
        /// (la formula 2D y el PnP convierten internamente de radianes a grados).
        /// Quien consuma estos valores no debe volver a convertir.
        /// </summary>
        public bool TryEstimateYuNet(byte[] bgr, out double x, out double y, out double z, out double yaw, out double pitch, out double roll)
        {
            x = 0;
            y = 0;
            z = 0;
            yaw = 0;
            pitch = 0;
            roll = 0;

            LastDetectMs = 0;
            LastLbfMs = 0;
            LastPnpMs = 0;
            LastPnpYawDeg = 0; LastAltYawDeg = 0; LastAltPitchDeg = 0; LastAltRollDeg = 0; LastAltError = 0;

            if (_yunet == null || bgr == null || bgr.Length < _width * _height * 3)
                return false;

            var sw = System.Diagnostics.Stopwatch.StartNew();

            using (var img = new Mat(_height, _width, MatType.CV_8UC3))
            using (var small = new Mat())
            using (var faces = new Mat())
            {
                System.Runtime.InteropServices.Marshal.Copy(bgr, 0, img.Data, _width * _height * 3);

                // Fase 1 de la propuesta adaptativa (docs/ADAPTIVE_TRACKING_KINECT_V1.md):
                // con ROI fiable, YuNet se ejecuta sobre el recorte
                // (redimensionado a 416x312) y las cajas se mapean de vuelta a
                // coordenadas GLOBALES del frame. La pose y los landmarks viven
                // siempre en el sistema de coordenadas de la imagen completa;
                // la ROI solo decide donde buscar. Si la busqueda en ROI no
                // encuentra nada, se busca en el frame completo (ruta historica)
                // y se anota el fallo.
                float[] boxes = null;   // bx,by,bw,bh por cara, en globales
                int boxCount = 0;
                bool roiAttempted = false;
                int rx, ry, rw, rh;
                int drx = -1, dry = -1, drw = -1, drh = -1;   // para RoiDebug

                if (Roi != null && Roi.Enabled && Roi.TryPredict(out rx, out ry, out rw, out rh))
                {
                    roiAttempted = true;
                    drx = rx; dry = ry; drw = rw; drh = rh;
                    Roi.RoiFrames++;

                    // Letterbox: el recorte se escala con el MISMO factor que el
                    // frame completo (416/640) y se centra en un lienzo
                    // 416x312, para que la cara conserve el tamano en pixeles
                    // que YuNet espera (medido en el A/B de PRUEBAS 29: con el
                    // recorte estirado a 416x312 la cara aparecia ~1,7x mas
                    // grande y el detector devolvia cajas holgadas). Sin
                    // deformacion y sin salirse de la escala de entrenamiento.
                    double roiScale = YunetWidth / (double)_width;
                    int cw = (int)Math.Round(rw * roiScale);
                    int ch = (int)Math.Round(rh * roiScale);
                    if (cw < 8 || ch < 8) cw = ch = 8;
                    int ox = (YunetWidth - cw) / 2;
                    int oy = (YunetHeight - ch) / 2;

                    using (var crop = new Mat(img, new Rect(rx, ry, rw, rh)))
                    using (var cropSmall = new Mat())
                    using (var canvas = new Mat(YunetHeight, YunetWidth, MatType.CV_8UC3, new Scalar(0, 0, 0)))
                    {
                        Cv2.Resize(crop, cropSmall, new Size(cw, ch), 0, 0, InterpolationFlags.Linear);

                        using (var slot = new Mat(canvas, new Rect(ox, oy, cw, ch)))
                            cropSmall.CopyTo(slot);

                        _yunet.Detect(canvas, faces);
                        LastDetectMs = sw.Elapsed.TotalMilliseconds;

                        if (faces.Rows >= 1 && faces.Cols >= 15)
                        {
                            boxCount = faces.Rows;
                            boxes = new float[boxCount * 4];

                            byte[] rawCrop = new byte[faces.Rows * faces.Cols * 4];
                            System.Runtime.InteropServices.Marshal.Copy(faces.Data, rawCrop, 0, rawCrop.Length);

                            // De vuelta a coordenadas globales: deshacer el
                            // letterbox (resta del offset y division por la
                            // escala) y sumar el origen del recorte.
                            for (var r = 0; r < boxCount; r++)
                            {
                                double fx = (BitConverter.ToSingle(rawCrop, (r * faces.Cols + 0) * 4) - ox) / roiScale + rx;
                                double fy = (BitConverter.ToSingle(rawCrop, (r * faces.Cols + 1) * 4) - oy) / roiScale + ry;
                                double fw = BitConverter.ToSingle(rawCrop, (r * faces.Cols + 2) * 4) / roiScale;
                                double fh = BitConverter.ToSingle(rawCrop, (r * faces.Cols + 3) * 4) / roiScale;

                                boxes[r * 4 + 0] = (float)fx;
                                boxes[r * 4 + 1] = (float)fy;
                                boxes[r * 4 + 2] = (float)fw;
                                boxes[r * 4 + 3] = (float)fh;
                            }
                        }
                    }
                }

                if (boxes == null)
                {
                    // Busqueda global (frame completo): ruta historica.
                    if (Roi != null && Roi.Enabled)
                    {
                        Roi.GlobalFrames++;
                        if (roiAttempted) Roi.RoiMisses++;
                    }

                    Cv2.Resize(img, small, new Size(YunetWidth, YunetHeight), 0, 0, InterpolationFlags.Linear);
                    _yunet.Detect(small, faces);
                    LastDetectMs = sw.Elapsed.TotalMilliseconds;

                    if (faces.Rows < 1 || faces.Cols < 15)
                    {
                        if (Roi != null && Roi.Enabled) Roi.NotifyMiss();
                        return false;
                    }

                    byte[] raw = new byte[faces.Rows * faces.Cols * 4];
                    System.Runtime.InteropServices.Marshal.Copy(faces.Data, raw, 0, raw.Length);

                    boxCount = faces.Rows;
                    boxes = new float[boxCount * 4];

                    double gScaleX = _width / (double)YunetWidth;
                    double gScaleY = _height / (double)YunetHeight;

                    for (var r = 0; r < boxCount; r++)
                    {
                        boxes[r * 4 + 0] = (float)(BitConverter.ToSingle(raw, (r * faces.Cols + 0) * 4) * gScaleX);
                        boxes[r * 4 + 1] = (float)(BitConverter.ToSingle(raw, (r * faces.Cols + 1) * 4) * gScaleY);
                        boxes[r * 4 + 2] = (float)(BitConverter.ToSingle(raw, (r * faces.Cols + 2) * 4) * gScaleX);
                        boxes[r * 4 + 3] = (float)(BitConverter.ToSingle(raw, (r * faces.Cols + 3) * 4) * gScaleY);
                    }
                }

                int best = -1;
                double bestArea = 0;
                double bestDistance = double.MaxValue;

                // Si sabemos donde estaba la cara, se prefiere la deteccion mas
                // cercana a ese punto: al girar la cabeza YuNet a veces engancha
                // otra cara (o un reflejo) y antes se elegia la mas grande, que
                // producia saltos de 50 grados.
                bool hasHint = !double.IsNaN(HintX) && !double.IsNaN(HintY);

                for (var r = 0; r < boxCount; r++)
                {
                    double area = boxes[r * 4 + 2] * boxes[r * 4 + 3];

                    if (hasHint)
                    {
                        double cx = boxes[r * 4 + 0] + boxes[r * 4 + 2] / 2.0;
                        double cy = boxes[r * 4 + 1] + boxes[r * 4 + 3] / 2.0;
                        double distance = Math.Sqrt((cx - HintX) * (cx - HintX) + (cy - HintY) * (cy - HintY));

                        if (distance < bestDistance)
                        {
                            bestDistance = distance;
                            best = r;
                            bestArea = area;
                        }
                    }
                    else if (area > bestArea)
                    {
                        bestArea = area;
                        best = r;
                    }
                }

                // Si la mas cercana esta lejisimos, no nos fiamos del hint.
                if (hasHint && bestDistance > 260)
                {
                    best = -1;
                    bestArea = 0;

                    for (var r = 0; r < boxCount; r++)
                    {
                        double area = boxes[r * 4 + 2] * boxes[r * 4 + 3];

                        if (area > bestArea)
                        {
                            bestArea = area;
                            best = r;
                        }
                    }
                }

                if (best < 0)
                {
                    if (Roi != null && Roi.Enabled) Roi.NotifyMiss();
                    return false;
                }

                int bx = (int)boxes[best * 4 + 0];
                int by = (int)boxes[best * 4 + 1];
                int bw = (int)boxes[best * 4 + 2];
                int bh = (int)boxes[best * 4 + 3];

                bx = Math.Max(0, bx);
                by = Math.Max(0, by);
                bw = Math.Min(_width - bx, bw);
                bh = Math.Min(_height - by, bh);

                if (bw < 40 || bh < 40)
                {
                    if (Roi != null && Roi.Enabled) Roi.NotifyMiss();
                    return false;
                }

                if (Roi != null && Roi.Enabled)
                    Roi.Update(bx, by, bw, bh);

                using (var gray = new Mat())
                using (var grayEq = new Mat())
                {
                    sw.Restart();

                    Cv2.CvtColor(img, gray, ColorConversionCodes.BGR2GRAY);

                    // Ecualizacion local (CLAHE): la cara suele estar a contraluz
                    // (ventana detras) y el LBF fallaba: colocaba los puntos
                    // dispersos por la cara y el PnP sacaba giros falsos. Con
                    // contraste local el ajuste es mucho mas estable.
                    using (var clahe = Cv2.CreateCLAHE(3.0, new Size(8, 8)))
                    {
                        clahe.Apply(gray, grayEq);
                    }

                    var facesArray = new Rect[] { new Rect(bx, by, bw, bh) };
                    Point2f[][] landmarks;
                    bool ok;

                    using (InputArray faceArray = InputArray.Create(facesArray, MatType.CV_32SC4))
                    {
                        ok = _facemark.Fit(grayEq, faceArray, out landmarks);
                        LastLbfMs = sw.Elapsed.TotalMilliseconds;
                    }

                    if (!ok || landmarks == null || landmarks.Length == 0 || landmarks[0] == null || landmarks[0].Length < 68)
                        return false;

                    // Validacion geometrica minima del ajuste: si los ojos y la
                    // boca no guardan proporcion con la caja, es un ajuste malo
                    // y se descarta el frame (se mantiene la ultima pose buena).
                    {
                        Point2f eyeL = landmarks[0][36];
                        Point2f eyeR = landmarks[0][45];
                        Point2f mouthL = landmarks[0][48];
                        Point2f mouthR = landmarks[0][54];
                        Point2f nose = landmarks[0][30];

                        double eyeDist = Math.Sqrt((eyeL.X - eyeR.X) * (eyeL.X - eyeR.X) + (eyeL.Y - eyeR.Y) * (eyeL.Y - eyeR.Y));
                        double mouthDist = Math.Sqrt((mouthL.X - mouthR.X) * (mouthL.X - mouthR.X) + (mouthL.Y - mouthR.Y) * (mouthL.Y - mouthR.Y));
                        double eyeCx = (eyeL.X + eyeR.X) / 2.0;
                        double eyeCy = (eyeL.Y + eyeR.Y) / 2.0;
                        double mouthCy = (mouthL.Y + mouthR.Y) / 2.0;

                        bool plausible =
                            eyeDist > bw * 0.28 && eyeDist < bw * 0.75 &&
                            mouthDist > bw * 0.18 && mouthDist < bw * 0.75 &&
                            mouthCy > eyeCy + bh * 0.12 && mouthCy < eyeCy + bh * 0.65 &&
                            nose.Y > eyeCy && nose.Y < mouthCy + bh * 0.15 &&
                            Math.Abs(nose.X - eyeCx) < eyeDist * 0.75 &&
                            Math.Abs(mouthL.Y - mouthR.Y) < eyeDist * 0.45;

                        if (!plausible)
                            return false;
                    }

                    Point2f[] points = landmarks[0];
                    LastPoints = points;
                    LastFaceRect = new Rect(bx, by, bw, bh);
                    LastCenterX = bx + bw / 2.0;
                    LastCenterY = by + bh / 2.0;
                    LastFaceWidth = bw;

                    // Centro de la malla: no se desplaza al girar la cara como
                    // la caja de deteccion (evita mezclar giro con traslacion).
                    LastMeshCenterX = (points[36].X + points[45].X + points[48].X + points[54].X) / 4.0;
                    LastMeshCenterY = (points[36].Y + points[45].Y + points[48].Y + points[54].Y) / 4.0;
                    HasMeshCenter = true;

                    var imagePoints = new Point2f[6];
                    imagePoints[0] = points[30];
                    imagePoints[1] = points[36];
                    imagePoints[2] = points[45];
                    imagePoints[3] = points[48];
                    imagePoints[4] = points[54];
                    imagePoints[5] = points[8];

                    var rvec = new double[3];
                    var tvec = new double[3];

                    // Arrancar desde la solucion anterior evita que el PnP salte a
                    // otra rama (era la causa de los saltos de 50 grados con roll 20).
                    // Reinicio frio tras una perdida: si la cara lleva >300 ms sin
                    // verse, no se arranca desde la pose vieja (puede estar en otra rama).
                    bool guess = _hasLastRotation && (DateTime.UtcNow.Ticks - _lastGoodTicks) / 10000.0 < 300.0;
                    if (guess)
                    {
                        Array.Copy(_lastRvec, rvec, 3);
                        Array.Copy(_lastTvec, tvec, 3);
                    }

                    sw.Restart();
                    Cv2.SolvePnP(ModelPoints, imagePoints, _camera, _distortion, ref rvec, ref tvec, guess, SolvePnPMethod.Iterative);
                    LastPnpMs = sw.Elapsed.TotalMilliseconds;

                    // Error de reproyeccion: cuanto se desvian los 6 puntos del
                    // modelo al proyectarlos con la pose calculada.
                    double[,] rotation = RodriguesToMatrix(rvec);
                    LastReprojectionError = ReprojectionError(rotation, tvec, imagePoints);

                    if (RoiDebug != null)
                    {
                        RoiDebug.WriteLine(string.Format(
                            System.Globalization.CultureInfo.InvariantCulture,
                            "{0};{1};{2};{3};{4};{5};{6};{7};{8:F2}",
                            drx, dry, drw, drh, bx, by, bw, bh, LastReprojectionError));
                        RoiDebug.Flush();
                    }

                    // Consistencia temporal: si la nueva solucion salta mas de 10
                    // grados y la anterior todavia explica los puntos con menos de
                    // 12 px, se queda la anterior.
                    if (guess)
                    {
                        double[,] prevRot = RodriguesToMatrix(_lastRvec);
                        double errPrev = ReprojectionError(prevRot, _lastTvec, imagePoints);

                        double trace = 0;
                        for (var a = 0; a < 3; a++)
                            for (var b = 0; b < 3; b++)
                                trace += prevRot[a, b] * rotation[a, b];

                        double cosAc = Clamp((trace - 1.0) / 2.0, -1.0, 1.0);
                        double ang = Math.Acos(cosAc) * 180.0 / Math.PI;

                        if (ang > 10.0 && errPrev < 12.0)
                        {
                            Array.Copy(_lastTvec, tvec, 3);
                            rotation = prevRot;
                            LastReprojectionError = errPrev;
                        }
                    }

                    if (rvec[0] == rvec[0] && tvec[2] > 0)
                    {
                        Array.Copy(rvec, _lastRvec, 3);
                        Array.Copy(tvec, _lastTvec, 3);
                        _hasLastRotation = true;
                        _lastGoodTicks = DateTime.UtcNow.Ticks;
                    }

                    double r00 = rotation[0, 0];
                    double r02 = rotation[0, 2];
                    double r10 = rotation[1, 0];
                    double r12 = rotation[1, 2];
                    double r22 = rotation[2, 2];

                    double r20 = rotation[2, 0];
                    double r21 = rotation[2, 1];

                    double yawOld = Math.Atan2(r02, r22) * 180.0 / Math.PI;
                    double pitchOld = Math.Atan2(-r12, Math.Sqrt(1 - Clamp(r12, -1.0, 1.0) * Clamp(r12, -1.0, 1.0))) * 180.0 / Math.PI;
                    double yawZyx = Math.Atan2(-r20, Math.Sqrt(r21 * r21 + r22 * r22)) * 180.0 / Math.PI;
                    double pitchZyx = Math.Atan2(r21, r22) * 180.0 / Math.PI;

                    // El PnP de 6 puntos con este modelo da un giro de ~30 grados
                    // en una cara simetrica (las proporciones verticales del modelo
                    // no cuadran y el solver lo compensa girando). El giro (yaw)
                    // se saca del desplazamiento de la nariz respecto al centro de
                    // los ojos y de la boca, que depende solo de la geometria 2D y
                    // es estable. Pitch y roll siguen viniendo del PnP.
                    double yawPnpCheck = UseZyx ? yawZyx : yawOld;
                    LastPnpYawDeg = yawPnpCheck;

                    // PnP alternativo ponderado: se duplican nariz y esquinas de
                    // ojos (3x) y se deja boca/barbilla a 1x. La boca y la barbilla
                    // se mueven con la expresion y no son rigidas; pesarlas menos
                    // deberia estabilizar pitch/roll. Se calcula en paralelo para
                    // compararlo con el PnP actual sin cambiar la salida.
                    if (ComputeAltPnp)
                    {
                        var wModel = new Point3f[12];
                        var wImages = new Point2f[12];
                        int[] wOrder = { 1, 1, 1, 2, 2, 2, 0, 0, 0, 3, 4, 5 };

                        for (var k = 0; k < 12; k++)
                        {
                            wModel[k] = ModelPoints[wOrder[k]];
                            wImages[k] = imagePoints[wOrder[k]];
                        }

                        var wr = new double[3];
                        var wt = new double[3];
                        Array.Copy(rvec, wr, 3);
                        Array.Copy(tvec, wt, 3);

                        var swAlt = System.Diagnostics.Stopwatch.StartNew();
                        Cv2.SolvePnP(wModel, wImages, _camera, _distortion, ref wr, ref wt, true, SolvePnPMethod.Iterative);
                        LastPnpMs += swAlt.Elapsed.TotalMilliseconds;

                        double[,] wRot = RodriguesToMatrix(wr);
                        LastAltError = ReprojectionError(wRot, wt, imagePoints);

                        LastAltYawDeg = Math.Atan2(-wRot[2, 0], Math.Sqrt(wRot[2, 1] * wRot[2, 1] + wRot[2, 2] * wRot[2, 2])) * 180.0 / Math.PI;
                        LastAltPitchDeg = Math.Atan2(wRot[2, 1], wRot[2, 2]) * 180.0 / Math.PI;
                        LastAltRollDeg = Math.Atan2(wRot[1, 0], wRot[0, 0]) * 180.0 / Math.PI;
                    }
                    double eyeDx = points[45].X - points[36].X;
                    double eyeDy = points[45].Y - points[36].Y;
                    double mouthDx = points[54].X - points[48].X;
                    double mouthDy = points[54].Y - points[48].Y;
                    double eyeLen = Math.Sqrt(eyeDx * eyeDx + eyeDy * eyeDy);
                    double mouthLen = Math.Sqrt(mouthDx * mouthDx + mouthDy * mouthDy);

                    double sinEye = 0.0;
                    double sinMouth = 0.0;

                    // Centros promediados sobre varios puntos de la malla (antes:
                    // una sola punta de nariz y las esquinas de ojos/boca). El
                    // yaw 2D amplifica mucho el ruido de 1 punto: ~0,5 px de
                    // temblor ya son ~1,6 grados. Las distancias (eyeLen/mouthLen)
                    // se dejan en las esquinas para no cambiar la calibracion.
                    double eyeCenterX = 0, mouthCenterX = 0, noseCenterX = 0;

                    for (var k = 36; k <= 47; k++) eyeCenterX += points[k].X;
                    for (var k = 48; k <= 67; k++) mouthCenterX += points[k].X;
                    for (var k = 30; k <= 35; k++) noseCenterX += points[k].X;

                    eyeCenterX /= 12.0;
                    mouthCenterX /= 20.0;
                    noseCenterX /= 6.0;

                    if (eyeLen > 5)
                    {
                        double noseEye = (noseCenterX - eyeCenterX) / eyeLen;
                        sinEye = -noseEye / (135.0 / 450.0);
                    }

                    if (mouthLen > 5)
                    {
                        double noseMouth = (noseCenterX - mouthCenterX) / mouthLen;
                        sinMouth = -noseMouth / (125.0 / 300.0);
                    }

                    double sinYaw = (sinEye + sinMouth) / 2.0;
                    sinYaw = Clamp(sinYaw, -1.0, 1.0);

                    yaw = Math.Asin(sinYaw) * 180.0 / Math.PI;
                    pitch = UseZyx ? pitchZyx : pitchOld;
                    roll = Math.Atan2(r10, r00) * 180.0 / Math.PI;

                    if (Dump != null)
                    {
                        Dump.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "{0:F1};{1:F2};{2:F2};{3:F2};{4:F2};{5:F2};{6:F2}",
                            DateTime.UtcNow.Ticks / 10000.0, yawOld, pitchOld, roll, yawZyx, pitchZyx, roll));
                    }

                    // Calidad: error 3 px -> 1.0; 9 px -> 0.05.
                    LastQuality = Clamp((9.0 - LastReprojectionError) / 6.0, 0.05, 1.0);

                    x = tvec[0] / 10.0;
                    y = tvec[1] / 10.0;
                    z = tvec[2] / 10.0;

                    return true;
                }
            }
        }

        public bool TryEstimate(byte[] rgbx, out double x, out double y, out double z, out double yaw, out double pitch, out double roll)
        {
            x = 0;
            y = 0;
            z = 0;
            yaw = 0;
            pitch = 0;
            roll = 0;

            if (rgbx == null || rgbx.Length < _width * _height * 4)
                return false;

            for (var i = 0; i < _width * _height; i++)
            {
                int src = i * 4;

                _bgr[i * 3] = rgbx[src + 2];
                _bgr[i * 3 + 1] = rgbx[src + 1];
                _bgr[i * 3 + 2] = rgbx[src];
            }

            return TryEstimateBgr(_bgr, out x, out y, out z, out yaw, out pitch, out roll);
        }

        public bool TryEstimateBgr(byte[] bgr, out double x, out double y, out double z, out double yaw, out double pitch, out double roll)
        {
            x = 0;
            y = 0;
            z = 0;
            yaw = 0;
            pitch = 0;
            roll = 0;

            if (bgr == null || bgr.Length < _width * _height * 3)
                return false;

            var boosted = new byte[bgr.Length];

            for (var i = 0; i < bgr.Length; i++)
                boosted[i] = Boost(bgr[i]);

            using (var color = new Mat(_height, _width, MatType.CV_8UC3))
            using (var gray = new Mat())
            {
                System.Runtime.InteropServices.Marshal.Copy(boosted, 0, color.Data, boosted.Length);
                Cv2.CvtColor(color, gray, ColorConversionCodes.BGR2GRAY);

                return RunDetectionWithClahe(gray, 0, 0, 1.0, out x, out y, out z, out yaw, out pitch, out roll);
            }
        }

        /// <summary>Igual pero con una imagen en gris (infrarrojos del Kinect).</summary>
        public bool TryEstimateGray(byte[] gray8, out double x, out double y, out double z, out double yaw, out double pitch, out double roll)
        {
            x = 0;
            y = 0;
            z = 0;
            yaw = 0;
            pitch = 0;
            roll = 0;

            if (gray8 == null || gray8.Length < _width * _height)
                return false;

            using (var gray = new Mat(_height, _width, MatType.CV_8UC1))
            {
                System.Runtime.InteropServices.Marshal.Copy(gray8, 0, gray.Data, _width * _height);
                return RunDetectionWithClahe(gray, 0, 0, 1.0, out x, out y, out z, out yaw, out pitch, out roll);
            }
        }

        /// <summary>
        /// Deteccion sobre un recorte de la imagen (ROI) para gastar 4 veces menos
        /// pixeles: la ventana sigue a la cara y el resto se ignora.
        /// </summary>
        public bool TryEstimateGrayRoi(byte[] gray8, int roiX, int roiY, int roiWidth, int roiHeight,
            out double x, out double y, out double z, out double yaw, out double pitch, out double roll)
        {
            x = 0;
            y = 0;
            z = 0;
            yaw = 0;
            pitch = 0;
            roll = 0;

            if (gray8 == null || gray8.Length < _width * _height)
                return false;

            if (roiX < 0) roiX = 0;
            if (roiY < 0) roiY = 0;
            if (roiX + roiWidth > _width) roiWidth = _width - roiX;
            if (roiY + roiHeight > _height) roiHeight = _height - roiY;

            if (roiWidth < 80 || roiHeight < 80)
                return false;

            var crop = new byte[roiWidth * roiHeight];

            for (var row = 0; row < roiHeight; row++)
                Buffer.BlockCopy(gray8, (roiY + row) * _width + roiX, crop, row * roiWidth, roiWidth);

            using (var mat = new Mat(roiHeight, roiWidth, MatType.CV_8UC1))
            {
                System.Runtime.InteropServices.Marshal.Copy(crop, 0, mat.Data, crop.Length);

                // Si el recorte es grande se reduce antes de detectar: LBF y
                // Haar cuestan con el area de la imagen.
                double scale = 1.0;
                int maxSide = Math.Max(roiWidth, roiHeight);

                if (maxSide > 260)
                {
                    scale = 260.0 / maxSide;

                    using (var small = new Mat())
                    {
                        Cv2.Resize(mat, small, new Size(), scale, scale, InterpolationFlags.Linear);
                        return RunDetectionWithClahe(small, roiX, roiY, scale, out x, out y, out z, out yaw, out pitch, out roll);
                    }
                }

                return RunDetectionWithClahe(mat, roiX, roiY, 1.0, out x, out y, out z, out yaw, out pitch, out roll);
            }
        }

        /// <summary>
        /// Deteccion sobre una imagen normal (camara RGB), sin gamma ni CLAHE:
        /// el preprocesado de IR la estropearia.
        /// </summary>
        public bool TryEstimateGrayPlain(byte[] gray8, out double x, out double y, out double z, out double yaw, out double pitch, out double roll)
        {
            x = 0;
            y = 0;
            z = 0;
            yaw = 0;
            pitch = 0;
            roll = 0;

            if (gray8 == null || gray8.Length < _width * _height)
                return false;

            using (var gray = new Mat(_height, _width, MatType.CV_8UC1))
            {
                System.Runtime.InteropServices.Marshal.Copy(gray8, 0, gray.Data, _width * _height);
                return RunDetection(gray, 0, 0, 1.0, out x, out y, out z, out yaw, out pitch, out roll);
            }
        }
        private bool RunDetectionWithClahe(Mat gray, int offsetX, int offsetY, double scale,
            out double x, out double y, out double z, out double yaw, out double pitch, out double roll)
        {
            // El IR llega muy oscuro: se sube el contraste con gamma y CLAHE.
            using (var bright = new Mat())
            using (var clahe = Cv2.CreateCLAHE(4.0, new Size(8, 8)))
            using (var enhanced = new Mat())
            {
                Cv2.LUT(gray, GammaLut, bright);
                clahe.Apply(bright, enhanced);
                return RunDetection(enhanced, offsetX, offsetY, scale, out x, out y, out z, out yaw, out pitch, out roll);
            }
        }

        private static readonly byte[] GammaLut = BuildGammaLut(0.45);

        private static byte[] BuildGammaLut(double gamma)
        {
            var lut = new byte[256];

            for (var i = 0; i < 256; i++)
            {
                double value = Math.Pow(i / 255.0, gamma) * 255.0;

                if (value > 255) value = 255;
                if (value < 0) value = 0;

                lut[i] = (byte)value;
            }

            return lut;
        }

        private bool RunDetection(Mat gray, int offsetX, int offsetY, double scale, out double x, out double y, out double z, out double yaw, out double pitch, out double roll)
        {
            x = 0;
            y = 0;
            z = 0;
            yaw = 0;
            pitch = 0;
            roll = 0;

            LastDetectMs = 0;
            LastLbfMs = 0;
            LastPnpMs = 0;

            var sw = System.Diagnostics.Stopwatch.StartNew();

            Rect[] faces = _cascade.DetectMultiScale(
                gray,
                1.1,
                3,
                HaarDetectionTypes.ScaleImage,
                new Size(40, 40));

            if (faces == null || faces.Length == 0)
            {
                // En IR el detector es mas dificil: segunda pasada mas permisiva.
                faces = _cascade.DetectMultiScale(
                    gray,
                    1.05,
                    2,
                    HaarDetectionTypes.ScaleImage,
                    new Size(26, 26));
            }

            LastDetectMs = sw.Elapsed.TotalMilliseconds;

            if (faces == null || faces.Length == 0)
                return false;

            // Se queda con la cara mas grande (la persona esta cerca del sensor).
            Rect face = faces[0];

            foreach (Rect candidate in faces)
            {
                if (candidate.Width * candidate.Height > face.Width * face.Height)
                    face = candidate;
            }
            LastCenterX = offsetX + (face.X + face.Width / 2.0) / scale;
            LastCenterY = offsetY + (face.Y + face.Height / 2.0) / scale;
            LastFaceWidth = face.Width / scale;
            LastFaceRect = new Rect(
                (int)(face.X / scale) + offsetX,
                (int)(face.Y / scale) + offsetY,
                (int)(face.Width / scale),
                (int)(face.Height / scale));

            Point2f[][] landmarks;
            bool ok;

            sw.Restart();

            try
            {
                using (InputArray faceArray = InputArray.Create(faces, MatType.CV_32SC4))
                {
                    ok = _facemark.Fit(gray, faceArray, out landmarks);
                }
            }
            catch (Exception)
            {
                return false;
            }

            if (!ok || landmarks == null || landmarks.Length == 0 || landmarks[0] == null || landmarks[0].Length < 68)
                return false;

            LastLbfMs = sw.Elapsed.TotalMilliseconds;

            Point2f[] points = landmarks[0];

            // Puntos llevados a coordenadas del cuadro completo (para pintar la
            // malla y para solvePnP).
            var mapped = new Point2f[68];

            for (var i = 0; i < 68; i++)
                mapped[i] = new Point2f((float)(points[i].X / scale + offsetX), (float)(points[i].Y / scale + offsetY));

            LastPoints = mapped;

            // Centro de la malla tambien en IR (igual que en la ruta YuNet):
            // sin esto la traslacion X/Y usaba el centro de la caja o un
            // centro viejo de la deteccion RGB.
            if (mapped.Length >= 68)
            {
                LastMeshCenterX = (mapped[36].X + mapped[45].X + mapped[48].X + mapped[54].X) / 4.0;
                LastMeshCenterY = (mapped[36].Y + mapped[45].Y + mapped[48].Y + mapped[54].Y) / 4.0;
                HasMeshCenter = true;
            }

            var imagePoints = new Point2f[6];
            imagePoints[0] = mapped[30];
            imagePoints[1] = mapped[36];
            imagePoints[2] = mapped[45];
            imagePoints[3] = mapped[48];
            imagePoints[4] = mapped[54];
            imagePoints[5] = mapped[8];

            var rvec = new double[3];
            var tvec = new double[3];

            sw.Restart();
            Cv2.SolvePnP(
                ModelPoints,
                imagePoints,
                _camera,
                _distortion,
                ref rvec,
                ref tvec,
                false,
                SolvePnPMethod.Iterative);
            LastPnpMs = sw.Elapsed.TotalMilliseconds;

            double[,] rotation = RodriguesToMatrix(rvec);

            // Calidad igual que en YuNet: sin esto quedaba la de la ultima
            // deteccion RGB (o el 1.0 inicial) y el suavizado adaptativo
            // trabajaba con un dato viejo.
            LastReprojectionError = ReprojectionError(rotation, tvec, imagePoints);
            LastQuality = Clamp((9.0 - LastReprojectionError) / 6.0, 0.05, 1.0);

            double r00 = rotation[0, 0];
            double r02 = rotation[0, 2];
            double r10 = rotation[1, 0];
            double r12 = rotation[1, 2];
            double r22 = rotation[2, 2];

            if (UseZyx)
            {
                double r20 = rotation[2, 0];
                double r21 = rotation[2, 1];

                yaw = Math.Atan2(-r20, Math.Sqrt(r21 * r21 + r22 * r22)) * 180.0 / Math.PI;
                pitch = Math.Atan2(r21, r22) * 180.0 / Math.PI;
            }
            else
            {
                yaw = Math.Atan2(r02, r22) * 180.0 / Math.PI;
                pitch = Math.Asin(-Clamp(r12, -1.0, 1.0)) * 180.0 / Math.PI;
            }

            roll = Math.Atan2(r10, r00) * 180.0 / Math.PI;

            x = tvec[0] / 10.0;
            y = tvec[1] / 10.0;
            z = tvec[2] / 10.0;

            return true;
        }

        /// <summary>RMS del error de reproyeccion de los puntos del modelo (px).</summary>
        private double ReprojectionError(double[,] rotation, double[] tvec, Point2f[] imagePoints)
        {
            double fx = _camera[0, 0];
            double fy = _camera[1, 1];
            double cx = _camera[0, 2];
            double cy = _camera[1, 2];
            double sum = 0;

            for (var i = 0; i < ModelPoints.Length && i < imagePoints.Length; i++)
            {
                double px = ModelPoints[i].X;
                double py = ModelPoints[i].Y;
                double pz = ModelPoints[i].Z;

                double xc = rotation[0, 0] * px + rotation[0, 1] * py + rotation[0, 2] * pz + tvec[0];
                double yc = rotation[1, 0] * px + rotation[1, 1] * py + rotation[1, 2] * pz + tvec[1];
                double zc = rotation[2, 0] * px + rotation[2, 1] * py + rotation[2, 2] * pz + tvec[2];

                if (zc <= 1)
                    return 999;

                double u = fx * xc / zc + cx;
                double v = fy * yc / zc + cy;

                double dx = u - imagePoints[i].X;
                double dy = v - imagePoints[i].Y;
                sum += dx * dx + dy * dy;
            }

            return Math.Sqrt(sum / Math.Max(1, imagePoints.Length));
        }

        private static double[,] RodriguesToMatrix(double[] rotationVector)
        {
            double rx = rotationVector[0];
            double ry = rotationVector[1];
            double rz = rotationVector[2];

            double theta = Math.Sqrt(rx * rx + ry * ry + rz * rz);

            if (theta < 1e-9)
                return new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };

            double kx = rx / theta;
            double ky = ry / theta;
            double kz = rz / theta;

            double cos = Math.Cos(theta);
            double sin = Math.Sin(theta);
            double v = 1.0 - cos;

            var matrix = new double[3, 3];

            matrix[0, 0] = cos + kx * kx * v;
            matrix[0, 1] = kx * ky * v - kz * sin;
            matrix[0, 2] = kx * kz * v + ky * sin;

            matrix[1, 0] = ky * kx * v + kz * sin;
            matrix[1, 1] = cos + ky * ky * v;
            matrix[1, 2] = ky * kz * v - kx * sin;

            matrix[2, 0] = kz * kx * v - ky * sin;
            matrix[2, 1] = kz * ky * v + kx * sin;
            matrix[2, 2] = cos + kz * kz * v;

            return matrix;
        }

        private static byte Boost(byte value)
        {
            double normalized = value / 255.0;
            double boosted = Math.Pow(normalized, 0.55) * 255.0;

            if (boosted > 255) boosted = 255;
            if (boosted < 0) boosted = 0;

            return (byte)boosted;
        }

        private static double Clamp(double value, double min, double max)
        {
            return value < min ? min : (value > max ? max : value);
        }

        public void Dispose()
        {
            _cascade.Dispose();
            _facemark.Dispose();
        }
    }
}
