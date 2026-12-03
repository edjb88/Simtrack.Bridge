using System;
using System.Runtime.InteropServices;
using System.Threading;

internal static class NearTest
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
    private delegate int FlagsDelegate(IntPtr self, IntPtr stream, uint flags);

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
        var setFlags = (FlagsDelegate)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt, 7 * IntPtr.Size), typeof(FlagsDelegate));

        Console.WriteLine("init=" + init(sensor, 0x22));

        IntPtr depth;
        Console.WriteLine("open depth=" + open(sensor, 4, 2, 0, 2, IntPtr.Zero, out depth));

        var frame = new byte[256];
        var stats = new byte[640 * 480 * 2];
        var started = DateTime.UtcNow;
        bool nearEnabled = false;
        uint nearFlag = 0x00040000;

        if (Environment.GetCommandLineArgs().Length > 1)
            nearFlag = Convert.ToUInt32(Environment.GetCommandLineArgs()[1], 16);

        Console.WriteLine("nearFlag=0x" + nearFlag.ToString("X"));

        while ((DateTime.UtcNow - started).TotalSeconds < 40)
        {
            if (!nearEnabled && (DateTime.UtcNow - started).TotalSeconds > 5)
            {
                Console.WriteLine("NEAR ON -> " + setFlags(sensor, depth, nearFlag));
                nearEnabled = true;
            }

            int hr = getFrame(sensor, depth, 200, frame);

            if (hr < 0)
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
            int rows = Math.Min(480, size / Math.Max(1, pitch));

            for (var y = 0; y < rows; y++)
                Marshal.Copy(IntPtr.Add(bits, y * pitch), stats, y * 1280, 1280);

            unlockFn(texture, 0);

            int min = 10000;
            int count = 0;
            int veryNear = 0;
            int nearRange = 0;

            for (var y = 150; y < 330; y++)
            {
                for (var x = 220; x < 420; x++)
                {
                    int index = (y * 640 + x) * 2;
                    int mm = (stats[index] | (stats[index + 1] << 8)) >> 3;

                    if (mm <= 0 || mm > 4000)
                        continue;

                    count++;

                    if (mm < min) min = mm;
                    if (mm < 500) veryNear++;
                    if (mm >= 500 && mm < 800) nearRange++;
                }
            }

            Console.WriteLine(string.Format(
                "{0} near={1} min={2} validos={3} <500={4} 500-800={5}",
                DateTime.Now.ToString("HH:mm:ss"),
                nearEnabled ? "ON" : "off",
                min == 10000 ? 0 : min,
                count,
                veryNear,
                nearRange));

            Thread.Sleep(1000);
        }
    }
}
