using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Captura con libfreenect: RGB + profundidad (mm) a la vez.
    /// Requiere el driver libusbK en la camara del Kinect.
    /// </summary>
    internal sealed class FreenectHost : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FrameMode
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
        private delegate void FrameCallback(IntPtr dev, IntPtr data, uint timestamp);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int freenect_init(out IntPtr ctx, IntPtr usbCtx);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int freenect_shutdown(IntPtr ctx);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int freenect_num_devices(IntPtr ctx);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int freenect_open_device(IntPtr ctx, out IntPtr dev, int index);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int freenect_close_device(IntPtr dev);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern FrameMode freenect_find_video_mode(int resolution, int format);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern FrameMode freenect_find_depth_mode(int resolution, int format);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int freenect_set_video_mode(IntPtr dev, FrameMode mode);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int freenect_set_depth_mode(IntPtr dev, FrameMode mode);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void freenect_set_video_callback(IntPtr dev, FrameCallback cb);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void freenect_set_depth_callback(IntPtr dev, FrameCallback cb);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int freenect_start_video(IntPtr dev);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int freenect_start_depth(IntPtr dev);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int freenect_stop_video(IntPtr dev);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int freenect_stop_depth(IntPtr dev);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int freenect_process_events(IntPtr ctx);

        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int freenect_set_tilt_degs(IntPtr dev, double angle);

        private static IntPtr _ctx;
        private static IntPtr _dev;
        private static Thread _thread;
        private static volatile bool _running;

        private static readonly object Gate = new object();
        private static readonly FrameCallback VideoCb = OnVideo;
        private static readonly FrameCallback DepthCb = OnDepth;

        private static byte[] _rgb;
        private static short[] _depth;
        private static DateTime _rgbAt = DateTime.MinValue;
        private static DateTime _depthAt = DateTime.MinValue;
        private static long _rgbFrames;
        private static long _depthFrames;

        public bool IsOpen { get { return _dev != IntPtr.Zero; } }
        public long RgbFrames { get { return Interlocked.Read(ref _rgbFrames); } }
        public long DepthFrames { get { return Interlocked.Read(ref _depthFrames); } }

        public void Open()
        {
            if (freenect_init(out _ctx, IntPtr.Zero) != 0)
                throw new InvalidOperationException("freenect_init fallo");

            Console.WriteLine("Freenect: dispositivos=" + freenect_num_devices(_ctx));

            if (freenect_open_device(_ctx, out _dev, 0) != 0)
            {
                _dev = IntPtr.Zero;
                freenect_shutdown(_ctx);
                _ctx = IntPtr.Zero;
                throw new InvalidOperationException("freenect_open_device fallo (driver?)");
            }

            FrameMode rgb = freenect_find_video_mode(1, 0);   // 640x480 RGB
            FrameMode depth = freenect_find_depth_mode(1, 5); // 640x480 mm

            freenect_set_video_mode(_dev, rgb);
            freenect_set_depth_mode(_dev, depth);
            freenect_set_video_callback(_dev, VideoCb);
            freenect_set_depth_callback(_dev, DepthCb);

            _rgb = new byte[rgb.Bytes];
            _depth = new short[depth.Width * depth.Height];

            freenect_start_video(_dev);
            freenect_start_depth(_dev);

            _running = true;
            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();

            Console.WriteLine("Freenect: RGB " + rgb.Width + "x" + rgb.Height + " y profundidad mm activos.");
        }

        private static void Loop()
        {
            while (_running)
            {
                int rc = freenect_process_events(_ctx);

                if (rc < 0)
                    Thread.Sleep(5);
            }
        }

        private static void OnVideo(IntPtr dev, IntPtr data, uint timestamp)
        {
            lock (Gate)
            {
                if (_rgb != null)
                    Marshal.Copy(data, _rgb, 0, _rgb.Length);

                _rgbAt = DateTime.UtcNow;
                Interlocked.Increment(ref _rgbFrames);
            }
        }

        private static void OnDepth(IntPtr dev, IntPtr data, uint timestamp)
        {
            lock (Gate)
            {
                if (_depth != null)
                    Marshal.Copy(data, _depth, 0, _depth.Length);

                _depthAt = DateTime.UtcNow;
                Interlocked.Increment(ref _depthFrames);
            }
        }

        /// <summary>Devuelve una copia del ultimo frame RGB y del mapa de profundidad.</summary>
        public bool TryGetFrames(out byte[] rgb, out short[] depth)
        {
            lock (Gate)
            {
                if (_rgb == null || _depth == null ||
                    (DateTime.UtcNow - _rgbAt).TotalMilliseconds > 500 ||
                    (DateTime.UtcNow - _depthAt).TotalMilliseconds > 500)
                {
                    rgb = null;
                    depth = null;
                    return false;
                }

                rgb = (byte[])_rgb.Clone();
                depth = (short[])_depth.Clone();
                return true;
            }
        }

        public void SetTilt(double degrees)
        {
            if (_dev != IntPtr.Zero)
                freenect_set_tilt_degs(_dev, degrees);
        }

        public void Dispose()
        {
            _running = false;

            if (_dev != IntPtr.Zero)
            {
                try
                {
                    freenect_stop_video(_dev);
                    freenect_stop_depth(_dev);
                    freenect_close_device(_dev);
                }
                catch
                {
                }

                _dev = IntPtr.Zero;
            }

            if (_ctx != IntPtr.Zero)
            {
                try { freenect_shutdown(_ctx); } catch { }
                _ctx = IntPtr.Zero;
            }
        }
    }
}
