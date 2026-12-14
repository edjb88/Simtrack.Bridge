// Adaptador del Head Pose Database UPNA para MultiEval.
//
// Referencia: Ariz, Bengoechea, Villanueva, Cabeza, "Head pose database",
// Computer Vision and Image Understanding 148 (2016) 201-210. Licencia
// CC BY-NC-SA 4.0. Estructura local: User_01..User_10, cada uno con 12 videos
// user_NN_video_MM.mp4 (1280x720) y sus *_groundtruth2D.txt / *_groundtruth3D.txt.
//
// GT 3D por frame (*_groundtruth3D.txt, 300 filas): Tx Ty Tz (mm) y Roll Yaw
// Pitch (grados), poses ABSOLUTAS del head->camara. La variante *_zeroed son
// rotaciones relativas al primer frame y NO se usa aqui (evaluamos pose
// absoluta). El readme.txt del dataset confirma ese orden de columnas.
//
// Calibracion: Camera_parameters.mat esta dado para 1920x1080 (focales fx, fy).
// Los videos son 1280x720, asi que la focal se escala por height/1080 (mismo
// FOV). El pp real (658,381) y la distorsion NO se pueden inyectar en
// RgbHeadPose (asume centro optico + distorsion 0): es una limitacion del
// pipeline que se documenta, no del adaptador.

using System;
using System.Collections.Generic;
using System.IO;
using OpenCvSharp;

namespace Simtrack.MultiEval
{
    internal sealed class UpnaAdapter : IDatasetAdapter
    {
        // Focales de Camera_parameters.mat a 1920x1080 (px). Se escalan a la
        // resolucion real del video (1280x720 -> x2/3).
        private const double Fx1080 = 1391.845187;
        private const double Fy1080 = 1390.872135;
        private const double CalibHeight = 1080.0;

        public string Name { get { return "upna"; } }

        public List<string> EnumerateSequences(string root)
        {
            var list = new List<string>();
            if (!Directory.Exists(root)) return list;

            foreach (var userDir in Directory.GetDirectories(root))
            {
                string user = Path.GetFileName(userDir);
                if (!user.StartsWith("User_", StringComparison.OrdinalIgnoreCase)) continue;

                foreach (var video in Directory.GetFiles(userDir, "*.mp4"))
                {
                    string vname = Path.GetFileNameWithoutExtension(video);
                    list.Add(user + "/" + vname);
                }
            }

            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        public ISeqSession OpenSequence(string root, string seq)
        {
            // seq = "User_01/user_01_video_03"
            string[] parts = seq.Split('/');
            if (parts.Length != 2) return null;

            string userDir = Path.Combine(root, parts[0]);
            string baseName = parts[1];
            string videoPath = Path.Combine(userDir, baseName + ".mp4");
            string gtPath = Path.Combine(userDir, baseName + "_groundtruth3D.txt");
            if (!File.Exists(videoPath) || !File.Exists(gtPath)) return null;

            var cap = new VideoCapture(videoPath);
            if (!cap.IsOpened())
            {
                cap.Dispose();
                return null;
            }

            int width = (int)cap.FrameWidth;
            int height = (int)cap.FrameHeight;
            if (width <= 0 || height <= 0)
            {
                cap.Dispose();
                return null;
            }

            var gt = new List<GtPose>();
            foreach (var line in File.ReadLines(gtPath))
            {
                GtPose g;
                if (Program.TryParseGtLine(line, out g)) gt.Add(g);
            }

            double focal = (Fx1080 + Fy1080) / 2.0 * (height / CalibHeight);
            return new UpnaSession(seq, cap, width, height, focal, gt);
        }

        private sealed class UpnaSession : ISeqSession
        {
            private readonly VideoCapture _cap;
            private readonly List<GtPose> _gt;

            public string Label { get; private set; }
            public int Width { get; private set; }
            public int Height { get; private set; }
            public double Focal { get; private set; }
            public int FrameCount { get { return _gt.Count; } }

            public UpnaSession(string label, VideoCapture cap, int w, int h, double focal, List<GtPose> gt)
            {
                Label = label;
                _cap = cap;
                Width = w;
                Height = h;
                Focal = focal;
                _gt = gt;
            }

            public bool ReadFrame(Mat frame)
            {
                return _cap.Read(frame);
            }

            public bool TryGetGt(int i, out GtPose gt)
            {
                if (i >= 0 && i < _gt.Count)
                {
                    gt = _gt[i];
                    return true;
                }
                gt = default(GtPose);
                return false;
            }

            public void Dispose()
            {
                if (_cap != null) _cap.Dispose();
            }
        }
    }
}