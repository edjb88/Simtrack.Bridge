using System;
using System.Runtime.InteropServices;
using System.Threading;

/// <summary>
/// Captura minima con libfreenect (RGB + profundidad) para probar la libreria.
/// </summary>
internal static class FreenectCapture
{
    [StructLayout(LayoutKind.Sequential)]
    public struct FrameMode
    {
        public uint Reserved;
        public int Resolution;
        public int Format;
        public int Bytes;
        public short Width;
        public short Height;
        public sbyte DataBitsPerPixel;
        public sbyte PaddingBitsPerPixel;
        public sbyte Framerate;
        public sbyte IsValid;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void FrameCallback(IntPtr dev, IntPtr data, uint timestamp);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int freenect_init(out IntPtr ctx, IntPtr usb_ctx);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int freenect_shutdown(IntPtr ctx);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int freenect_num_devices(IntPtr ctx);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int freenect_open_device(IntPtr ctx, out IntPtr dev, int index);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int freenect_close_device(IntPtr dev);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern FrameMode freenect_find_video_mode(int resolution, int format);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern FrameMode freenect_find_depth_mode(int resolution, int format);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int freenect_set_video_mode(IntPtr dev, FrameMode mode);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int freenect_set_depth_mode(IntPtr dev, FrameMode mode);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern void freenect_set_video_callback(IntPtr dev, FrameCallback cb);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern void freenect_set_depth_callback(IntPtr dev, FrameCallback cb);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int freenect_start_video(IntPtr dev);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int freenect_start_depth(IntPtr dev);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int freenect_stop_video(IntPtr dev);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int freenect_stop_depth(IntPtr dev);

    [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int freenect_process_events(IntPtr ctx);

    private static int _rgbFrames;
    private static int _depthFrames;
    private static short _depthMin = short.MaxValue;

    // Callbacks estaticos: el GC debe mantenerlos vivos.
    private static readonly FrameCallback VideoCallback = OnVideo;
    private static readonly FrameCallback DepthCallback = OnDepth;

    private static void Main(string[] args)
    {
        IntPtr ctx;

        if (freenect_init(out ctx, IntPtr.Zero) != 0)
        {
            Console.WriteLine("init fail");
            return;
        }

        Console.WriteLine("dispositivos=" + freenect_num_devices(ctx));

        IntPtr dev;

        if (freenect_open_device(ctx, out dev, 0) != 0)
        {
            Console.WriteLine("open fail");
            freenect_shutdown(ctx);
            return;
        }

        Console.WriteLine("abierto");

        FrameMode rgb = freenect_find_video_mode(1, 0);   // MEDIUM, RGB
        FrameMode depth = freenect_find_depth_mode(1, 5); // MEDIUM, MM

        Console.WriteLine("rgb " + rgb.Width + "x" + rgb.Height + " bytes=" + rgb.Bytes + " valid=" + rgb.IsValid);
        Console.WriteLine("depth " + depth.Width + "x" + depth.Height + " bytes=" + depth.Bytes + " valid=" + depth.IsValid);

        Console.WriteLine("set rgb=" + freenect_set_video_mode(dev, rgb));
        Console.WriteLine("set depth=" + freenect_set_depth_mode(dev, depth));

        freenect_set_video_callback(dev, VideoCallback);
        freenect_set_depth_callback(dev, DepthCallback);

        Console.WriteLine("start rgb=" + freenect_start_video(dev));
        Console.WriteLine("start depth=" + freenect_start_depth(dev));

        var started = DateTime.UtcNow;
        int events = 0;

        while ((DateTime.UtcNow - started).TotalSeconds < (args.Length > 0 ? int.Parse(args[0]) : 5))
        {
            int rc = freenect_process_events(ctx);

            if (rc < 0)
            {
                Console.WriteLine("process_events=" + rc);
                break;
            }

            events++;
            Thread.Sleep(2);
        }

        Console.WriteLine("eventos=" + events + " rgb=" + _rgbFrames + " depth=" + _depthFrames + " minMm=" + (_depthMin == short.MaxValue ? 0 : _depthMin));

        freenect_stop_video(dev);
        freenect_stop_depth(dev);
        freenect_close_device(dev);
        freenect_shutdown(ctx);
    }

    private static void OnVideo(IntPtr dev, IntPtr data, uint timestamp)
    {
        _rgbFrames++;
    }

    private static void OnDepth(IntPtr dev, IntPtr data, uint timestamp)
    {
        _depthFrames++;

        // primer pixel no nulo como referencia rapida
        unsafe
        {
            short* pixels = (short*)data;

            for (var i = 0; i < 640 * 480; i += 97)
            {
                short value = pixels[i];

                if (value > 0 && value < _depthMin)
                    _depthMin = value;
            }
        }
    }
}
