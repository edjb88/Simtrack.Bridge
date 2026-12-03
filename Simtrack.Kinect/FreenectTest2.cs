using System;
using System.Runtime.InteropServices;

internal static class FreenectTest2
{
    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int freenect_init(out IntPtr ctx, IntPtr usb_ctx);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int freenect_num_devices(IntPtr ctx);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int freenect_open_device(IntPtr ctx, out IntPtr dev, int index);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int freenect_close_device(IntPtr dev);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int freenect_shutdown(IntPtr ctx);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr freenect_find_video_mode(int resolution, int format);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr freenect_find_depth_mode(int resolution, int format);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int freenect_set_video_mode(IntPtr dev, IntPtr mode);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int freenect_set_depth_mode(IntPtr dev, IntPtr mode);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int freenect_start_depth(IntPtr dev);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int freenect_start_video(IntPtr dev);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int freenect_process_events(IntPtr ctx);

    private static void Main()
    {
        IntPtr ctx;

        if (freenect_init(out ctx, IntPtr.Zero) != 0)
        {
            Console.WriteLine("init fail");
            return;
        }

        Console.WriteLine("dispositivos=" + freenect_num_devices(ctx));

        IntPtr dev;
        int rc = freenect_open_device(ctx, out dev, 0);
        Console.WriteLine("open_device=" + rc);

        if (rc != 0)
        {
            freenect_shutdown(ctx);
            return;
        }

        // Resolucion media = 640x480. RGB=1, IR_8BIT=2, IR_10BIT=3, BAYER=4.
        IntPtr video = freenect_find_video_mode(1, 1);
        IntPtr depth = freenect_find_depth_mode(1, 1); // 11-bit

        Console.WriteLine("set_video=" + freenect_set_video_mode(dev, video));
        Console.WriteLine("set_depth=" + freenect_set_depth_mode(dev, depth));
        Console.WriteLine("start_video=" + freenect_start_video(dev));
        Console.WriteLine("start_depth=" + freenect_start_depth(dev));

        var started = DateTime.UtcNow;
        int events = 0;

        while ((DateTime.UtcNow - started).TotalSeconds < 5)
        {
            int r = freenect_process_events(ctx);

            if (r < 0)
            {
                Console.WriteLine("process_events error " + r);
                break;
            }

            events++;
        }

        Console.WriteLine("eventos=" + events);
        freenect_close_device(dev);
        freenect_shutdown(ctx);
    }
}
