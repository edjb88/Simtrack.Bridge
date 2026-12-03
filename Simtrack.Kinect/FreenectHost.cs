using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Captura con libfreenect. El stream de video puede ser RGB (color) o IR
    /// (infrarrojos), conmutable en caliente; la profundidad en mm va aparte.
    /// </summary>
    internal sealed class FreenectHost : IDisposable
    {
        public const int VideoRgb = 0;
        public const int VideoIr10 = 3;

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

        private static byte[] _video;
        private static int _videoWidth = 640;
        private static int _videoHeight = 480;
        private static short[] _depth;
        private static DateTime _videoAt = DateTime.MinValue;
        private static DateTime _depthAt = DateTime.MinValue;
        private static long _videoFrames;
        private static long _depthFrames;
        private static int _videoFormat = VideoRgb;

        public bool IsOpen { get { return _dev != IntPtr.Zero; } }
        public bool IsIr { get { return _videoFormat == VideoIr10; } }
        public int VideoWidth { get { return _videoWidth; } }
        public int VideoHeight { get { return _videoHeight; } }
        public long VideoFrames { get { return Interlocked.Read(ref _videoFrames); } }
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

            FrameMode depth = freenect_find_depth_mode(1, 5); // 640x480 mm
            freenect_set_depth_mode(_dev, depth);
            freenect_set_depth_callback(_dev, DepthCb);
            _depth = new short[depth.Width * depth.Height];
            freenect_start_depth(_dev);

            ApplyVideoMode(VideoRgb);

            _running = true;
            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();

            Console.WriteLine("Freenect: video + profundidad mm activos.");
        }

        private void ApplyVideoMode(int format)
        {
            if (_dev == IntPtr.Zero)
                return;

            if (_video != null)
                freenect_stop_video(_dev);

            FrameMode mode = freenect_find_video_mode(1, format);
            freenect_set_video_mode(_dev, mode);
            freenect_set_video_callback(_dev, VideoCb);

            lock (Gate)
            {
                _videoFormat = format;
                _videoWidth = mode.Width;
                _videoHeight = mode.Height;
                _video = new byte[mode.Bytes];
                _videoFrames = 0;
                _videoAt = DateTime.MinValue;
            }

            freenect_start_video(_dev);

            Console.WriteLine("Freenect: video " + (format == VideoIr10 ? "IR 10 bits" : "RGB") +
                              " " + mode.Width + "x" + mode.Height);
        }

        public void SetIrMode(bool infrarrojos)
        {
            if (IsIr == infrarrojos)
                return;

            ApplyVideoMode(infrarrojos ? VideoIr10 : VideoRgb);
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
                if (_video != null)
                    Marshal.Copy(data, _video, 0, _video.Length);

                _videoAt = DateTime.UtcNow;
                Interlocked.Increment(ref _videoFrames);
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

        /// <summary>Copia del ultimo frame de video y del mapa de profundidad.</summary>
        public bool TryGetFrames(out byte[] video, out bool isIr, out short[] depth)
        {
            lock (Gate)
            {
                bool fresh = _video != null && _depth != null &&
                             (DateTime.UtcNow - _videoAt).TotalMilliseconds < 500 &&
                             (DateTime.UtcNow - _depthAt).TotalMilliseconds < 500;

                if (!fresh)
                {
                    video = null;
                    isIr = false;
                    depth = null;
                    return false;
                }

                video = (byte[])_video.Clone();
                depth = (short[])_depth.Clone();
                isIr = _videoFormat == VideoIr10;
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
