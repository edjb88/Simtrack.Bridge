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
        public double LastPitchGeo { get; private set; }
        private const int YunetWidth = 416;
        private const int YunetHeight = 312;
        private readonly int _width;
        private readonly int _height;
        private readonly byte[] _bgr;
        private readonly double[,] _camera;
        private readonly double[] _distortion;

        public static bool Debug;

        public double LastCenterX { get; private set; }
        public double LastCenterY { get; private set; }
        public double LastFaceWidth { get; private set; }
        public Point2f[] LastPoints { get; private set; }
        public Rect LastFaceRect { get; private set; }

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
                Debug = Debug;
                Console.WriteLine("YuNet: cargado.");
            }
            catch (Exception ex)
            {
                _yunet = null;
                Console.WriteLine("YuNet no disponible: " + ex.Message);
            }
        }

        public bool YuNetEnabled { get { return _yunet != null; } }

        /// <summary>Deteccion con YuNet sobre imagen BGR (RGB de libfreenect ya convertida).</summary>
        public bool TryEstimateYuNet(byte[] bgr, out double x, out double y, out double z, out double yaw, out double pitch, out double roll)
        {
            x = 0;
            y = 0;
            z = 0;
            yaw = 0;
            pitch = 0;
            roll = 0;

            if (_yunet == null || bgr == null || bgr.Length < _width * _height * 3)
                return false;

            using (var img = new Mat(_height, _width, MatType.CV_8UC3))
            using (var small = new Mat())
            using (var faces = new Mat())
            {
                System.Runtime.InteropServices.Marshal.Copy(bgr, 0, img.Data, _width * _height * 3);
                Cv2.Resize(img, small, new Size(YunetWidth, YunetHeight), 0, 0, InterpolationFlags.Linear);
                _yunet.Detect(small, faces);

                if (faces.Rows < 1 || faces.Cols < 15)
                    return false;

                byte[] raw = new byte[faces.Rows * faces.Cols * 4];
                System.Runtime.InteropServices.Marshal.Copy(faces.Data, raw, 0, raw.Length);

                int best = -1;
                double bestArea = 0;

                for (var r = 0; r < faces.Rows; r++)
                {
                    double w = BitConverter.ToSingle(raw, (r * faces.Cols + 2) * 4);
                    double h = BitConverter.ToSingle(raw, (r * faces.Cols + 3) * 4);
                    double area = w * h;

                    if (area > bestArea)
                    {
                        bestArea = area;
                        best = r;
                    }
                }

                if (best < 0)
                    return false;

                double scaleX = _width / (double)YunetWidth;
                double scaleY = _height / (double)YunetHeight;

                int bx = (int)(BitConverter.ToSingle(raw, (best * faces.Cols + 0) * 4) * scaleX);
                int by = (int)(BitConverter.ToSingle(raw, (best * faces.Cols + 1) * 4) * scaleY);
                int bw = (int)(BitConverter.ToSingle(raw, (best * faces.Cols + 2) * 4) * scaleX);
                int bh = (int)(BitConverter.ToSingle(raw, (best * faces.Cols + 3) * 4) * scaleY);

                bx = Math.Max(0, bx);
                by = Math.Max(0, by);
                bw = Math.Min(_width - bx, bw);
                bh = Math.Min(_height - by, bh);

                if (bw < 40 || bh < 40)
                    return false;

                using (var gray = new Mat())
                {
                    Cv2.CvtColor(img, gray, ColorConversionCodes.BGR2GRAY);

                    var facesArray = new Rect[] { new Rect(bx, by, bw, bh) };
                    Point2f[][] landmarks;
                    bool ok;

                    using (InputArray faceArray = InputArray.Create(facesArray, MatType.CV_32SC4))
                    {
                        ok = _facemark.Fit(gray, faceArray, out landmarks);
                    }

                    if (!ok || landmarks == null || landmarks.Length == 0 || landmarks[0] == null || landmarks[0].Length < 68)
                        return false;

                    Point2f[] points = landmarks[0];
                    LastPoints = points;
                    LastFaceRect = new Rect(bx, by, bw, bh);
                    LastCenterX = bx + bw / 2.0;
                    LastCenterY = by + bh / 2.0;
                    LastFaceWidth = bw;

                    var imagePoints = new Point2f[6];
                    imagePoints[0] = points[30];
                    imagePoints[1] = points[36];
                    imagePoints[2] = points[45];
                    imagePoints[3] = points[48];
                    imagePoints[4] = points[54];
                    imagePoints[5] = points[8];

                    var rvec = new double[3];
                    var tvec = new double[3];

                    Cv2.SolvePnP(ModelPoints, imagePoints, _camera, _distortion, ref rvec, ref tvec, false, SolvePnPMethod.Iterative);

                    double[,] rotation = RodriguesToMatrix(rvec);

                    double r00 = rotation[0, 0];
                    double r02 = rotation[0, 2];
                    double r10 = rotation[1, 0];
                    double r12 = rotation[1, 2];
                    double r22 = rotation[2, 2];

                    yaw = Math.Atan2(r02, r22) * 180.0 / Math.PI;
                    pitch = Math.Asin(-Clamp(r12, -1.0, 1.0)) * 180.0 / Math.PI;
                    roll = Math.Atan2(r10, r00) * 180.0 / Math.PI;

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

            if (Debug)
                Console.WriteLine("Haar caras: " + (faces == null ? 0 : faces.Length));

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

            Point2f[] points = landmarks[0];

            // Puntos llevados a coordenadas del cuadro completo (para pintar la
            // malla y para solvePnP).
            var mapped = new Point2f[68];

            for (var i = 0; i < 68; i++)
                mapped[i] = new Point2f((float)(points[i].X / scale + offsetX), (float)(points[i].Y / scale + offsetY));

            LastPoints = mapped;

            var imagePoints = new Point2f[6];
            imagePoints[0] = mapped[30];
            imagePoints[1] = mapped[36];
            imagePoints[2] = mapped[45];
            imagePoints[3] = mapped[48];
            imagePoints[4] = mapped[54];
            imagePoints[5] = mapped[8];

            var rvec = new double[3];
            var tvec = new double[3];

            Cv2.SolvePnP(
                ModelPoints,
                imagePoints,
                _camera,
                _distortion,
                ref rvec,
                ref tvec,
                false,
                SolvePnPMethod.Iterative);

            double[,] rotation = RodriguesToMatrix(rvec);

            double r00 = rotation[0, 0];
            double r02 = rotation[0, 2];
            double r10 = rotation[1, 0];
            double r12 = rotation[1, 2];
            double r22 = rotation[2, 2];

            yaw = Math.Atan2(r02, r22) * 180.0 / Math.PI;
            pitch = Math.Asin(-Clamp(r12, -1.0, 1.0)) * 180.0 / Math.PI;
            roll = Math.Atan2(r10, r00) * 180.0 / Math.PI;

            x = tvec[0] / 10.0;
            y = tvec[1] / 10.0;
            z = tvec[2] / 10.0;

            return true;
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
