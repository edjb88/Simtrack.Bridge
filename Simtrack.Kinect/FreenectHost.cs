using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Captura con libfreenect. El stream de video puede ser RGB (color) o IR
    /// (infrarrojos), conmutable en caliente; la profundidad en mm va aparte.
    /// Usa tres buffers con publicacion atomica del slot completo para no
    /// clonar arrays ni leer un frame a medio escribir (auditoria de captura,
    /// docs/AUDITORIA_CAPTURA.md): con dos slots, un consumidor mas lento que
    /// dos periodos de frame leia el slot que el productor ya reescribia
    /// (rasgado). Con tres, el rasgado solo aparece si el consumidor se atrasa
    /// mas de dos frames completos.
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
        // Pausa de eventos durante Reopen(): el ctx se libera y se re-crea; el
        // hilo de eventos no debe llamar process_events con un puntero colgado
        // (medido: 0xC0000005 tras una reapertura fallida, PRUEBAS §36).
        private static volatile bool _eventsPaused;
        private static int _disposed;

        private static readonly object Gate = new object();
        private static readonly FrameCallback VideoCb = OnVideo;
        private static readonly FrameCallback DepthCb = OnDepth;

        // Tres slots por flujo. El callback de captura escribe en [_videoWrite]
        // y publica el slot completo con Volatile.Write; el consumidor lee el
        // slot publicado. Un slot publicado es inmutable hasta que el productor
        // lo reutilice (tres frames despues), asi que no hay lectura a medio
        // escribir. El lock solo protege la reasignacion de modo (cambio RGB/IR)
        // y la copia del callback queda fuera del lock.
        private const int SlotCount = 3;
        private static byte[][] _video = new byte[SlotCount][];
        private static short[][] _depth = new short[SlotCount][];
        private static int _videoWrite;
        private static int _depthWrite;
        private static volatile int _videoPublished = -1;
        private static volatile int _depthPublished = -1;

        private static int _videoWidth = 640;
        private static int _videoHeight = 480;
        private static DateTime _videoAt = DateTime.MinValue;
        private static DateTime _depthAt = DateTime.MinValue;
        private static long _videoFrames;
        private static long _depthFrames;

        // Riesgos 5-6 de la auditoria de captura: timestamps nativos del sensor.
        // El callback de libfreenect trae ms del reloj del dispositivo; se usan
        // para detectar huecos (perdida de frames) y para medir el retraso del
        // frame entregado respecto al ultimo frame capturado, sin depender de
        // la hora de llegada.
        //
        // Unidad medida (PRUEBAS 41): el timestamp llega en unidades de 1/30 de
        // microsegundo (1 000 000 unidades por frame a 30 fps, delta medido
        // 1 000 143 con jitter). Se convierte a ms dividiendo por 30000 para
        // que el detector y la telemetria trabajen en milisegundos.
        //
        // Periodo medido (PRUEBAS 41): con la profundidad activada, cada flujo
        // (video y profundidad) entrega a ~15 fps (deltas de 66-67 ms por
        // callback, medidos callback a callback). El detector usa ese periodo:
        // una perdida real a 15 fps (hueco de 133 ms) cuenta 1 frame. Si un
        // flujo llegara a 30 fps el detector subcontaria perdidas simples
        // (limitacion documentada); el fps del host no es fiable para esto
        // porque el bucle consume el ultimo slot publicado.
        private const long NativeTsUnitsPerMs = 30000;
        private static readonly FrameLossDetector VideoLoss = new FrameLossDetector(66);
        private static readonly FrameLossDetector DepthLoss = new FrameLossDetector(66);
        private static readonly bool TsDebug =
            Environment.GetEnvironmentVariable("SIMTRACK_TS_DEBUG") == "1";
        private static long _tsDbgV;
        private static long _tsDbgD;
        private static long _videoNativeTs = -1;
        private static long _videoPublishedTs = -1;
        private static long _depthNativeTs = -1;
        private static long _depthPublishedTs = -1;

        /// <summary>
        /// Pedir el flujo de profundidad (640x480 en mm). Activado por defecto:
        /// es lo que usa la Z del sistema y lo que graban las sesiones de
        /// referencia. Historya: en este equipo el depth a 640x480 satura el
        /// USB (libfreenect pierde paquetes, "Invalid magic"); con el driver
        /// libusbK la captura es estable (PRUEBAS.md). --no-depth lo apaga y
        /// la Z cae al tamano de cara.
        /// </summary>
        public static bool DepthEnabled = true;

        /// <summary>
        /// Antiguedad maxima (ms) de un frame para entregarlo. configurable
        /// (--max-age-ms del host); por defecto 500 ms, el valor historico.
        /// </summary>
        public static int MaxAgeMs = 500;
        private static int _videoFormat = VideoRgb;

        public bool IsOpen { get { return _dev != IntPtr.Zero; } }
        public bool IsIr { get { return _videoFormat == VideoIr10; } }
        public int VideoWidth { get { return _videoWidth; } }
        public int VideoHeight { get { return _videoHeight; } }
        public long VideoFrames { get { return Interlocked.Read(ref _videoFrames); } }
        public long DepthFrames { get { return Interlocked.Read(ref _depthFrames); } }

        /// <summary>Frames perdidos detectados en el flujo de video (huecos del timestamp nativo).</summary>
        public long VideoDroppedFrames { get { return VideoLoss.Dropped; } }

        /// <summary>Frames perdidos detectados en el flujo de profundidad.</summary>
        public long DepthDroppedFrames { get { return DepthLoss.Dropped; } }

        /// <summary>
        /// Retraso del frame de video entregado respecto al ultimo frame
        /// capturado, en ms del reloj del dispositivo (0 si ninguno disponible).
        /// A diferencia de la antiguedad por llegada, esta medida es del reloj
        /// de captura: si el driver o el USB retienen frames, crece.
        /// </summary>
        public long VideoNativeLagMs
        {
            get
            {
                long last = Volatile.Read(ref _videoNativeTs);
                long pub = Volatile.Read(ref _videoPublishedTs);

                if (last < 0 || pub < 0)
                    return 0;

                return last - pub;
            }
        }

        /// <summary>
        /// Cierra y reabre el dispositivo desde cero (init + open + configuracion).
        /// Recuperacion tras desconectar el USB: libfreenect no resucita solo un
        /// dispositivo retirado, y sin reabrir la captura queda estancada para
        /// siempre (medido en PRUEBAS §36: tras reconectar el cable, no llegaron
        /// frames nuevos aunque el proceso seguia vivo).
        /// </summary>
        /// <returns>true si el dispositivo se reabrio.</returns>
        public bool Reopen()
        {
            _eventsPaused = true;
            Thread.Sleep(25); // deja terminar la llamada process_events en vuelo

            try
            {
                if (_dev != IntPtr.Zero)
                {
                    freenect_stop_video(_dev);
                    if (DepthEnabled) freenect_stop_depth(_dev);
                    freenect_close_device(_dev);
                    _dev = IntPtr.Zero;
                }

                if (_ctx != IntPtr.Zero)
                {
                    freenect_shutdown(_ctx);
                    _ctx = IntPtr.Zero;
                }

                Open();
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine("Reopen fallo: " + ex.Message);
                return false;
            }
            finally
            {
                _eventsPaused = false;
            }
        }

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

            // Profundidad 640x480 en mm (resolucion 1, formato 5: el unico modo
            // de profundidad valido del Kinect v1). Ver DepthEnabled arriba.
            FrameMode depth = freenect_find_depth_mode(1, 5);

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

                for (var i = 0; i < SlotCount; i++)
                    _depth[i] = new short[depth.Width * depth.Height];

                _depthWrite = 0;
                _depthPublished = -1;

                rc = freenect_start_depth(_dev);

                if (rc != 0)
                    throw new InvalidOperationException("freenect_start_depth fallo (" + rc + ")");
            }

            ApplyVideoMode(VideoRgb, true);

            _running = true;

            // Un solo hilo de eventos: Reopen() llama a Open() de nuevo y no
            // debe lanzar un segundo hilo sobre el ctx viejo.
            if (_thread == null || !_thread.IsAlive)
            {
                _thread = new Thread(Loop) { IsBackground = true, Name = "freenect-events" };
                _thread.Start();
            }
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

                for (var i = 0; i < SlotCount; i++)
                    _video[i] = new byte[mode.Bytes];

                _videoWrite = 0;
                _videoPublished = -1;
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

        /// <summary>
        /// Conmuta brevemente el video a RGB, lee un frame nuevo y vuelve a IR.
        /// Sonda de vuelta a RGB: en habitaciones con luz LED el IR ambiente no
        /// varia con la luz visible (medido: ibr=24-25 con luces encendidas y
        /// apagadas), asi que el unico senal de «hay luz otra vez» es el sensor
        /// RGB el mismo (PRUEBAS §36).
        /// </summary>
        /// <param name="brightness">Brillo medio del frame sondeado (-1 si no hubo).</param>
        /// <returns>false si no llego frame nuevo en 700 ms.</returns>
        public bool ProbeRgbFrame(out double brightness)
        {
            brightness = -1;

            if (_dev == IntPtr.Zero || !IsIr)
                return false;

            long before = Volatile.Read(ref _videoFrames);

            try
            {
                ApplyVideoMode(VideoRgb, false);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Sonda RGB fallo al conmutar: " + ex.Message);
                return false;
            }

            var started = DateTime.UtcNow;

            while ((DateTime.UtcNow - started).TotalMilliseconds < 700
                && Volatile.Read(ref _videoFrames) == before)
                Thread.Sleep(10);

            if (Volatile.Read(ref _videoFrames) != before)
            {
                // La exposicion de la camara tardaa unos frames en adaptarse:
                // el primer frame tras conmutar puede venir a negro (medido:
                // sonda br=1 en habitacion iluminada). Se espera a un frame
                // mas reciente antes de leer.
                Thread.Sleep(250);

                lock (Gate)
                {
                    int slot = Volatile.Read(ref _videoPublished);

                    if (slot >= 0 && _video[slot] != null)
                    {
                        byte[] b = _video[slot];
                        long sum = 0;
                        int n = 0;

                        for (var i = 0; i < b.Length; i += 3 * 97)
                        {
                            sum += (b[i] + b[i + 1] + b[i + 2]) / 3;
                            n++;
                        }

                        brightness = n > 0 ? sum / (double)n : -1;
                    }
                }
            }

            try
            {
                ApplyVideoMode(VideoIr10, false);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Sonda RGB fallo al volver a IR: " + ex.Message);
            }

            return brightness >= 0;
        }

        private static void Loop()
        {
            while (_running)
            {
                // En Reopen() el ctx puede estar libre o a cero: se pausa hasta
                // que termine la reapertura.
                if (_eventsPaused || _ctx == IntPtr.Zero)
                {
                    Thread.Sleep(5);
                    continue;
                }

                int rc = freenect_process_events(_ctx);

                if (rc < 0)
                    Thread.Sleep(5);
            }
        }

        private static void OnVideo(IntPtr dev, IntPtr data, uint timestamp)
        {
            long tsMs = timestamp / NativeTsUnitsPerMs;
            VideoLoss.Feed(tsMs);
            Volatile.Write(ref _videoNativeTs, tsMs);

            if (TsDebug && Interlocked.Increment(ref _tsDbgV) <= 45)
                Console.WriteLine("ts video=" + tsMs + " vdropped=" + VideoLoss.Dropped);

            int slot = _videoWrite % SlotCount;
            byte[] target;

            lock (Gate)
            {
                target = _video[slot];

                if (target == null)
                    return;
            }

            // La copia queda fuera del lock (el consumidor solo lo toma brevemente).
            Marshal.Copy(data, target, 0, target.Length);

            lock (Gate)
            {
                // Si el modo cambio mientras se copiaba, el slot ya no esta
                // vigente: no se publica (el frame es del modo anterior).
                if (_video[slot] == target)
                {
                    Volatile.Write(ref _videoPublished, slot);
                    _videoAt = DateTime.UtcNow;
                    Volatile.Write(ref _videoPublishedTs, tsMs);
                }

                _videoWrite = slot + 1;
            }

            Interlocked.Increment(ref _videoFrames);
        }

        private static void OnDepth(IntPtr dev, IntPtr data, uint timestamp)
        {
            long tsMs = timestamp / NativeTsUnitsPerMs;
            DepthLoss.Feed(tsMs);
            Volatile.Write(ref _depthNativeTs, tsMs);

            if (TsDebug && Interlocked.Increment(ref _tsDbgD) <= 45)
                Console.WriteLine("ts depth=" + tsMs + " ddropped=" + DepthLoss.Dropped);

            int slot = _depthWrite % SlotCount;
            short[] target;

            lock (Gate)
            {
                target = _depth[slot];

                if (target == null)
                    return;
            }

            Marshal.Copy(data, target, 0, target.Length);

            lock (Gate)
            {
                if (_depth[slot] == target)
                {
                    Volatile.Write(ref _depthPublished, slot);
                    _depthAt = DateTime.UtcNow;
                    Volatile.Write(ref _depthPublishedTs, tsMs);
                }

                _depthWrite = slot + 1;
            }

            Interlocked.Increment(ref _depthFrames);
        }

        /// <summary>
        /// Devuelve las referencias a los ultimos buffers completos (sin copiar).
        /// El llamante no debe modificarlos: los callbacks escriben en otro slot
        /// hasta tres frames despues de publicar este.
        ///
        /// La profundidad es opcional en la entrega: si falta o esta vieja se
        /// devuelve video con depth=null (el host cae a Z por tamano de cara).
        /// Antes, una profundidad obsoleta devolvia false y bloqueaba todo el
        /// tracking RGB (auditoria de captura, criterio "la perdida de
        /// profundidad no bloquea el tracking RGB").
        /// </summary>
        public bool TryGetFrames(out byte[] video, out bool isIr, out short[] depth)
        {
            lock (Gate)
            {
                video = null;
                depth = null;
                isIr = _videoFormat == VideoIr10;

                int vslot = Volatile.Read(ref _videoPublished);

                if (vslot < 0 || _video[vslot] == null)
                    return false;

                if ((DateTime.UtcNow - _videoAt).TotalMilliseconds > MaxAgeMs)
                    return false;

                video = _video[vslot];

                if (DepthEnabled)
                {
                    int dslot = Volatile.Read(ref _depthPublished);

                    if (dslot >= 0 && _depth[dslot] != null
                        && (DateTime.UtcNow - _depthAt).TotalMilliseconds <= MaxAgeMs)
                        depth = _depth[dslot];
                }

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
                    return Volatile.Read(ref _videoPublished) < 0
                        ? 999.0
                        : (DateTime.UtcNow - _videoAt).TotalMilliseconds;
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
                    return !DepthEnabled || Volatile.Read(ref _depthPublished) < 0
                        ? 999.0
                        : (DateTime.UtcNow - _depthAt).TotalMilliseconds;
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
                for (var i = 0; i < SlotCount; i++)
                {
                    _video[i] = null;
                    _depth[i] = null;
                }

                Volatile.Write(ref _videoPublished, -1);
                Volatile.Write(ref _depthPublished, -1);
            }
        }
    }
}
