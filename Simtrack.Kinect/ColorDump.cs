using System;
using System.Runtime.InteropServices;
using System.Threading;

internal static class ColorDump
{
    [DllImport("Kinect10.dll")]
    private static extern int NuiCreateSensorByIndex(int index, out IntPtr ppSensor);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int InitDelegate(IntPtr self, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int OpenDelegate(IntPtr self, int type, int res, uint flags, uint limit, IntPtr ev, out IntPtr stream);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FrameDelegate(IntPtr self, IntPtr stream, uint wait, [In, Out] byte[] frame);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int LockDelegate(IntPtr self, uint level, [In, Out] byte[] rect, IntPtr r, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UnlockDelegate(IntPtr self, uint level);

    private static void Main()
    {
        IntPtr sensor;
        NuiCreateSensorByIndex(0, out sensor);
        IntPtr vt = Marshal.ReadIntPtr(sensor);

        var init = (InitDelegate)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt, 3 * IntPtr.Size), typeof(InitDelegate));
        var open = (OpenDelegate)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt, 6 * IntPtr.Size), typeof(OpenDelegate));
        var getFrame = (FrameDelegate)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt, 9 * IntPtr.Size), typeof(FrameDelegate));

        Console.WriteLine("init=" + init(sensor, 0x22));

        IntPtr color;
        Console.WriteLine("open color=" + open(sensor, 1, 2, 0, 2, IntPtr.Zero, out color));

        var frame = new byte[256];

        int saved = 0;

        for (var attempt = 0; attempt < 60; attempt++)
        {
            int hr = getFrame(sensor, color, 500, frame);

            if (hr < 0)
                continue;

            if (attempt < 8)
                continue;

            IntPtr texture = Marshal.ReadIntPtr(frame, 24);

            if (texture == IntPtr.Zero)
                continue;

            IntPtr tvt = Marshal.ReadIntPtr(texture);
            var lockFn = (LockDelegate)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(tvt, 5 * IntPtr.Size), typeof(LockDelegate));
            var unlockFn = (UnlockDelegate)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(tvt, 4 * IntPtr.Size), typeof(UnlockDelegate));
            var rect = new byte[16];

            if (lockFn(texture, 0, rect, IntPtr.Zero, 0) < 0)
                continue;

            int pitch = BitConverter.ToInt32(rect, 0);
            int size = BitConverter.ToInt32(rect, 4);
            IntPtr bits = Marshal.ReadIntPtr(rect, 8);

            Console.WriteLine("pitch=" + pitch + " size=" + size);

            if (bits != IntPtr.Zero && size > 0)
            {
                var raw = new byte[size];
                Marshal.Copy(bits, raw, 0, size);

                using (var bmp = new System.Drawing.Bitmap(640, 480, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    System.Drawing.Imaging.BitmapData data = bmp.LockBits(
                        new System.Drawing.Rectangle(0, 0, 640, 480),
                        System.Drawing.Imaging.ImageLockMode.WriteOnly,
                        System.Drawing.Imaging.PixelFormat.Format32bppArgb);

                    for (var y = 0; y < 480; y++)
                        Marshal.Copy(raw, y * pitch, IntPtr.Add(data.Scan0, y * data.Stride), pitch);

                    bmp.UnlockBits(data);
                    bmp.Save(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "colorframe.png"), System.Drawing.Imaging.ImageFormat.Png);
                }

                long sum = 0; int mx = 0; int mn = 255;

                for (var i = 0; i < raw.Length; i += 4)
                {
                    int luma = (raw[i] + raw[i + 1] + raw[i + 2]) / 3;
                    sum += luma;
                    if (luma > mx) mx = luma;
                    if (luma < mn) mn = luma;
                }

                Console.WriteLine("luma medio=" + (sum / (raw.Length / 4)) + " min=" + mn + " max=" + mx);
                Console.WriteLine("guardado " + System.IO.Path.GetTempPath() + "colorframe.png");
                saved = 1;
            }

            unlockFn(texture, 0);
            Thread.Sleep(100);

            if (saved == 1)
                return;
        }

        Console.WriteLine("sin fotogramas de color");
    }
}
