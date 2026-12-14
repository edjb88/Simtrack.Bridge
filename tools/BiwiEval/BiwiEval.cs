// Evaluador del banco Biwi Kinect Head Pose Database (Paso 1 del plan).
//
// Ejecuta el pipeline REAL de pose del host (RgbHeadPose: YuNet + LBF 68 +
// solvePnP, mismas formulas de salida) sobre los frames RGB del dataset y los
// compara con el ground truth de cada frame. Metricas por eje: MAE, sesgo
// medio (firmado) y RMSE, mas % de deteccion por secuencia y global.
//
// Compilar con tools\Build-BiwiEval.ps1 (net48/csc, junto a RgbHeadPose.cs).
// No modifica el pipeline: solo consume su API publica.
//
// Uso:
//   BiwiEval.exe <carpeta hpdb> [opciones]
//     --out <csv>             CSV por frame (default: biwi_eval.csv)
//     --sequences 01,02,...   solo esas secuencias (default: todas)
//     --limit <n>             maximo de frames por secuencia (pruebas rapidas)
//     --haar <ruta>           cascade Haar (default: junto al exe o deps\lib)
//     --lbf <ruta>            modelo LBF
//     --yunet <ruta>          modelo YuNet
//     --gt-mode head2cam      GT tal cual (default)
//     --gt-mode cam2head      GT transpuesta (bandera de vuelta atras si el
//                             baseline revelara inversion de convencion)
//     --selftest              pruebas internas (matematica y parsers) y salir
//
// Convenciones y limites (ver PR y PRUEBAS.md seccion 0):
//  - El GT de Biwi es una rotacion 3x3 (head->camara, ~I de frente) y un
//    centro en mm (linea 4 del *_pose.txt). Los angulos GT se extraen con las
//    MISMAS formulas Euler que el pipeline usa para pitch/roll (ZYX), para
//    comparacion homogénea. No hay sustitucion silenciosa de convenciones:
//    si hiciera falta, --gt-mode cam2head lo documenta en la salida.
//  - El yaw de salida del pipeline es la formula 2D de produccion (desplazamiento
//    de nariz respecto a ojos/boca). Tambien se registra el yaw del PnP
//    (LastPnpYawDeg) como diagnostico adicional (insumo del Paso 3 del plan);
//    no se cambia nada en el pipeline.
//  - Frames en orden alfabetico por secuencia (igual que el loader de HF y que
//    el host); instancia nueva de RgbHeadPose por secuencia (arranque en frio).
//    El warm-start de 300 ms del PnP sigue activo porque offline los frames se
//    procesan mas rapido que 30 fps.
//  - HintX/HintY se emulan como en el host: centro de la ultima deteccion.
//  - Si YuNet no carga se aborta la secuencia (no se permite la caida
//    silenciosa al Haar que existe en el host).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using OpenCvSharp;
using Simtrack.Kinect;

namespace Simtrack.BiwiEval
{
    internal static class Program
    {
        // Mapa secuencia -> sujeto (identico al loader de HF datasets).
        private static readonly Dictionary<string, string> SubjectMap = new Dictionary<string, string>
        {
            { "01", "F01" }, { "02", "F02" }, { "03", "F03" }, { "04", "F04" },
            { "05", "F05" }, { "06", "F06" }, { "07", "M01" }, { "08", "M02" },
            { "09", "M03" }, { "10", "M04" }, { "11", "M05" }, { "12", "M06" },
            { "13", "M07" }, { "14", "M08" }, { "15", "F03" }, { "16", "M09" },
            { "17", "M10" }, { "18", "F05" }, { "19", "M11" }, { "20", "M12" },
            { "21", "F02" }, { "22", "M01" }, { "23", "M13" }, { "24", "M14" }
        };

        private static readonly AxisAcc TotYaw2d = new AxisAcc();
        private static readonly AxisAcc TotPitch = new AxisAcc();
        private static readonly AxisAcc TotRoll = new AxisAcc();
        private static readonly AxisAcc TotPnpYaw = new AxisAcc();
        private static int TotAttempted, TotDetected, TotCompared, TotGtFail, TotSkipped, TotSeqFail;

        private static int Main(string[] args)
        {
            string hpdb = null;
            string outFile = "biwi_eval.csv";
            string sequencesFilter = null;
            int limit = 0;
            string haarPath = null, lbfPath = null, yunetPath = null;
            bool gtCam2Head = false;
            bool selfTest = false;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--selftest") { selfTest = true; }
                else if (a == "--out" && i + 1 < args.Length) { outFile = args[++i]; }
                else if (a == "--sequences" && i + 1 < args.Length) { sequencesFilter = args[++i]; }
                else if (a == "--limit" && i + 1 < args.Length) { limit = int.Parse(args[++i], CultureInfo.InvariantCulture); }
                else if (a == "--haar" && i + 1 < args.Length) { haarPath = args[++i]; }
                else if (a == "--lbf" && i + 1 < args.Length) { lbfPath = args[++i]; }
                else if (a == "--yunet" && i + 1 < args.Length) { yunetPath = args[++i]; }
                else if (a == "--gt-mode" && i + 1 < args.Length)
                {
                    string m = args[++i];
                    if (m == "head2cam") { gtCam2Head = false; }
                    else if (m == "cam2head") { gtCam2Head = true; }
                    else { Console.Error.WriteLine("--gt-mode debe ser head2cam o cam2head"); return 2; }
                }
                else if (!a.StartsWith("--", StringComparison.Ordinal) && hpdb == null) { hpdb = a; }
                else { Console.Error.WriteLine("Argumento no reconocido: " + a); return 2; }
            }

            if (selfTest) { return SelfTest(); }

            if (hpdb == null || !Directory.Exists(hpdb))
            {
                Console.Error.WriteLine("Uso: BiwiEval.exe <carpeta hpdb> [--out csv] [--sequences 01,02] [--limit n] [--selftest]");
                Console.Error.WriteLine("Ejecuta tools\\Get-Biwi.ps1 para descargar/verificar el banco Biwi.");
                return 2;
            }

            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string repoLib = Path.GetFullPath(Path.Combine(exeDir, @"..\..\Simtrack.Kinect", "deps", "lib"));
            haarPath = ResolveModel(haarPath, exeDir, repoLib, "haarcascade_frontalface_default.xml");
            lbfPath = ResolveModel(lbfPath, exeDir, repoLib, "lbfmodel.yaml");
            yunetPath = ResolveModel(yunetPath, exeDir, repoLib, "face_detection_yunet_2023mar.onnx");

            if (haarPath == null || lbfPath == null || yunetPath == null)
            {
                Console.Error.WriteLine("Faltan modelos ( Haar/LBF/YuNet ). Ejecuta tools\\Get-Deps.ps1 o pasa --haar/--lbf/--yunet.");
                return 2;
            }

            var seqNames = new List<string>();
            foreach (string d in Directory.GetDirectories(hpdb))
            {
                string name = Path.GetFileName(d);
                if (name.Length == 2 && char.IsDigit(name[0]) && char.IsDigit(name[1]))
                {
                    seqNames.Add(name);
                }
            }
            seqNames.Sort(StringComparer.Ordinal);

            if (seqNames.Count == 0)
            {
                Console.Error.WriteLine("En " + hpdb + " no hay secuencias NN/ (01..24). Ejecuta tools\\Get-Biwi.ps1.");
                return 2;
            }

            var filter = new HashSet<string>(StringComparer.Ordinal);
            if (sequencesFilter != null)
            {
                foreach (string s in sequencesFilter.Split(','))
                {
                    filter.Add(s.Trim());
                }
            }

            if (filter.Count > 0)
            {
                bool any = false;
                foreach (string seq in seqNames)
                {
                    if (filter.Contains(seq)) { any = true; break; }
                }

                if (!any)
                {
                    Console.Error.WriteLine("--sequences no coincide con ninguna secuencia disponible (01-24).");
                    return 2;
                }
            }

            Console.WriteLine("BiwiEval — banco Biwi Kinect Head Pose (Paso 1 del plan)");
            Console.WriteLine("hpdb:    " + Path.GetFullPath(hpdb));
            Console.WriteLine("haar:    " + haarPath);
            Console.WriteLine("lbf:     " + lbfPath);
            Console.WriteLine("yunet:   " + yunetPath);
            Console.WriteLine("GT mode: " + (gtCam2Head ? "cam2head (rotacion GT transpuesta)" : "head2cam (rotacion GT tal cual)"));
            Console.WriteLine();

            bool allOk = true;
            using (var csv = new StreamWriter(outFile, false, new UTF8Encoding(false)))
            {
                csv.WriteLine("sequence;subject;frame;name;detected;gt_ok;gt_yaw;gt_pitch;gt_roll;est_yaw2d;est_pnp_yaw;est_pitch;est_roll;err_yaw2d;err_pitch;err_roll;err_pnp_yaw;quality;reproj_px;z_cm");

                foreach (string seq in seqNames)
                {
                    if (filter.Count > 0 && !filter.Contains(seq)) { continue; }

                    bool ok = RunSequence(Path.Combine(hpdb, seq), seq, haarPath, lbfPath, yunetPath, limit, gtCam2Head, csv);
                    if (!ok) { allOk = false; }
                }
            }

            Console.WriteLine();
            Console.WriteLine("=== GLOBAL ===");
            Console.WriteLine("Secuencias con error: " + TotSeqFail + " | frames intentados: " + TotAttempted +
                              " | detectados: " + TotDetected + " (" + Pct(TotDetected, TotAttempted) + ")" +
                              " | comparados con GT: " + TotCompared +
                              " | GT ilegibles: " + TotGtFail + " | omitidos por tamano: " + TotSkipped);
            PrintAxis("yaw 2D (salida)", TotYaw2d);
            PrintAxis("pitch (salida)", TotPitch);
            PrintAxis("roll (salida)", TotRoll);
            PrintAxis("yaw PnP (diag)", TotPnpYaw);
            Console.WriteLine();
            Console.WriteLine("CSV por frame: " + Path.GetFullPath(outFile));

            return allOk && TotGtFail == 0 ? 0 : 1;
        }

        private static bool RunSequence(string seqDir, string seq, string haar, string lbf, string yunet, int limit, bool cam2head, StreamWriter csv)
        {
            string subject;
            SubjectMap.TryGetValue(seq, out subject);
            if (subject == null) { subject = "?"; }

            string[] frames = Directory.GetFiles(seqDir, "*.png");
            Array.Sort(frames, StringComparer.Ordinal);
            string[] poses = Directory.GetFiles(seqDir, "*_pose.txt");
            Array.Sort(poses, StringComparer.Ordinal);

            if (frames.Length == 0)
            {
                Console.Error.WriteLine("Seq " + seq + ": sin frames PNG.");
                TotSeqFail++;
                return false;
            }

            if (frames.Length != poses.Length)
            {
                Console.Error.WriteLine(string.Format("Seq {0}: {1} PNG pero {2} pose.txt; no se pueden emparejar.", seq, frames.Length, poses.Length));
                TotSeqFail++;
                return false;
            }

            // Focal del rgb.cal (linea 0, columna 0 = fx). Biwi: 517.679.
            double focal = 533.0;
            string calPath = Path.Combine(seqDir, "rgb.cal");
            if (File.Exists(calPath))
            {
                string[] cal = File.ReadAllLines(calPath);
                if (cal.Length > 0)
                {
                    string[] parts = cal[0].Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    double f;
                    if (parts.Length > 0 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out f) && f > 200 && f < 2000)
                    {
                        focal = f;
                    }
                }
            }
            else
            {
                Console.Error.WriteLine("Seq " + seq + ": falta rgb.cal; se usa focal 533 por defecto.");
            }

            int n = frames.Length;
            if (limit > 0 && limit < n) { n = limit; }

            var yaw2d = new AxisAcc();
            var pitchA = new AxisAcc();
            var rollA = new AxisAcc();
            var pnpA = new AxisAcc();
            int detected = 0, gtFail = 0, skipped = 0, attempted = 0;

            using (var pose = new RgbHeadPose(haar, lbf, 640, 480))
            {
                pose.SetFocal(focal);
                pose.EnableYuNet(yunet);

                if (!pose.YuNetEnabled)
                {
                    Console.Error.WriteLine("Seq " + seq + ": YuNet no cargo (" + yunet + "). Se aborta la secuencia (no se permite caida silenciosa a Haar).");
                    TotSeqFail++;
                    return false;
                }

                for (int i = 0; i < n; i++)
                {
                    using (var img = Cv2.ImRead(frames[i], ImreadModes.Color))
                    {
                        if (img.Empty() || img.Width != 640 || img.Height != 480)
                        {
                            skipped++;
                            TotSkipped++;
                            continue;
                        }

                        byte[] bgr = new byte[bgrLen(img)];
                        Marshal.Copy(img.Data, bgr, 0, bgr.Length);

                        double x, y, z, ey, ep, er;
                        bool ok = pose.TryEstimateYuNet(bgr, out x, out y, out z, out ey, out ep, out er);

                        double[,] gr;
                        double[] gc;
                        bool gtOk = TryParsePoseFile(poses[i], out gr, out gc);
                        double gYaw = double.NaN, gPitch = double.NaN, gRoll = double.NaN;
                        if (gtOk)
                        {
                            if (cam2head) { gr = Transpose(gr); }
                            ExtractEuler(gr, out gYaw, out gPitch, out gRoll);
                        }
                        else { gtFail++; }

                        attempted++;
                        TotAttempted++;

                        if (ok)
                        {
                            detected++;
                            TotDetected++;
                            // Igual que el host: el hint es el centro de la ultima deteccion.
                            pose.HintX = pose.LastCenterX;
                            pose.HintY = pose.LastCenterY;
                        }

                        double eYaw = double.NaN, ePitch = double.NaN, eRoll = double.NaN, ePnp = double.NaN;
                        if (ok && gtOk)
                        {
                            eYaw = WrapDeg(ey - gYaw);
                            ePitch = WrapDeg(ep - gPitch);
                            eRoll = WrapDeg(er - gRoll);
                            ePnp = WrapDeg(pose.LastPnpYawDeg - gYaw);

                            yaw2d.Add(eYaw);
                            pitchA.Add(ePitch);
                            rollA.Add(eRoll);
                            pnpA.Add(ePnp);
                            TotYaw2d.Add(eYaw);
                            TotPitch.Add(ePitch);
                            TotRoll.Add(eRoll);
                            TotPnpYaw.Add(ePnp);
                            TotCompared++;
                        }

                        csv.WriteLine(string.Join(";", new string[]
                        {
                            seq, subject,
                            i.ToString(CultureInfo.InvariantCulture),
                            Path.GetFileName(frames[i]),
                            ok ? "1" : "0",
                            gtOk ? "1" : "0",
                            Fmt(gYaw), Fmt(gPitch), Fmt(gRoll),
                            ok ? Fmt(ey) : string.Empty,
                            ok ? Fmt(pose.LastPnpYawDeg) : string.Empty,
                            ok ? Fmt(ep) : string.Empty,
                            ok ? Fmt(er) : string.Empty,
                            Fmt(eYaw), Fmt(ePitch), Fmt(eRoll), Fmt(ePnp),
                            ok ? Fmt(pose.LastQuality) : string.Empty,
                            ok ? Fmt(pose.LastReprojectionError) : string.Empty,
                            ok ? Fmt(z) : string.Empty
                        }));
                    }
                }
            }

            if (gtFail > 0)
            {
                Console.Error.WriteLine("Seq " + seq + ": " + gtFail + " pose.txt ilegibles.");
                TotGtFail += gtFail;
            }

            Console.WriteLine(string.Format(
                "Seq {0} ({1}): focal {2:F1} | intentados {3}, detectados {4} ({5}), GT ok {6}, omitidos {7} | yaw2d MAE {8} sesgo {9} | pitch MAE {10} sesgo {11} | roll MAE {12} sesgo {13} | pnpYaw MAE {14} sesgo {15}",
                seq, subject, focal,
                attempted, detected, Pct(detected, attempted), attempted - gtFail - skipped, skipped,
                Fmt(yaw2d.Mae), Fmt(yaw2d.Bias),
                Fmt(pitchA.Mae), Fmt(pitchA.Bias),
                Fmt(rollA.Mae), Fmt(rollA.Bias),
                Fmt(pnpA.Mae), Fmt(pnpA.Bias)));

            return true;
        }

        // --- math y parsers -------------------------------------------------

        // Mismas formulas Euler que RgbHeadPose usa para pitch/roll (ZYX):
        // yaw = atan2(-r20, sqrt(r21^2 + r22^2)), pitch = atan2(r21, r22),
        // roll = atan2(r10, r00). Aplicadas a la rotacion GT para comparacion
        // homogénea con la salida del pipeline.
        private static void ExtractEuler(double[,] r, out double yaw, out double pitch, out double roll)
        {
            double r20 = r[2, 0], r21 = r[2, 1], r22 = r[2, 2];
            double r10 = r[1, 0], r00 = r[0, 0];
            yaw = Math.Atan2(-r20, Math.Sqrt(r21 * r21 + r22 * r22)) * 180.0 / Math.PI;
            pitch = Math.Atan2(r21, r22) * 180.0 / Math.PI;
            roll = Math.Atan2(r10, r00) * 180.0 / Math.PI;
        }

        private static double WrapDeg(double d)
        {
            d = d % 360.0;
            if (d > 180.0) { d -= 360.0; }
            if (d < -180.0) { d += 360.0; }
            return d;
        }

        private static double[,] Transpose(double[,] m)
        {
            var t = new double[3, 3];
            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    t[i, j] = m[j, i];
                }
            }
            return t;
        }

        // *_pose.txt: lineas 0-2 = rotacion 3x3, linea 4 = centro xyz (mm).
        private static bool TryParsePoseFile(string path, out double[,] r, out double[] center)
        {
            r = null;
            center = null;

            string[] lines;
            try { lines = File.ReadAllLines(path); }
            catch { return false; }

            if (lines.Length < 5) { return false; }

            var m = new double[3, 3];
            for (int i = 0; i < 3; i++)
            {
                string[] parts = lines[i].Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) { return false; }
                for (int j = 0; j < 3; j++)
                {
                    double v;
                    if (!double.TryParse(parts[j], NumberStyles.Float, CultureInfo.InvariantCulture, out v)) { return false; }
                    m[i, j] = v;
                }
            }

            string[] cparts = lines[4].Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (cparts.Length < 3) { return false; }

            var c = new double[3];
            for (int j = 0; j < 3; j++)
            {
                double v;
                if (!double.TryParse(cparts[j], NumberStyles.Float, CultureInfo.InvariantCulture, out v)) { return false; }
                c[j] = v;
            }

            r = m;
            center = c;
            return true;
        }

        // --- selftest -------------------------------------------------------

        private static int SelfTest()
        {
            int failures = 0;
            double y, p, r;

            // 1. Identidad -> 0, 0, 0
            double[,] id = { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            ExtractEuler(id, out y, out p, out r);
            failures += Check("identidad yaw", y, 0.0);
            failures += Check("identidad pitch", p, 0.0);
            failures += Check("identidad roll", r, 0.0);

            // 2. Ry(30)*Rx(15) -> yaw 30, pitch 15, roll 0 (verificado a mano)
            double ca = Math.Cos(30.0 * Math.PI / 180.0), sa = Math.Sin(30.0 * Math.PI / 180.0);
            double cb = Math.Cos(15.0 * Math.PI / 180.0), sb = Math.Sin(15.0 * Math.PI / 180.0);
            double[,] ryp = { { ca, sa * sb, sa * cb }, { 0.0, cb, -sb }, { -sa, ca * sb, ca * cb } };
            ExtractEuler(ryp, out y, out p, out r);
            failures += Check("Ry30Rx15 yaw", y, 30.0);
            failures += Check("Ry30Rx15 pitch", p, 15.0);
            failures += Check("Ry30Rx15 roll", r, 0.0);

            // 3. Wrap a [-180, 180)
            failures += Check("wrap 190", WrapDeg(190.0), -170.0);
            failures += Check("wrap -190", WrapDeg(-190.0), 170.0);
            failures += Check("wrap 370", WrapDeg(370.0), 10.0);
            failures += Check("wrap -370", WrapDeg(-370.0), -10.0);

            // 4. Parseo de *_pose.txt (fichero temporal, valores reales del README de HF)
            string tmp = Path.Combine(Path.GetTempPath(), "biwi_eval_selftest_pose.txt");
            File.WriteAllLines(tmp, new string[]
            {
                "0.980639 0.109899 0.162077",
                "-0.11023 0.993882 -0.00697376",
                "-0.161851 -0.011027 0.986754",
                "0 0 0",
                "43.4019 -30.7038 906.864"
            });

            double[,] gr;
            double[] gc;
            bool ok = TryParsePoseFile(tmp, out gr, out gc);
            failures += CheckOk("parse pose.txt", ok);
            if (ok)
            {
                failures += Check("parse r00", gr[0, 0], 0.980639);
                failures += Check("parse r21", gr[2, 1], -0.011027);
                failures += Check("parse center z", gc[2], 906.864);
            }
            File.Delete(tmp);

            // 5. Pose.txt corrupto -> false (no lanza)
            File.WriteAllLines(tmp, new string[] { "basura" });
            ok = TryParsePoseFile(tmp, out gr, out gc);
            failures += CheckOk("pose.txt corrupto rechazado", !ok);
            File.Delete(tmp);

            Console.WriteLine(failures == 0 ? "SELFTEST OK" : "SELFTEST FALLOS: " + failures);
            return failures == 0 ? 0 : 1;
        }

        private static int Check(string name, double got, double want)
        {
            bool ok = Math.Abs(got - want) < 1e-6;
            Console.WriteLine((ok ? "  [OK]    " : "  [FALLO] ") + name + ": obtenido " +
                              got.ToString("F6", CultureInfo.InvariantCulture) + ", esperado " +
                              want.ToString("F6", CultureInfo.InvariantCulture));
            return ok ? 0 : 1;
        }

        private static int CheckOk(string name, bool ok)
        {
            Console.WriteLine((ok ? "  [OK]    " : "  [FALLO] ") + name);
            return ok ? 0 : 1;
        }

        // --- helpers --------------------------------------------------------

        private static int bgrLen(Mat img)
        {
            return img.Width * img.Height * 3;
        }

        private static string ResolveModel(string explicitPath, string exeDir, string repoLib, string fileName)
        {
            if (explicitPath != null)
            {
                return File.Exists(explicitPath) ? explicitPath : null;
            }

            string[] candidates =
            {
                Path.Combine(exeDir, fileName),
                Path.Combine(repoLib, fileName),
                Path.Combine(Environment.CurrentDirectory, fileName),
                Path.Combine(Environment.CurrentDirectory, "Simtrack.Kinect", "deps", "lib", fileName)
            };

            foreach (string c in candidates)
            {
                if (File.Exists(c)) { return c; }
            }

            return null;
        }

        private static string Fmt(double v)
        {
            return double.IsNaN(v) ? string.Empty : v.ToString("F3", CultureInfo.InvariantCulture);
        }

        private static string Pct(int part, int total)
        {
            return total == 0 ? "n/a" : (100.0 * part / total).ToString("F1", CultureInfo.InvariantCulture) + "%";
        }

        private static void PrintAxis(string name, AxisAcc a)
        {
            Console.WriteLine(string.Format("{0,-18} n={1,-6} MAE {2,7}  sesgo {3,7}  RMSE {4,7}",
                name, a.N, Fmt(a.Mae), Fmt(a.Bias), Fmt(a.Rmse)));
        }

        private sealed class AxisAcc
        {
            public double SumAbs;
            public double SumSigned;
            public double SumSq;
            public int N;

            public void Add(double e)
            {
                SumAbs += Math.Abs(e);
                SumSigned += e;
                SumSq += e * e;
                N++;
            }

            public double Mae { get { return N == 0 ? double.NaN : SumAbs / N; } }
            public double Bias { get { return N == 0 ? double.NaN : SumSigned / N; } }
            public double Rmse { get { return N == 0 ? double.NaN : Math.Sqrt(SumSq / N); } }
        }
    }
}