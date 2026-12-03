using System;
using System.Runtime.InteropServices;

internal static class ProbeStreams
{
    [DllImport("Kinect10.dll")]
    private static extern int NuiCreateSensorByIndex(int index, out IntPtr ppSensor);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int InitDelegate(IntPtr self, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void ShutdownDelegate(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int OpenDelegate(IntPtr self, int type, int res, uint flags, uint limit, IntPtr ev, out IntPtr stream);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FrameDelegate(IntPtr self, IntPtr stream, uint wait, [In, Out] byte[] frame);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FlagsDelegate(IntPtr self, IntPtr stream, uint flags);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int LockDelegate(IntPtr self, uint level, [In, Out] byte[] rect, IntPtr r, uint flags);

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

        IntPtr ir, depth, color;
        Console.WriteLine("open IR=" + open(sensor, 5, 2, 0, 2, IntPtr.Zero, out ir));
        Console.WriteLine("open depth=" + open(sensor, 4, 2, 0, 2, IntPtr.Zero, out depth));
        Console.WriteLine("open color=" + open(sensor, 1, 2, 0, 2, IntPtr.Zero, out color));
        Console.WriteLine("handles IR=0x" + ir.ToString("X") + " depth=0x" + depth.ToString("X") + " color=0x" + color.ToString("X"));

        // Near mode en el flujo de profundidad (flag 1 = ENABLE_NEAR_MODE)
        Console.WriteLine("near(depth)=" + setFlags(sensor, depth, 1));
        Console.WriteLine("near(ir)=" + setFlags(sensor, ir, 1));

        var frame = new byte[256];

        foreach (var pair in new[] { new { Name = "IR", H = ir }, new { Name = "DEPTH", H = depth }, new { Name = "COLOR", H = color } })
        {
            int hr = getFrame(sensor, pair.H, 1000, frame);
            Console.WriteLine(pair.Name + " get=" + hr);

            if (hr < 0)
                continue;

            IntPtr texture = Marshal.ReadIntPtr(frame, 24);
            Console.WriteLine(pair.Name + " texture=0x" + texture.ToString("X"));

            if (texture == IntPtr.Zero)
                continue;

            IntPtr tvt = Marshal.ReadIntPtr(texture);
            var lockFn = (LockDelegate)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(tvt, 5 * IntPtr.Size), typeof(LockDelegate));
            var rect = new byte[16];
            int lockHr = lockFn(texture, 0, rect, IntPtr.Zero, 0);
            Console.WriteLine(pair.Name + " lock=" + lockHr + " pitch=" + BitConverter.ToInt32(rect, 0) + " size=" + BitConverter.ToInt32(rect, 4));
        }
    }

    private static int Noop(IntPtr self, uint level, byte[] rect, IntPtr r, uint flags)
    {
        return 0;
    }
}
