// Evaluador multi-dataset de head pose (banco UPNA + Pandora + DAD-3DHeads).
//
// Ejecuta el pipeline REAL de pose del host (RgbHeadPose: YuNet + LBF 68 +
// solvePnP, mismas formulas de salida) sobre los frames de cada dataset y los
// compara con su ground truth. Metricas por eje: MAE, sesgo medio (firmado) y
// RMSE, mas % de deteccion global y por secuencia.
//
// Diseno: un IDatasetAdapter por dataset (UPNA ya; Pandora y DAD-3DHeads
// despues). El motor (EvaluateSequence) es compartido y solo consume la API
// publica de RgbHeadPose: NO lo modifica. Anadir un dataset = anadir un
// adaptador + una linea en el switch de --dataset, sin tocar el motor.
//
// Compilar con tools\Build-MultiEval.ps1 (net48/csc, junto a RgbHeadPose.cs).
//
// Uso:
//   MultiEval.exe --dataset upna <carpeta_raiz_UPNA> [opciones]
//     --dataset <nombre>       upna (por ahora; pandora/dad3dheads despues)
//     --out <csv>              CSV por frame (default: multi_eval.csv)
//     --sequences <ids>        solo esas secuencias, separadas por coma
//     --limit <n>              maximo de frames por secuencia (pruebas rapidas)
//     --focal <px>             sobrescribe la focal del adaptador
//     --haar <ruta>            cascade Haar (default: junto al exe o deps\lib)
//     --lbf <ruta>             modelo LBF
//     --yunet <ruta>           modelo YuNet
//     --selftest               pruebas internas (matematica y parsers) y salir
//
// Convenciones y limites (importante; ver PR y PRUEBAS.md):
//  - El pipeline de produccion da yaw con la formula 2D (desplazamiento de la
//    nariz respecto a ojos/boca), y pitch/roll del PnP (descomposicion ZYX).
//    El GT 3D de UPNA da, por frame, Tx Ty Tz (mm) y Roll Yaw Pitch (grados),
//    columnas 4-6 de *_groundtruth3D.txt (poses ABSOLUTAS; la variante
//    *_zeroed son rotaciones relativas al primer frame y NO se usa aqui).
//  - Mapeo "natural": pipeline yaw<->GT Yaw, pitch<->GT Pitch, roll<->GT Roll.
//    VALIDADO con baseline UPNA (rotaciones de hasta ~+-35 grados): MAE 2-7
//    grados por eje y sesgo global ~0, asi que la convencion natural es la
//    correcta y NO hace falta un flag de sustitucion. Los sesgos por secuencia
//    (~6 grados, se cancelan entre videos) son del registro (posicion de
//    cabeza + aprox. pp=centro y distorsion 0), no de convencion. Si un futuro
//    dataset exigiera otra convencion, se anade un flag aqui (como --gt-mode en
//    BiwiEval) y se documenta, no se cambia en silencio.
//  - La traslacion del pipeline (x/y/z = tvec/10, escala del modelo generico de
//    6 puntos) NO es comparable en mm con el Tx/Ty/Tz de UPNA: se registran
//    crudos en el CSV como diagnostico, sin metrica de error de traslacion.
//  - RgbHeadPose asume centro optico en el centro de la imagen y distorsion 0.
//    UPNA tiene pp=(658,381) y distorsion real en 720p (focal ~927.6): son
//    limitaciones del PIPELINE (no del evaluador) que sesgan ligeramente el
//    error. Se documentan; el evaluador mide el pipeline tal cual existe.
//  - Frames en orden secuencial; instancia nueva de RgbHeadPose por secuencia
//    (arranque en frio, igual que BiwiEval). HintX/HintY se emulan como en el
//    host: centro de la ultima deteccion.
//  - Si YuNet no carga se aborta la secuencia (no se permite la caida a Haar).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using OpenCvSharp;
using Simtrack.Kinect;

namespace Simtrack.MultiEval
{
    // --- modelos de datos --------------------------------------------------

    // Ground truth de un frame: traslacion (mm) y rotacion (grados).
    internal struct GtPose
    {
        public bool Ok;
        public double Tx, Ty, Tz;        // mm
        public double Roll, Yaw, Pitch;  // grados
    }

    // Acceso secuencial a los frames + GT de una secuencia.
    internal interface ISeqSession : IDisposable
    {
        string Label { get; }        // p.ej. "User_01/user_01_video_03"
        int Width { get; }
        int Height { get; }
        double Focal { get; }        // focal efectiva (px) para SetFocal
        int FrameCount { get; }      // frames con GT disponibles
        bool ReadFrame(Mat frame);   // lee el siguiente frame BGR; false si acabo
        bool TryGetGt(int i, out GtPose gt);  // GT del frame i (orden de ReadFrame)
    }

    // Fabrica de sesiones + metadatos de un dataset.
    internal interface IDatasetAdapter
    {
        string Name { get; }
        List<string> EnumerateSequences(string root);
        ISeqSession OpenSequence(string root, string seq);
    }

    // Acumulador de error por eje (MAE, sesgo firmado, RMSE).
    // CLASE (no struct) a proposito: los acumuladores se comparten por referencia
    // entre el bucle y los totales; con struct las copias por valor descartaban
    // la mutacion (los totales quedaban a 0).
    internal class AxisAcc
    {
        public double SumAbs, SumSigned, SumSq;
        public int N;

        public void Add(double e)
        {
            if (double.IsNaN(e) || double.IsInfinity(e)) return;
            SumAbs += Math.Abs(e);
            SumSigned += e;
            SumSq += e * e;
            N++;
        }

        public double Mae { get { return N == 0 ? double.NaN : SumAbs / N; } }
        public double Bias { get { return N == 0 ? double.NaN : SumSigned / N; } }
        public double Rmse { get { return N == 0 ? double.NaN : Math.Sqrt(SumSq / N); } }
    }

    internal sealed class Totals
    {
        public readonly AxisAcc Yaw = new AxisAcc();
        public readonly AxisAcc Pitch = new AxisAcc();
        public readonly AxisAcc Roll = new AxisAcc();
        public readonly AxisAcc Pnp = new AxisAcc();
        public int Detected;
        public int Attempted;
    }

    // --- programa ----------------------------------------------------------

    internal static class Program
    {
        private static int Main(string[] args)
        {
            string dataset = null;
            string root = null;
            string outCsv = "multi_eval.csv";
            var seqFilter = new List<string>();
            int limit = 0;
            double focalOverride = double.NaN;
            string haar = null, lbf = null, yunet = null;
            bool selftest = false;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--selftest") { selftest = true; continue; }
                if (a == "--dataset" && i + 1 < args.Length) { dataset = args[++i]; continue; }
                if (a == "--out" && i + 1 < args.Length) { outCsv = args[++i]; continue; }
                if (a == "--sequences" && i + 1 < args.Length) { seqFilter.AddRange(args[++i].Split(',')); continue; }
                if (a == "--limit" && i + 1 < args.Length) { limit = ParseInt(args[++i]); continue; }
                if (a == "--focal" && i + 1 < args.Length) { focalOverride = ParseDouble(args[++i]); continue; }
                if (a == "--haar" && i + 1 < args.Length) { haar = args[++i]; continue; }
                if (a == "--lbf" && i + 1 < args.Length) { lbf = args[++i]; continue; }
                if (a == "--yunet" && i + 1 < args.Length) { yunet = args[++i]; continue; }
                if (!a.StartsWith("--") && root == null) { root = a; continue; }
                Console.WriteLine("Opcion no reconocida: " + a);
                return Usage();
            }

            if (selftest) return SelfTest();

            if (dataset == null)
            {
                Console.WriteLine("Falta --dataset.");
                return Usage();
            }

            IDatasetAdapter adapter;
            if (string.Equals(dataset, "upna", StringComparison.OrdinalIgnoreCase))
                adapter = new UpnaAdapter();
            else
            {
                Console.WriteLine("Dataset no reconocido: " + dataset + " (por ahora solo 'upna').");
                return 1;
            }

            if (root == null)
            {
                Console.WriteLine("Falta la carpeta raiz del dataset (argumento posicional).");
                return Usage();
            }
            if (!Directory.Exists(root))
            {
                Console.WriteLine("No existe la carpeta raiz: " + root);
                return 1;
            }

            // Resolver modelos (junto al exe o deps\lib).
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string repoLib = Path.GetFullPath(Path.Combine(exeDir, "..", "deps", "lib"));
            string haarPath = ResolveModel(haar, exeDir, repoLib, "haarcascade_frontalface_default.xml");
            string lbfPath = ResolveModel(lbf, exeDir, repoLib, "lbfmodel.yaml");
            string yunetPath = ResolveModel(yunet, exeDir, repoLib, "face_detection_yunet_2023mar.onnx");
            if (haarPath == null || lbfPath == null || yunetPath == null)
            {
                Console.WriteLine("Faltan modelos (Haar/LBF/YuNet). Ejecuta tools\\Get-Deps.ps1 o pasa --haar/--lbf/--yunet.");
                return 1;
            }

            // Enumerar secuencias.
            var all = adapter.EnumerateSequences(root);
            if (all.Count == 0)
            {
                Console.WriteLine("No hay secuencias bajo " + root);
                return 1;
            }
            var selected = new List<string>();
            if (seqFilter.Count > 0)
            {
                foreach (var f in seqFilter)
                {
                    string ff = f.Trim();
                    if (ff.Length == 0) continue;
                    bool found = false;
                    foreach (var s in all)
                        if (string.Equals(s, ff, StringComparison.OrdinalIgnoreCase)) { selected.Add(s); found = true; break; }
                    if (!found) Console.WriteLine("Aviso: secuencia no encontrada: " + ff);
                }
            }
            else
            {
                selected.AddRange(all);
            }

            Console.WriteLine("Dataset: " + adapter.Name + "  raiz: " + root);
            Console.WriteLine("Secuencias: " + selected.Count + "  limit/seq: " + (limit > 0 ? limit.ToString(CultureInfo.InvariantCulture) : "todo"));
            Console.WriteLine();

            var totals = new Totals();
            using (var csv = new StreamWriter(outCsv, false, new UTF8Encoding(false)))
            {
                csv.WriteLine("# MultiEval dataset=" + adapter.Name + " root=" + root);
                csv.WriteLine("# convencion: mapeo natural yaw<->GT Yaw, pitch<->GT Pitch, roll<->GT Roll (validado con baseline UPNA)");
                csv.WriteLine("# err_* = pipeline - GT (grados, wrap +/-180). z_est = tvec/10 (escala modelo generico, NO mm). tx/ty/tz_gt = mm.");
                csv.WriteLine("seq,frame,ok,gt_ok,yaw_est,pitch_est,roll_est,yaw_gt,pitch_gt,roll_gt,err_yaw,err_pitch,err_roll,pnp_yaw,z_est,tx_gt,ty_gt,tz_gt");

                int okSeqs = 0;
                foreach (var seqId in selected)
                {
                    using (var session = adapter.OpenSequence(root, seqId))
                    {
                        if (session == null)
                        {
                            Console.WriteLine("No se pudo abrir: " + seqId);
                            continue;
                        }
                        bool ok = EvaluateSequence(session, haarPath, lbfPath, yunetPath, focalOverride, csv, totals, limit);
                        if (ok) okSeqs++;
                    }
                }

                Console.WriteLine();
                Console.WriteLine("=== TOTAL (" + okSeqs + "/" + selected.Count + " secuencias) ===");
                Console.WriteLine("frames intentados: " + totals.Attempted.ToString(CultureInfo.InvariantCulture) +
                                  "  detectados: " + totals.Detected.ToString(CultureInfo.InvariantCulture) +
                                  " (" + Pct(totals.Detected, totals.Attempted) + ")");
                PrintAxis("yaw   ", totals.Yaw);
                PrintAxis("pitch ", totals.Pitch);
                PrintAxis("roll  ", totals.Roll);
                PrintAxis("pnpYaw", totals.Pnp);
            }

            Console.WriteLine();
            Console.WriteLine("CSV: " + Path.GetFullPath(outCsv));
            return 0;
        }

        // Motor compartido: ejecuta el pipeline real sobre una secuencia y
        // acumula metricas. Solo consume la API publica de RgbHeadPose.
        private static bool EvaluateSequence(ISeqSession session, string haarPath, string lbfPath, string yunetPath,
            double focalOverride, TextWriter csv, Totals totals, int limit)
        {
            double focal = focalOverride > 0 ? focalOverride : session.Focal;
            Console.WriteLine("--- " + session.Label + "  " + session.Width + "x" + session.Height +
                              "  f=" + focal.ToString("F1", CultureInfo.InvariantCulture) + " ---");

            using (var pose = new RgbHeadPose(haarPath, lbfPath, session.Width, session.Height))
            {
                pose.SetFocal(focal);
                pose.EnableYuNet(yunetPath);
                if (!pose.YuNetEnabled)
                {
                    Console.WriteLine("  ERROR: YuNet no cargo; se aborta la secuencia.");
                    return false;
                }

                int n = session.FrameCount;
                if (limit > 0 && limit < n) n = limit;

                var sYaw = new AxisAcc();
                var sPitch = new AxisAcc();
                var sRoll = new AxisAcc();
                var sPnp = new AxisAcc();
                int detected = 0, attempted = 0, gtFail = 0, skipped = 0;

                using (var frame = new Mat())
                {
                    int i = 0;
                    while (i < n)
                    {
                        if (!session.ReadFrame(frame)) break;

                        if (frame.Empty() || frame.Width != session.Width || frame.Height != session.Height)
                        {
                            skipped++;
                            i++;
                            continue;
                        }

                        byte[] bgr = ToBgr(frame);
                        double x, y, z, ey, ep, er;
                        bool ok = pose.TryEstimateYuNet(bgr, out x, out y, out z, out ey, out ep, out er);
                        if (ok)
                        {
                            detected++;
                            pose.HintX = pose.LastCenterX;
                            pose.HintY = pose.LastCenterY;
                        }

                        GtPose gt;
                        bool gtOk = session.TryGetGt(i, out gt);
                        attempted++;
                        totals.Attempted++;
                        if (ok) totals.Detected++;
                        if (!gtOk) gtFail++;

                        double eYaw = double.NaN, ePitch = double.NaN, eRoll = double.NaN, ePnp = double.NaN;
                        if (ok && gtOk)
                        {
                            // Mapeo natural (hipotesis explicita, validar con baseline).
                            eYaw = WrapDeg(ey - gt.Yaw);
                            ePitch = WrapDeg(ep - gt.Pitch);
                            eRoll = WrapDeg(er - gt.Roll);
                            ePnp = WrapDeg(pose.LastPnpYawDeg - gt.Yaw);
                            sYaw.Add(eYaw); sPitch.Add(ePitch); sRoll.Add(eRoll); sPnp.Add(ePnp);
                            totals.Yaw.Add(eYaw); totals.Pitch.Add(ePitch); totals.Roll.Add(eRoll); totals.Pnp.Add(ePnp);
                        }

                        csv.WriteLine(string.Join(",", new[] {
                            session.Label,
                            i.ToString(CultureInfo.InvariantCulture),
                            ok ? "1" : "0",
                            gtOk ? "1" : "0",
                            Fmt(ey), Fmt(ep), Fmt(er),
                            gtOk ? Fmt(gt.Yaw) : "", gtOk ? Fmt(gt.Pitch) : "", gtOk ? Fmt(gt.Roll) : "",
                            Fmt(eYaw), Fmt(ePitch), Fmt(eRoll),
                            Fmt(pose.LastPnpYawDeg),
                            Fmt(z),
                            gtOk ? Fmt(gt.Tx) : "", gtOk ? Fmt(gt.Ty) : "", gtOk ? Fmt(gt.Tz) : ""
                        }));

                        i++;
                    }
                }

                Console.WriteLine("  frames: " + attempted.ToString(CultureInfo.InvariantCulture) +
                                  "  detectados: " + detected.ToString(CultureInfo.InvariantCulture) +
                                  " (" + Pct(detected, attempted) + ")" +
                                  "  gt_faltan: " + gtFail.ToString(CultureInfo.InvariantCulture) +
                                  "  saltados: " + skipped.ToString(CultureInfo.InvariantCulture));
                PrintAxis("  yaw  ", sYaw);
                PrintAxis("  pitch", sPitch);
                PrintAxis("  roll ", sRoll);
                PrintAxis("  pnp  ", sPnp);
                return true;
            }
        }

        // --- helpers --------------------------------------------------------

        // Mat BGR -> byte[] continuo de Width*Height*3 (lo que exige TryEstimateYuNet).
        private static byte[] ToBgr(Mat img)
        {
            int rowBytes = img.Cols * 3;
            int len = img.Rows * rowBytes;
            var bgr = new byte[len];
            if (img.Step() == rowBytes)
            {
                Marshal.Copy(img.Data, bgr, 0, len);
            }
            else
            {
                int step = (int)img.Step();
                for (int r = 0; r < img.Rows; r++)
                    Marshal.Copy(IntPtr.Add(img.Data, r * step), bgr, r * rowBytes, rowBytes);
            }
            return bgr;
        }

        private static double WrapDeg(double d)
        {
            while (d > 180.0) d -= 360.0;
            while (d <= -180.0) d += 360.0;
            return d;
        }

        private static string Fmt(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "";
            return v.ToString("F3", CultureInfo.InvariantCulture);
        }

        private static string Pct(int a, int b)
        {
            if (b == 0) return "n/a";
            return (100.0 * a / b).ToString("F1", CultureInfo.InvariantCulture) + "%";
        }

        private static void PrintAxis(string label, AxisAcc a)
        {
            Console.WriteLine(label + " N=" + a.N.ToString(CultureInfo.InvariantCulture) +
                              "  MAE=" + Fmt(a.Mae) + "  sesgo=" + Fmt(a.Bias) + "  RMSE=" + Fmt(a.Rmse));
        }

        internal static bool TryParseD(string s, out double d)
        {
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
        }

        // Linea de GT con 6 campos: Tx Ty Tz Roll Yaw Pitch (formato UPNA).
        internal static bool TryParseGtLine(string line, out GtPose gt)
        {
            gt = default(GtPose);
            if (line == null) return false;
            string s = line.Trim();
            if (s.Length == 0) return false;
            string[] f = s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 6) return false;
            double tx, ty, tz, roll, yaw, pitch;
            if (!TryParseD(f[0], out tx)) return false;
            if (!TryParseD(f[1], out ty)) return false;
            if (!TryParseD(f[2], out tz)) return false;
            if (!TryParseD(f[3], out roll)) return false;
            if (!TryParseD(f[4], out yaw)) return false;
            if (!TryParseD(f[5], out pitch)) return false;
            gt = new GtPose { Ok = true, Tx = tx, Ty = ty, Tz = tz, Roll = roll, Yaw = yaw, Pitch = pitch };
            return true;
        }

        private static int ParseInt(string s)
        {
            int v;
            return int.TryParse(s, out v) ? v : 0;
        }

        private static double ParseDouble(string s)
        {
            double v;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : double.NaN;
        }

        private static string ResolveModel(string explicitPath, string exeDir, string repoLib, string fileName)
        {
            if (explicitPath != null)
                return File.Exists(explicitPath) ? explicitPath : null;
            string inExe = Path.Combine(exeDir, fileName);
            if (File.Exists(inExe)) return inExe;
            string inLib = Path.Combine(repoLib, fileName);
            if (File.Exists(inLib)) return inLib;
            return null;
        }

        private static int Usage()
        {
            Console.WriteLine("Uso: MultiEval.exe --dataset upna <carpeta_raiz> [--out csv] [--sequences ids] [--limit n] [--focal px] [--haar p] [--lbf p] [--yunet p] [--selftest]");
            return 1;
        }

        // --- selftest (determinista, sin dataset ni camara) ----------------

        private static int SelfTest()
        {
            int fail = 0;
            Action<string, bool> check = (name, pass) =>
            {
                Console.WriteLine((pass ? "  PASS  " : "  FAIL  ") + name);
                if (!pass) fail++;
            };

            Console.WriteLine("SelfTest MultiEval:");

            // WrapDeg
            check("WrapDeg(190)=-170", Math.Abs(WrapDeg(190) - (-170)) < 1e-9);
            check("WrapDeg(-190)=170", Math.Abs(WrapDeg(-190) - 170) < 1e-9);
            check("WrapDeg(540)=180", Math.Abs(WrapDeg(540) - 180) < 1e-9);
            check("WrapDeg(-180)=180", Math.Abs(WrapDeg(-180) - 180) < 1e-9);
            check("WrapDeg(0)=0", Math.Abs(WrapDeg(0)) < 1e-9);
            check("WrapDeg(359)=-1", Math.Abs(WrapDeg(359) - (-1)) < 1e-9);

            // AxisAcc
            var acc = new AxisAcc();
            acc.Add(1); acc.Add(-1); acc.Add(2);
            check("AxisAcc N=3", acc.N == 3);
            check("AxisAcc Mae=4/3", Math.Abs(acc.Mae - 4.0 / 3.0) < 1e-9);
            check("AxisAcc Bias=2/3", Math.Abs(acc.Bias - 2.0 / 3.0) < 1e-9);
            check("AxisAcc Rmse=sqrt2", Math.Abs(acc.Rmse - Math.Sqrt(2.0)) < 1e-9);
            var accNaN = new AxisAcc();
            accNaN.Add(double.NaN);
            check("AxisAcc ignora NaN", accNaN.N == 0);

            // TryParseGtLine (formato UPNA: Tx Ty Tz Roll Yaw Pitch)
            GtPose gt;
            bool ok = TryParseGtLine(" 28.7203\t-168.7198\t 722.7900\t -2.0002\t  2.1025\t -1.1536\t", out gt);
            check("TryParseGtLine ok", ok && gt.Ok);
            check("TryParseGtLine Tx", ok && Math.Abs(gt.Tx - 28.7203) < 1e-6);
            check("TryParseGtLine Tz", ok && Math.Abs(gt.Tz - 722.7900) < 1e-6);
            check("TryParseGtLine Roll", ok && Math.Abs(gt.Roll - (-2.0002)) < 1e-6);
            check("TryParseGtLine Yaw", ok && Math.Abs(gt.Yaw - 2.1025) < 1e-6);
            check("TryParseGtLine Pitch", ok && Math.Abs(gt.Pitch - (-1.1536)) < 1e-6);
            check("TryParseGtLine linea corta", !TryParseGtLine("1 2 3", out gt));
            check("TryParseGtLine vacia", !TryParseGtLine("", out gt));

            // ToBgr (roundtrip sobre un Mat continuo pequeno)
            int rows = 3, cols = 4;
            int len = rows * cols * 3;
            var pattern = new byte[len];
            for (int k = 0; k < len; k++) pattern[k] = (byte)(k % 251);
            using (var m = new Mat(rows, cols, MatType.CV_8UC3))
            {
                Marshal.Copy(pattern, 0, m.Data, len);
                byte[] back = ToBgr(m);
                bool sizeOk = back.Length == len;
                bool valOk = true;
                for (int k = 0; k < len; k++) if (back[k] != pattern[k]) { valOk = false; break; }
                check("ToBgr len=" + len.ToString(CultureInfo.InvariantCulture), sizeOk);
                check("ToBgr roundtrip", valOk);
            }

            Console.WriteLine(fail == 0 ? "SelfTest OK" : ("SelfTest: " + fail.ToString(CultureInfo.InvariantCulture) + " FALLOS"));
            return fail == 0 ? 0 : 1;
        }
    }
}