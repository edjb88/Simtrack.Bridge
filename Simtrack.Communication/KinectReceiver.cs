using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Simtrack.Core.Models;

namespace Simtrack.Communication;

/// <summary>
/// Recibe la pose del puente Kinect (Simtrack.KinectHost.exe) por UDP 4246.
/// Formato de 48 bytes: 6 double little-endian
/// (X, Y, Z en centímetros y Yaw, Pitch, Roll en grados).
/// </summary>
public sealed class KinectReceiver : IDisposable
{
    public const int PosePort = 4246;
    public const int PacketSize = 48;

    /// <summary>Paquete con marca de tiempo de captura al final (6 doubles + ms).</summary>
    public const int PacketSizeWithStamp = 56;

    /// <summary>Paquete actual: 6 doubles + marca de tiempo + número de secuencia.</summary>
    public const int PacketSizeWithSeq = 64;

    /// <summary>Paquete actual con calidad: 6 doubles + marca + secuencia + calidad.</summary>
    public const int PacketSizeWithQuality = 72;

    /// <summary>Paquete actual con calidad por eje: 72 + yaw + pitch + roll.</summary>
    public const int PacketSizeWithAxisQuality = 96;

    private double _lastSeq;

    private readonly object _gate = new();

    private UdpClient? _client;
    private CancellationTokenSource? _cancellation;
    private Task? _task;

    private long _packets;
    private long _rejected;
    private DateTime _lastPacketAt = DateTime.MinValue;

    public event Action<HeadPose>? PoseReceived;
    public event Action<string>? LogReceived;

    public bool IsRunning
    {
        get { lock (_gate) { return _cancellation is not null; } }
    }

    public long PacketsReceived => Interlocked.Read(ref _packets);
    public long PacketsRejected => Interlocked.Read(ref _rejected);

    public DateTime LastPacketAt
    {
        get { lock (_gate) { return _lastPacketAt; } }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_cancellation is not null)
                return;

            var client = new UdpClient(AddressFamily.InterNetwork);
            client.Client.ReceiveBufferSize = 64 * 1024;
            client.Client.Bind(new IPEndPoint(IPAddress.Loopback, PosePort));

            _client = client;
            _cancellation = new CancellationTokenSource();
            _task = ReceiveAsync(client, _cancellation.Token);

            LogReceived?.Invoke($"Escuchando pose del Kinect en UDP {PosePort}.");
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cancellation;
        UdpClient? client;
        Task? task;

        lock (_gate)
        {
            cancellation = _cancellation;
            client = _client;
            task = _task;

            _cancellation = null;
            _client = null;
            _task = null;
        }

        if (cancellation is null)
            return;

        cancellation.Cancel();
        client?.Dispose();

        try
        {
            task?.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
        }

        cancellation.Dispose();
    }

    private async Task ReceiveAsync(UdpClient client, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                UdpReceiveResult result = await client.ReceiveAsync(cancellationToken).ConfigureAwait(false);

                HeadPose? pose = TryParse(result.Buffer);

                if (pose is null)
                {
                    Interlocked.Increment(ref _rejected);
                    continue;
                }

                Interlocked.Increment(ref _packets);

                lock (_gate)
                {
                    _lastPacketAt = DateTime.UtcNow;
                }

                PoseReceived?.Invoke(pose);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            LogReceived?.Invoke($"Error en la pose del Kinect: {ex.Message}");
        }
    }

    private static double ReadQuality(byte[] data, int offset)
    {
        double q = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(offset, 8)));

        return double.IsFinite(q) ? Math.Clamp(q, 0.0, 1.0) : double.NaN;
    }

    private HeadPose? TryParse(byte[] data)
    {
        bool conMarca = data.Length == PacketSizeWithStamp || data.Length == PacketSizeWithSeq
                        || data.Length == PacketSizeWithQuality || data.Length == PacketSizeWithAxisQuality;

        if (data.Length != PacketSize && !conMarca)
            return null;

        var values = new double[6];

        for (var i = 0; i < 6; i++)
        {
            long bits = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(i * 8, 8));
            values[i] = BitConverter.Int64BitsToDouble(bits);

            if (!double.IsFinite(values[i]))
                return null;
        }

        // Rangos plausibles (cm y grados): una pose absurda se descarta.
        if (Math.Abs(values[0]) > 300 || Math.Abs(values[1]) > 300 || Math.Abs(values[2]) > 1000 ||
            Math.Abs(values[3]) > 180 || Math.Abs(values[4]) > 180 || Math.Abs(values[5]) > 180)
            return null;

        DateTime? captura = null;

        if (conMarca)
        {
            long bits = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(48, 8));
            double ms = BitConverter.Int64BitsToDouble(bits);

            if (double.IsFinite(ms) && ms > 0)
            {
                try
                {
                    captura = new DateTime((long)(ms * 10000.0), DateTimeKind.Utc);
                }
                catch
                {
                    captura = null;
                }
            }
        }

        // Numero de secuencia: se descartan duplicados y paquetes fuera de orden.
        if (data.Length == PacketSizeWithSeq || data.Length == PacketSizeWithQuality || data.Length == PacketSizeWithAxisQuality)
        {
            long seqBits = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(56, 8));
            double seq = BitConverter.Int64BitsToDouble(seqBits);

            if (double.IsFinite(seq) && seq > 0)
            {
                if (seq <= _lastSeq && (_lastSeq - seq) < 1000.0)
                    return null;

                _lastSeq = seq;
            }
        }

        double quality = 1.0;
        double qYaw = double.NaN, qPitch = double.NaN, qRoll = double.NaN;

        if (data.Length == PacketSizeWithQuality || data.Length == PacketSizeWithAxisQuality)
        {
            long qualityBits = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(64, 8));
            double q = BitConverter.Int64BitsToDouble(qualityBits);

            if (double.IsFinite(q))
                quality = Math.Clamp(q, 0.0, 1.0);
        }

        if (data.Length == PacketSizeWithAxisQuality)
        {
            qYaw = ReadQuality(data, 72);
            qPitch = ReadQuality(data, 80);
            qRoll = ReadQuality(data, 88);
        }

        return new HeadPose
        {
            X = values[0],
            Y = values[1],
            Z = values[2],
            YawDeg = values[3],
            PitchDeg = values[4],
            RollDeg = values[5],
            ReceivedAt = DateTime.UtcNow,
            CaptureAt = captura,
            Source = "Kinect",
            Quality = quality,
            QualityYaw = qYaw,
            QualityPitch = qPitch,
            QualityRoll = qRoll
        };
    }

    public void Dispose()
    {
        Stop();
    }
}
