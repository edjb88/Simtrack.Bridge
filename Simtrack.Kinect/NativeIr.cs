using System;
using System.Runtime.InteropServices;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Captura del flujo infrarrojo del Kinect v1 con la API nativa de
    /// Kinect10.dll (INuiSensor), sin pasar por el SDK gestionado.
    /// Es lo mismo que hace KinectCam por dentro.
    /// </summary>
    internal sealed class NativeIr : IDisposable
    {
        public const int ImageTypeInfrared = 5;
        public const int Resolution640x480 = 2;

        [DllImport("Kinect10.dll")]
        private static extern int NuiGetSensorCount(out int pCount);

        [DllImport("Kinect10.dll")]
        private static extern int NuiCreateSensorByIndex(int index, out IntPtr ppSensor);

        private IntPtr _sensor;
        private IntPtr _stream;
        private IntPtr _depthStream;
        private IntPtr _colorStream;
        private IntPtr _vtable;
        private IntPtr _textureVtable;

        private InitializeDelegate _initialize;
        private ShutdownDelegate _shutdown;
        private ImageStreamOpenDelegate _streamOpen;
        private ImageStreamGetNextFrameDelegate _getNextFrame;
        private ImageStreamReleaseFrameDelegate _releaseFrame;
        private ReleaseDelegate _release;
        private LockRectDelegate _lockRect;
        private SetAngleDelegate _setAngle;
        private GetAngleDelegate _getAngle;
        private GetLevelCountDelegate _getLevelCount;
        private GetLevelDescDelegate _getLevelDesc;
        private UnlockRectDelegate _unlockRect;

        private readonly byte[] _frameBuffer = new byte[128];
        private readonly byte[] _lockedRect = new byte[16];

        public int Width { get; private set; }
        public int Height { get; private set; }

        public bool IsOpen
        {
            get { return _sensor != IntPtr.Zero && _stream != IntPtr.Zero; }
        }

        public bool ColorMode { get; private set; }

        public void Open()
        {
            Open(false);
        }

        public void Open(bool colorMode)
        {
            ColorMode = colorMode;
            int count;
            Console.WriteLine("IR: NuiGetSensorCount...");
            int hr = NuiGetSensorCount(out count);
            Console.WriteLine("IR: sensores=" + count + " hr=0x" + hr.ToString("X8"));

            if (hr < 0 || count <= 0)
                throw new InvalidOperationException("No hay ningun sensor Kinect (HRESULT " + hr + ").");

            Console.WriteLine("IR: NuiCreateSensorByIndex...");
            hr = NuiCreateSensorByIndex(0, out _sensor);
            Console.WriteLine("IR: sensor=0x" + _sensor.ToString("X") + " hr=0x" + hr.ToString("X8"));

            if (hr < 0 || _sensor == IntPtr.Zero)
                throw new InvalidOperationException("NuiCreateSensorByIndex fallo (HRESULT " + hr + ").");

            Console.WriteLine("IR: leyendo vtable...");
            _vtable = Marshal.ReadIntPtr(_sensor);
            Console.WriteLine("IR: vtable=0x" + _vtable.ToString("X"));

            _initialize = GetDelegate<InitializeDelegate>(3);
            _shutdown = GetDelegate<ShutdownDelegate>(4);
            _streamOpen = GetDelegate<ImageStreamOpenDelegate>(6);
            _getNextFrame = GetDelegate<ImageStreamGetNextFrameDelegate>(9);
            _releaseFrame = GetDelegate<ImageStreamReleaseFrameDelegate>(10);
            _release = GetDelegate<ReleaseDelegate>(2);
            _setAngle = GetDelegate<SetAngleDelegate>(14);
            _getAngle = GetDelegate<GetAngleDelegate>(15);

            Console.WriteLine("IR: NuiInitialize...");
            // 0x2 color/IR + 0x20 profundidad, en una sola inicializacion.
            hr = _initialize(_sensor, 0x22);

            if (hr < 0)
                hr = _initialize(_sensor, 0x2);
            Console.WriteLine("IR: init hr=0x" + hr.ToString("X8"));

            if (hr < 0)
            {
                hr = _initialize(_sensor, 0x20);
                Console.WriteLine("IR: init alternativo hr=0x" + hr.ToString("X8"));
            }

            if (hr < 0)
            {
                _shutdown(_sensor);
                hr = _initialize(_sensor, 0x04);
            }

            if (hr < 0)
                throw new InvalidOperationException("NuiInitialize fallo (HRESULT 0x" + hr.ToString("X8") + ").");

            int imageType = colorMode ? 1 : ImageTypeInfrared;
            Console.WriteLine("IR: NuiImageStreamOpen tipo " + imageType + "...");
            hr = _streamOpen(_sensor, imageType, Resolution640x480, 0, 2, IntPtr.Zero, out _stream);
            Console.WriteLine("IR: stream=0x" + _stream.ToString("X") + " hr=0x" + hr.ToString("X8"));

            if (hr < 0 || _stream == IntPtr.Zero)
                throw new InvalidOperationException("NuiImageStreamOpen (IR) fallo (HRESULT 0x" + hr.ToString("X8") + ").");

            Width = 640;
            Height = 480;

            try
            {
                hr = _streamOpen(_sensor, 4 /* DEPTH */, Resolution640x480, 0, 2, IntPtr.Zero, out _depthStream);

                if (hr < 0)
                {
                    _depthStream = IntPtr.Zero;
                    Console.WriteLine("IR: profundidad no disponible (0x" + hr.ToString("X8") + ")");
                }
                else
                {
                    Console.WriteLine("IR: profundidad abierta.");
                }
            }
            catch (Exception ex)
            {
                _depthStream = IntPtr.Zero;
                Console.WriteLine("IR: profundidad no disponible: " + ex.Message);
            }
        }

        private T GetDelegate<T>(int slot) where T : class
        {
            IntPtr fn = Marshal.ReadIntPtr(_vtable, slot * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer(fn, typeof(T)) as T;
        }

        /// <summary>Lee un fotograma IR. Devuelve null si no hay ninguno.</summary>
        private int _debugCalls;
        private int _colorLogged;

        public bool HasDepth
        {
            get { return _depthStream != IntPtr.Zero; }
        }

        public byte[] GetFrame(int timeoutMs)
        {
            return GetFrameFrom(_stream, timeoutMs, ColorMode ? 4 : 2);
        }

        public byte[] GetDepthFrame(int timeoutMs)
        {
            if (_depthStream == IntPtr.Zero)
                return null;

            return GetFrameFrom(_depthStream, timeoutMs, 2);
        }

        public bool HasColor
        {
            get { return ColorMode && _stream != IntPtr.Zero; }
        }

        public int ColorPitch { get; private set; }
        public int ColorBytes { get; private set; }

        public byte[] GetColorFrame(int timeoutMs)
        {
            if (!ColorMode || _stream == IntPtr.Zero)
                return null;

            return GetFrameFrom(_stream, timeoutMs, 4);
        }

        private byte[] GetFrameFrom(IntPtr stream, int timeoutMs, int bytesPerPixel)
        {
            if (!IsOpen || stream == IntPtr.Zero)
                return null;

            int hr = _getNextFrame(_sensor, stream, (uint)timeoutMs, _frameBuffer);

            if (_debugCalls < 2)
            {
                Console.WriteLine("IR frame hr=0x" + hr.ToString("X8"));
                _debugCalls++;
            }

            if (hr < 0)
                return null;

            IntPtr texture = Marshal.ReadIntPtr(_frameBuffer, 24);

            if (texture == IntPtr.Zero)
            {
                _releaseFrame(_sensor, stream, _frameBuffer);
                return null;
            }

            _textureVtable = Marshal.ReadIntPtr(texture);

            if (_lockRect == null)
            {
                // Orden real comprobado durante el desarrollo: LockRect en el slot 5.
                IntPtr lockPtr = Marshal.ReadIntPtr(_textureVtable, 5 * IntPtr.Size);
                IntPtr unlockPtr = Marshal.ReadIntPtr(_textureVtable, 4 * IntPtr.Size);

                IntPtr countPtr = Marshal.ReadIntPtr(_textureVtable, 3 * IntPtr.Size);
                IntPtr descPtr = Marshal.ReadIntPtr(_textureVtable, 6 * IntPtr.Size);

                _lockRect = (LockRectDelegate)Marshal.GetDelegateForFunctionPointer(lockPtr, typeof(LockRectDelegate));
                _unlockRect = (UnlockRectDelegate)Marshal.GetDelegateForFunctionPointer(unlockPtr, typeof(UnlockRectDelegate));
                _getLevelCount = (GetLevelCountDelegate)Marshal.GetDelegateForFunctionPointer(countPtr, typeof(GetLevelCountDelegate));
                _getLevelDesc = (GetLevelDescDelegate)Marshal.GetDelegateForFunctionPointer(descPtr, typeof(GetLevelDescDelegate));

                if (_debugCalls < 2)
                {
                    try
                    {
                        var desc = new byte[8];
                        int descHr = _getLevelDesc(texture, 0, desc);
                        Console.WriteLine("IR textura descHr=0x" + descHr.ToString("X8") +
                                          " ancho=" + BitConverter.ToUInt32(desc, 0) +
                                          " alto=" + BitConverter.ToUInt32(desc, 4));
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("IR textura: " + ex.Message);
                    }
                }
            }

            hr = _lockRect(texture, 0, _lockedRect, IntPtr.Zero, 0);

            if (hr < 0)
            {
                _releaseFrame(_sensor, stream, _frameBuffer);
                return null;
            }

            int pitch = BitConverter.ToInt32(_lockedRect, 0);
            int sizeLocked = BitConverter.ToInt32(_lockedRect, 4);
            ColorPitch = pitch;

            if (stream == _colorStream && _colorLogged == 0)
            {
                Console.WriteLine("IR: color pitch=" + pitch + " size=" + sizeLocked + " bpp=" + bytesPerPixel);
                _colorLogged = 1;
            }
            int size = BitConverter.ToInt32(_lockedRect, 4);
            IntPtr bits = Marshal.ReadIntPtr(_lockedRect, 8);

            byte[] result = null;

            try
            {
                if (size > 0 && bits != IntPtr.Zero)
                {
                    ColorBytes = size;
                    var raw = new byte[Width * Height * bytesPerPixel];
                    int rowBytes = Width * bytesPerPixel;

                    for (var y = 0; y < Height; y++)
                    {
                        IntPtr source = IntPtr.Add(bits, y * pitch);
                        Marshal.Copy(source, raw, y * rowBytes, Math.Min(rowBytes, size - y * pitch));
                    }

                    result = raw;
                }
            }
            catch
            {
                result = null;
            }
            finally
            {
                _unlockRect(texture, 0);
                _releaseFrame(_sensor, stream, _frameBuffer);
            }

            return result;
        }

        /// <summary>Inclina el motor de la camara (grados; rango tipico -27..27).</summary>
        public int SetAngle(int degrees)
        {
            if (_setAngle == null || _sensor == IntPtr.Zero)
                return -1;

            return _setAngle(_sensor, degrees);
        }

        public int GetAngle()
        {
            int angle = 0;

            if (_getAngle != null && _sensor != IntPtr.Zero)
                _getAngle(_sensor, ref angle);

            return angle;
        }

        public void Close()
        {
            if (_sensor != IntPtr.Zero)
            {
                try
                {
                    _colorStream = IntPtr.Zero;

                    if (_shutdown != null)
                        _shutdown(_sensor);

                    if (_release != null)
                        _release(_sensor);
                }
                catch
                {
                }

                _sensor = IntPtr.Zero;
                _stream = IntPtr.Zero;
            }
        }

        public void Dispose()
        {
            Close();
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int InitializeDelegate(IntPtr self, uint flags);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void ShutdownDelegate(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ImageStreamOpenDelegate(IntPtr self, int imageType, int resolution, uint flags, uint limit, IntPtr nextFrameEvent, out IntPtr stream);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ImageStreamGetNextFrameDelegate(IntPtr self, IntPtr stream, uint waitMs, [In, Out] byte[] frame);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ImageStreamReleaseFrameDelegate(IntPtr self, IntPtr stream, [In, Out] byte[] frame);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int LockRectDelegate(IntPtr self, uint level, [In, Out] byte[] lockedRect, IntPtr rect, uint flags);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int UnlockRectDelegate(IntPtr self, uint level);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetLevelCountDelegate(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetLevelDescDelegate(IntPtr self, uint level, [In, Out] byte[] desc);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint ReleaseDelegate(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetAngleDelegate(IntPtr self, int degrees);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetAngleDelegate(IntPtr self, ref int degrees);
    }
}
