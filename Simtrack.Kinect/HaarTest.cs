using System;
using OpenCvSharp;

internal static class HaarTest
{
    private static void Main(string[] args)
    {
        using (Mat gray = Cv2.ImRead(args[0], ImreadModes.Grayscale))
        using (var cascade = new CascadeClassifier(args[1]))
        {
            int len = gray.Rows * gray.Cols;
            byte[] raw = new byte[len];
            System.Runtime.InteropServices.Marshal.Copy(gray.Data, raw, 0, len);

            using (var mat = new Mat(gray.Rows, gray.Cols, MatType.CV_8UC1))
            {
                System.Runtime.InteropServices.Marshal.Copy(raw, 0, mat.Data, len);

                var variants = new[]
                {
                    new { Scale = 1.1, Neighbors = 3, Min = 40, Label = "1.10/3/40" },
                    new { Scale = 1.05, Neighbors = 2, Min = 30, Label = "1.05/2/30" },
                    new { Scale = 1.2, Neighbors = 2, Min = 30, Label = "1.20/2/30" }
                };

                foreach (var v in variants)
                {
                    Rect[] faces = cascade.DetectMultiScale(mat, v.Scale, v.Neighbors, HaarDetectionTypes.ScaleImage, new Size(v.Min, v.Min));
                    Console.WriteLine(string.Format("{0,-12} caras={1}", v.Label, faces == null ? 0 : faces.Length));
                }
            }
        }
    }
}