using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Captura con libfreenect. El stream de video puede ser RGB (color) o IR
    /// (infrarrojos), conmutable en caliente; la profundidad en mm va aparte.
    /// Usa doble buffer con intercambio de referencias para no clonar arrays.
    /// </summary>
    internal sealed class FreenectHost : IKinectSource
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

        // Refresca el estado cacheado del motor (hay que llamarlo antes de leer).
        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int freenect_update_tilt_state(IntPtr dev);

        // Devuelve puntero a freenect_raw_tilt_state (IntPtr.Zero si falla).
        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr freenect_get_tilt_state(IntPtr dev);

        // Firma real: recibe el ESTADO del tilt (no el dispositivo) y devuelve
        // double con los grados (antes se declaraba mal: int + puntero dev).
        [DllImport("freenect.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern double freenect_get_tilt_degs(IntPtr tiltState);

        private static IntPtr _ctx;
        private static IntPtr _dev;
        private static Thread _thread;
        private static volatile bool _running;
        private static int _disposed;

        private static readonly object Gate = new object();
        private static readonly FrameCallback VideoCb = OnVideo;
        private static readonly FrameCallback DepthCb = OnDepth;

        // Doble buffer: los callbacks escriben en [write] y el consumidor lee [read].
        private static byte[][] _video = new byte[2][];
        private static short[][] _depth = new short[2][];
        private static int _videoWrite;
        private static int _depthWrite;
        private static int _videoRead = -1;
        private static int _depthRead = -1;

        private static int _videoWidth = 640;
        private static int _videoHeight = 480;
        private static DateTime _videoAt = DateTime.MinValue;
        private static DateTime _depthAt = DateTime.MinValue;
        private static long _videoFrames;
        private static long _depthFrames;

        /// <summary>
        /// Pedir tambien el flujo de profundidad (640x480). Desactivado por
        /// defecto: en este equipo satura el USB y libfreenect pierde paquetes.
        /// </summary>
        public static bool DepthEnabled = true;
        private static int _videoFormat = VideoRgb;

        public bool IsOpen { get { return _dev != IntPtr.Zero; } }
        public bool IsIr { get { return _videoFormat == VideoIr10; } }
        public int VideoWidth { get { return _videoWidth; } }
        public int VideoHeight { get { return _videoHeight; } }
        public long VideoFrames { get { return Interlocked.Read(ref _videoFrames); } }
        public long DepthFrames { get { return Interlocked.Read(ref _depthFrames); } }

        public void Open()
        {
            int rc = freenect_init(out _ctx, IntPtr.Zero);

            if (rc != 0 || _ctx == IntPtr.Zero)
                throw new InvalidOperationException("freenect_init fallo (" + rc + ")");

            Console.WriteLine("Freenect: dispositivos=" + freenect_num_devices(_ctx));

            rc = freenect_open_device(_ctx, out _dev, 0);

            if (rc != 0 || _dev == IntPtr.Zero)
            {
                _dev = IntPtr.Zero;
                freenect_shutdown(_ctx);
                _ctx = IntPtr.Zero;
                throw new InvalidOperationException("freenect_open_device fallo (" + rc + "). Driver libusbK?");
            }

            // 320x240 en mm: la cuarta parte de ancho de banda que 640x480,
            // que era lo que saturaba el USB y llenaba el log de "Invalid magic".
            FrameMode depth = freenect_find_depth_mode(1, 5); // 640x480 mm (unico formato valido)

            // La profundidad a 640x480 satura el USB en este equipo (libfreenect
            // pierde paquetes y escupe "Invalid magic") y en la practica solo se
            // usaba para validar Z, que ya se calcula por tamano de cara. Se deja
            // desactivada por defecto; con --depth se vuelve a pedir.
            if (!DepthEnabled)
            {
                Console.WriteLine("Freenect: profundidad desactivada (--no-depth); Z por tamano de cara.");
            }
            else
            {

            if (depth.IsValid == 0 || depth.Bytes <= 0 || depth.Width <= 0 || depth.Height <= 0)
                throw new InvalidOperationException("Modo de profundidad no valido");

            rc = freenect_set_depth_mode(_dev, depth);

            if (rc != 0)
                throw new InvalidOperationException("freenect_set_depth_mode fallo (" + rc + ")");

            freenect_set_depth_callback(_dev, DepthCb);
            _depth[0] = new short[depth.Width * depth.Height];
            _depth[1] = new short[depth.Width * depth.Height];
            _depthWrite = 0;
            _depthRead = -1;

            rc = freenect_start_depth(_dev);

            if (rc != 0)
                throw new InvalidOperationException("freenect_start_depth fallo (" + rc + ")");

            }

            ApplyVideoMode(VideoRgb, true);

            _running = true;
            _thread = new Thread(Loop) { IsBackground = true, Name = "freenect-events" };
            _thread.Start();
        }

        private void ApplyVideoMode(int format, bool first)
        {
            if (_dev == IntPtr.Zero)
                return;

            if (!first)
                freenect_stop_video(_dev);

            FrameMode mode = freenect_find_video_mode(1, format);

            if (mode.IsValid == 0 || mode.Bytes <= 0 || mode.Width <= 0 || mode.Height <= 0)
                throw new InvalidOperationException("Modo de video " + format + " no valido");

            int rc = freenect_set_video_mode(_dev, mode);

            if (rc != 0)
                throw new InvalidOperationException("freenect_set_video_mode fallo (" + rc + ")");

            freenect_set_video_callback(_dev, VideoCb);

            lock (Gate)
            {
                _videoFormat = format;
                _videoWidth = mode.Width;
                _videoHeight = mode.Height;
                _video[0] = new byte[mode.Bytes];
                _video[1] = new byte[mode.Bytes];
                _videoWrite = 0;
                _videoRead = -1;
                _videoAt = DateTime.MinValue;
            }

            rc = freenect_start_video(_dev);

            if (rc != 0)
                throw new InvalidOperationException("freenect_start_video fallo (" + rc + ")");

            Console.WriteLine("Freenect: video " + (format == VideoIr10 ? "IR 10 bits" : "RGB") +
                              " " + mode.Width + "x" + mode.Height + " (" + mode.Bytes + " bytes)");
        }

        public void SetIrMode(bool infrarrojos)
        {
            if (IsIr == infrarrojos)
                return;

            ApplyVideoMode(infrarrojos ? VideoIr10 : VideoRgb, false);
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
            int slot = _videoWrite;
            byte[] target = _video[slot];

            if (target == null)
                return;

            Marshal.Copy(data, target, 0, target.Length);

            lock (Gate)
            {
                _videoRead = slot;
                _videoWrite = 1 - slot;
                _videoAt = DateTime.UtcNow;
            }

            Interlocked.Increment(ref _videoFrames);
        }

        private static void OnDepth(IntPtr dev, IntPtr data, uint timestamp)
        {
            int slot = _depthWrite;
            short[] target = _depth[slot];

            if (target == null)
                return;

            Marshal.Copy(data, target, 0, target.Length);

            lock (Gate)
            {
                _depthRead = slot;
                _depthWrite = 1 - slot;
                _depthAt = DateTime.UtcNow;
            }

            Interlocked.Increment(ref _depthFrames);
        }

        /// <summary>
        /// Devuelve las referencias a los ultimos buffers completos (sin copiar).
        /// El llamante no debe modificarlos: los callbacks escriben en el otro slot.
        /// </summary>
        public bool TryGetFrames(out byte[] video, out bool isIr, out short[] depth)
        {
            lock (Gate)
            {
                video = null;
                depth = null;
                isIr = _videoFormat == VideoIr10;

                if (_videoRead < 0)
                    return false;

                if ((DateTime.UtcNow - _videoAt).TotalMilliseconds > 500)
                    return false;

                if (DepthEnabled)
                {
                    if (_depthRead < 0)
                        return false;

                    if ((DateTime.UtcNow - _depthAt).TotalMilliseconds > 500)
                        return false;

                    depth = _depth[_depthRead];
                }

                video = _video[_videoRead];
                return video != null;
            }
        }

        /// <summary>Espera a tener frames de ambos flujos (arranque).</summary>
        public bool WaitForFrames(int timeoutMs)
        {
            var started = DateTime.UtcNow;

            while ((DateTime.UtcNow - started).TotalMilliseconds < timeoutMs)
            {
                byte[] video;
                bool isIr;
                short[] depth;

                if (TryGetFrames(out video, out isIr, out depth))
                    return true;

                Thread.Sleep(20);
            }

            return false;
        }

        /// <summary>Número de frames de vídeo recibidos (sirve para no reprocesar el mismo).</summary>
        public long VideoFrameCount
        {
            get { return Interlocked.Read(ref _videoFrames); }
        }

        /// <summary>Antigüedad del último frame de vídeo (ms).</summary>
        public double VideoAgeMs
        {
            get
            {
                lock (Gate)
                {
                    return _videoRead < 0 ? 999.0 : (DateTime.UtcNow - _videoAt).TotalMilliseconds;
                }
            }
        }

        /// <summary>Antigüedad del último frame de profundidad (ms).</summary>
        public double DepthAgeMs
        {
            get
            {
                lock (Gate)
                {
                    return !DepthEnabled || _depthRead < 0 ? 999.0 : (DateTime.UtcNow - _depthAt).TotalMilliseconds;
                }
            }
        }

        public double GetTilt()
        {
            if (_dev == IntPtr.Zero)
                return double.NaN;

            freenect_update_tilt_state(_dev);

            IntPtr state = freenect_get_tilt_state(_dev);

            if (state == IntPtr.Zero)
                return double.NaN;

            return freenect_get_tilt_degs(state);
        }

        public void SetTilt(double degrees)
        {
            if (_dev != IntPtr.Zero)
                freenect_set_tilt_degs(_dev, degrees);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _running = false;

            Thread thread = _thread;
            _thread = null;

            if (thread != null && thread.IsAlive)
            {
                try { thread.Join(1000); } catch { }
            }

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

            lock (Gate)
            {
                _video[0] = null;
                _video[1] = null;
                _depth[0] = null;
                _depth[1] = null;
                _videoRead = -1;
                _depthRead = -1;
            }
        }
    }
}
