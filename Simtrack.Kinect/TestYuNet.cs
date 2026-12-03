using System;
using OpenCvSharp;

internal static class TestYuNet
{
    private static void Main(string[] args)
    {
        using (var img = Cv2.ImRead(args[0], ImreadModes.Grayscale))
        using (var bgr = new Mat())
        {
            Cv2.CvtColor(img, bgr, ColorConversionCodes.GRAY2BGR);

            double threshold = args.Length > 2 ? double.Parse(args[2]) : 0.6;
            bool enhance = args.Length > 3 && args[3] == "clahe";

            using (var resized = new Mat())
            using (var faces = new Mat())
            using (var detector = FaceDetectorYN.Create(args[1], string.Empty, new Size(416, 416), (float)threshold, 0.5f, 7))
            {
                Cv2.Resize(bgr, resized, new Size(416, 416), 0, 0, InterpolationFlags.Linear);
                detector.Detect(resized, faces);

                Console.WriteLine("filas=" + faces.Rows + " cols=" + faces.Cols);

                if (faces.Rows > 0)
                {
                    byte[] raw = new byte[faces.Rows * faces.Cols * 4];
                    System.Runtime.InteropServices.Marshal.Copy(faces.Data, raw, 0, raw.Length);

                    for (var r = 0; r < Math.Min(faces.Rows, 3); r++)
                    {
                        Console.WriteLine(string.Format(
                            "cara {0}: x={1:F1} y={2:F1} w={3:F1} h={4:F1} score={5:F3}",
                            r,
                            BitConverter.ToSingle(raw, (r * faces.Cols + 0) * 4),
                            BitConverter.ToSingle(raw, (r * faces.Cols + 1) * 4),
                            BitConverter.ToSingle(raw, (r * faces.Cols + 2) * 4),
                            BitConverter.ToSingle(raw, (r * faces.Cols + 3) * 4),
                            BitConverter.ToSingle(raw, (r * faces.Cols + 14) * 4)));
                    }
                }
            }
        }
    }
}
