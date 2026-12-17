using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Simtrack.Kinect
{
    /// <summary>
    /// Fuente de frames que consume el bucle del host. La implementan el
    /// Kinect real (FreenectHost) y la reproduccion de sesiones grabadas
    /// (SessionReplayer), para poder comparar vias sobre el mismo input sin
    /// sensor (FakeNect; ver PRUEBAS.md seccion 21).
    /// </summary>
    internal interface IKinectSource : IDisposable
    {
        void Open();
        void SetIrMode(bool infrarrojos);
        bool TryGetFrames(out byte[] video, out bool isIr, out short[] depth);
        bool WaitForFrames(int timeoutMs);
        long VideoFrameCount { get; }
        long DepthFrames { get; }
        double VideoAgeMs { get; }
        double DepthAgeMs { get; }
        double GetTilt();
        void SetTilt(double degrees);
        int VideoWidth { get; }
        int VideoHeight { get; }
    }

    /// <summary>
    /// Grabador de sesiones crudas del Kinect (formato SKREC01). Guarda los
    /// frames TAL Y CUAL como los consume el bucle (video RGB o IR +
    /// profundidad en mm), con el delta de tiempo entre eventos, para poder
    /// reproducirlos depois al mismo ritmo sin sensor.
    ///
    /// Fichero binario little-endian, sin compresion:
    ///   Cabecera (28 bytes):
    ///     8   magico "SKREC01\0"
    ///     4   int32 ancho de video (px)
    ///     4   int32 alto de video (px)
    ///     4   int32 profundidad activada (1/0)
    ///     8   double angulo del motor (grados) en el momento de grabar
    ///   Evento (repetido):
    ///     4   int32 dtMs: milisegundos desde el evento anterior
    ///     4   int32 tipo: 0 = video RGB (ancho*alto*3, BGR),
    ///                     1 = video IR (640x488x2, 10 bits empaquetados: el
    ///                         modo IR_10_BIT no es 640x480; el replay infiere
    ///                         el alto del primer evento IR),
    ///                     2 = profundidad (ancho*alto*2 bytes, shorts en mm)
    ///     4   int32 longitud del payload en bytes
    ///     N   payload (copiado del buffer del sensor: bit-exacto)
    ///
    /// Tamano a 30 fps (640x480): RGB+profundidad ~46 MB/s (~2,7 GB/min);
    /// solo RGB ~27,6 MB/s; IR+profundidad ~36,9 MB/s. Se escribe con flush
    /// por evento (~50 escrituras/s): hace falta disco de ~50 MB/s. Las
    /// grabaciones son datos locales, estan ignoradas por git (*.skrec) y
    /// nunca entran en el instalador.
    /// </summary>
    internal sealed class SessionRecorder : IDisposable
    {
        public const string Magic = "SKREC01";

        private const int KindRgb = 0;
        private const int KindIr = 1;
        private const int KindDepth = 2;

        private readonly FileStream _stream;
        private readonly BinaryWriter _writer;
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private byte[] _videoScratch;
        private byte[] _depthScratch;
        private long _lastMs;
        private int _disposed;

        public SessionRecorder(string path, int width, int height, bool depthEnabled, double tiltDegrees)
        {
            _stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
            _writer = new BinaryWriter(_stream);

            byte[] magic = new byte[8];
            byte[] text = System.Text.Encoding.ASCII.GetBytes(Magic);
            Array.Copy(text, magic, text.Length); // 7 caracteres; el octeto queda 0
            _writer.Write(magic);
            _writer.Write(width);
            _writer.Write(height);
            _writer.Write(depthEnabled ? 1 : 0);
            _writer.Write(tiltDegrees);
            _writer.Flush();

            // Un solo buffer de video dimensionado al tipo mayor (RGB) sirve
            // para ambos modos; el de profundidad se escribe como bytes.
            _videoScratch = new byte[width * height * 3];
            _depthScratch = new byte[width * height * 2];
            _lastMs = _watch.ElapsedMilliseconds;
        }

        /// <summary>
        /// Registra un frame de video. Copia el payload antes de tocar el
        /// disco: el doble buffer del sensor se sobrescribe en cuanto llega
        /// el frame siguiente.
        /// </summary>
        public void AddVideo(bool isIr, byte[] video)
        {
            if (_disposed != 0 || video == null)
                return;

            int length = video.Length;

            if (length > _videoScratch.Length)
                Array.Resize(ref _videoScratch, length);

            Buffer.BlockCopy(video, 0, _videoScratch, 0, length);
            WriteEvent(isIr ? KindIr : KindRgb, _videoScratch, length);
        }

        /// <summary>Registra un frame de profundidad (short[] en mm).</summary>
        public void AddDepth(short[] depth)
        {
            if (_disposed != 0 || depth == null)
                return;

            int bytes = depth.Length * 2;

            if (bytes > _depthScratch.Length)
                Array.Resize(ref _depthScratch, bytes);

            Buffer.BlockCopy(depth, 0, _depthScratch, 0, bytes);
            WriteEvent(KindDepth, _depthScratch, bytes);
        }

        private void WriteEvent(int kind, byte[] payload, int length)
        {
            long now = _watch.ElapsedMilliseconds;
            int dt = (int)(now - _lastMs);
            _lastMs = now;

            _writer.Write(dt);
            _writer.Write(kind);
            _writer.Write(length);
            _writer.Write(payload, 0, length);
            _writer.Flush();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try { _writer.Flush(); } catch { }
            try { _writer.Dispose(); } catch { }
            try { _stream.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// Reproduce una grabacion SKREC01 sin sensor Kinect. Entrega los frames
    /// en el mismo orden y con el mismo ritmo (dt) que se grabaron, de modo
    /// que el bucle del host ve entradas bit-exactas y el filtrado (One Euro,
    /// ruido de profundidad) evoluciona igual que en la sesion en vivo. Al
    /// agotar el fichero, Eof pasa a true y el bucle del host termina solo.
    ///
    /// El ritmo se reproduce con Thread.Sleep: la resolucion del reloj de
    /// Windows (~15 ms) introduce una desviacion pequena por evento; por eso
    /// el criterio de aceptacion compara landmarklog bit-exacto y pose con
    /// tolerancia (PRUEBAS.md seccion 21).
    /// </summary>
    internal sealed class SessionReplayer : IKinectSource
    {
        private const int KindRgb = 0;
        private const int KindIr = 1;
        private const int KindDepth = 2;

        private readonly FileStream _stream;
        private readonly int _width;
        private readonly int _height;
        private readonly bool _depthEnabled;
        private readonly double _tilt;

        private readonly byte[] _intScratch = new byte[4];
        private readonly byte[] _dblScratch = new byte[8];
        private byte[] _videoScratch;
        private byte[] _depthBytes;
        private short[] _depthScratch;

        private byte[] _video;
        private short[] _depth;
        private bool _isIr;

        // El modo IR_10_BIT de libfreenect es 640x488, no el 640x480 de la
        // cabecera. El alto IR se infiere del primer evento IR y se valida
        // contra el resto (bloqueos 34: antes todo IR fallaba la comprobacion
        // de longitud y el replay declaraba danada una sesion valida).
        private int _irHeight;
        private long _videoFrames;
        private long _depthFrames;
        private DateTime _lastVideoAt = DateTime.MinValue;
        private DateTime _lastDepthAt = DateTime.MinValue;
        private DateTime _lastDeliveryUtc = DateTime.MinValue;
        private bool _eof;
        private int _disposed;

        public bool Eof { get { return _eof; } }
        public int VideoWidth { get { return _width; } }

        // Alto del frame de video ACTUAL: el IR es 640x488 (modo IR_10_BIT),
        // el RGB es el alto de cabecera (640x480). El bucle del host convierte
        // el IR con estas dimensiones, asi que deben ser las del frame entregado.
        public int VideoHeight { get { return _isIr && _irHeight > 0 ? _irHeight : _height; } }
        public long VideoFrameCount { get { return _videoFrames; } }
        public long DepthFrames { get { return _depthFrames; } }

        public double VideoAgeMs
        {
            get
            {
                return _lastVideoAt == DateTime.MinValue
                    ? 999.0
                    : (DateTime.UtcNow - _lastVideoAt).TotalMilliseconds;
            }
        }

        public double DepthAgeMs
        {
            get
            {
                return !_depthEnabled || _lastDepthAt == DateTime.MinValue
                    ? 999.0
                    : (DateTime.UtcNow - _lastDepthAt).TotalMilliseconds;
            }
        }

        public SessionReplayer(string path)
        {
            _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);

            byte[] magic = new byte[8];

            try
            {
                ReadExact(magic, 8);
            }
            catch (EndOfStreamException)
            {
                _stream.Dispose();
                throw new InvalidDataException("Grabacion vacia o truncada: " + path);
            }

            if (magic[7] != 0 || System.Text.Encoding.ASCII.GetString(magic, 0, 7) != SessionRecorder.Magic)
            {
                _stream.Dispose();
                throw new InvalidDataException("El fichero no es una grabacion SKREC01: " + path);
            }

            _width = ReadInt32();
            _height = ReadInt32();
            _depthEnabled = ReadInt32() != 0;
            _tilt = ReadDouble();

            if (_width <= 0 || _height <= 0)
            {
                _stream.Dispose();
                throw new InvalidDataException("Dimensiones de video no validas en la cabecera: " + path);
            }

            _videoScratch = new byte[_width * _height * 3];
            _depthBytes = new byte[_width * _height * 2];
            _depthScratch = new short[_width * _height];
        }

        public void Open()
        {
            // La cabecera ya se leyo en el constructor; no hay sensor que abrir.
        }

        public void SetIrMode(bool infrarrojos)
        {
            // Sin sensor: el modo de video (RGB/IR) lo marca cada frame grabado.
        }

        public void SetTilt(double degrees)
        {
            // Sin motor: el angulo grabado en la cabecera se usa tal cual.
        }

        public double GetTilt()
        {
            return _tilt;
        }

        public bool TryGetFrames(out byte[] video, out bool isIr, out short[] depth)
        {
            video = null;
            depth = null;
            isIr = _isIr;

            // Entrega eventos hasta tener video nuevo o agotar la grabacion.
            // Los eventos de profundidad se entregan por el camino, igual que
            // en vivo: el bucle solo procesa cuando hay video nuevo.
            bool gotVideo = false;

            while (!_eof && !gotVideo)
            {
                int dtMs;
                int kind;
                int length;

                try
                {
                    dtMs = ReadInt32();
                    kind = ReadInt32();
                    length = ReadInt32();
                }
                catch (EndOfStreamException)
                {
                    _eof = true;
                    break;
                }

                // Ritmo grabado: este evento se entrega dtMs despues del
                // anterior (dt se toma al leer la cabecera del evento).
                DateTime due = _lastDeliveryUtc.AddMilliseconds(dtMs);
                double restMs = (due - DateTime.UtcNow).TotalMilliseconds;

                if (restMs > 1.0)
                    Thread.Sleep((int)restMs);

                DateTime now = DateTime.UtcNow;

                if (kind == KindRgb || kind == KindIr)
                {
                    // Longitud esperada: RGB es ancho*alto*3 (cabecera). IR es
                    // 640x488*2: el alto no esta en la cabecera, se infiere del
                    // primer evento IR y los siguientes deben coincidir.
                    int expected;

                    if (kind == KindIr)
                    {
                        if (_irHeight == 0)
                        {
                            if (length <= 0 || length % (_width * 2) != 0)
                            {
                                Console.WriteLine("Replay: frame IR danado (longitud " + length +
                                    "); termino la reproduccion.");
                                _eof = true;
                                break;
                            }

                            _irHeight = length / (_width * 2);
                        }

                        expected = _width * _irHeight * 2;
                    }
                    else
                    {
                        expected = _width * _height * 3;
                    }

                    if (length != expected)
                    {
                        Console.WriteLine("Replay: frame de video danado (longitud " + length +
                            ", se esperaban " + expected + "); termino la reproduccion.");
                        _eof = true;
                        break;
                    }

                    if (_videoScratch.Length < expected)
                        _videoScratch = new byte[expected];

                    ReadExact(_videoScratch, expected);

                    _video = _videoScratch;
                    _isIr = kind == KindIr;
                    _videoFrames++;
                    _lastVideoAt = now;
                    gotVideo = true;
                }
                else if (kind == KindDepth)
                {
                    int expected = _width * _height * 2;

                    if (length != expected || _depthBytes.Length < expected)
                    {
                        Console.WriteLine("Replay: frame de profundidad danado (longitud " +
                            length + "); termino la reproduccion.");
                        _eof = true;
                        break;
                    }

                    ReadExact(_depthBytes, expected);
                    Buffer.BlockCopy(_depthBytes, 0, _depthScratch, 0, expected);
                    _depth = _depthScratch;
                    _depthFrames++;
                    _lastDepthAt = now;
                }
                else
                {
                    // Tipo desconocido (formato futuro): se salta el payload.
                    SkipExact(length);
                }

                _lastDeliveryUtc = now;
            }

            if (_eof)
                return false;

            if (_video == null)
                return false;

            // Mismas reglas de frescura que el sensor real (FreenectHost.MaxAgeMs,
            // 500 ms por defecto).
            if ((DateTime.UtcNow - _lastVideoAt).TotalMilliseconds > FreenectHost.MaxAgeMs)
                return false;

            // La profundidad es opcional en la entrega, igual que en el sensor
            // vivo: si falta o esta vieja se devuelve el video con depth=null
            // (el host cae a Z por tamano de cara). Antes una profundidad
            // obsoleta devolvia false y bloqueaba todo el tracking RGB.
            if (_depthEnabled
                && _depth != null
                && (DateTime.UtcNow - _lastDepthAt).TotalMilliseconds <= FreenectHost.MaxAgeMs)
                depth = _depth;

            video = _video;
            isIr = _isIr;
            return true;
        }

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

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try { _stream.Dispose(); } catch { }
        }

        private int ReadInt32()
        {
            ReadExact(_intScratch, 4);
            return _intScratch[0] | (_intScratch[1] << 8) | (_intScratch[2] << 16) | (_intScratch[3] << 24);
        }

        private double ReadDouble()
        {
            ReadExact(_dblScratch, 8);
            return BitConverter.ToDouble(_dblScratch, 0); // x64: little endian
        }

        private void ReadExact(byte[] buffer, int count)
        {
            int done = 0;

            while (done < count)
            {
                int n = _stream.Read(buffer, done, count - done);

                if (n <= 0)
                    throw new EndOfStreamException();

                done += n;
            }
        }

        private void SkipExact(int count)
        {
            long remaining = count;
            byte[] skip = new byte[4096];

            while (remaining > 0)
            {
                int n = _stream.Read(skip, 0, (int)Math.Min(remaining, skip.Length));

                if (n <= 0)
                    throw new EndOfStreamException();

                remaining -= n;
            }
        }
    }
}