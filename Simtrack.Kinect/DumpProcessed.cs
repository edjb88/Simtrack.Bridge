using System;
using OpenCvSharp;

internal static class DumpProcessed
{
    private static void Main(string[] args)
    {
        using (Mat mat = Cv2.ImRead(args[0], ImreadModes.Grayscale))
        using (var bright = new Mat())
        using (var clahe = Cv2.CreateCLAHE(4.0, new Size(8, 8)))
        using (var enhanced = new Mat())
        {
            var lut = new byte[256];
            for (var i = 0; i < 256; i++) lut[i] = (byte)(Math.Pow(i / 255.0, 0.45) * 255.0);
            Cv2.LUT(mat, lut, bright);
            clahe.Apply(bright, enhanced);
            Cv2.ImWrite(args[1], enhanced);
            Console.WriteLine("guardado " + args[1]);
        }
    }
}