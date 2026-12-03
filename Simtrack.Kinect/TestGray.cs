using System;
using OpenCvSharp;
using Simtrack.Kinect;

internal static class TestGray
{
    private static void Main(string[] args)
    {
        RgbHeadPose.Debug = true;

        using (Mat mat = Cv2.ImRead(args[0], ImreadModes.Grayscale))
        {
            Console.WriteLine("imagen " + mat.Width + "x" + mat.Height);
            int len = mat.Rows * mat.Cols;
            byte[] gray = new byte[len];
            System.Runtime.InteropServices.Marshal.Copy(mat.Data, gray, 0, len);

            using (var rgb = new RgbHeadPose("haarcascade_frontalface_default.xml", "lbfmodel.yaml", mat.Width, mat.Height))
            {
                double x, y, z, yaw, pitch, roll;
                bool ok = rgb.TryEstimateGray(gray, out x, out y, out z, out yaw, out pitch, out roll);
                Console.WriteLine("deteccion: " + ok);
                if (ok) Console.WriteLine(string.Format("X={0:F1} Y={1:F1} Z={2:F1} yaw={3:F1} pitch={4:F1} roll={5:F1}", x, y, z, yaw, pitch, roll));
            }
        }
    }
}