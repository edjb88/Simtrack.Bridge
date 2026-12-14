using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Simtrack.Core.Models;

namespace Simtrack.Communication;

/// <summary>
/// Recibe la pose de un tracker externo compatible con OpenTrack por UDP 4247.
///
/// Por seguridad solo escucha en loopback (127.0.0.1): un tracker externo debe
/// correr en el mismo PC. El formato son 6 doubles little-endian (x, y, z,
/// yaw, pitch, roll). Las unidades son explícitas (por defecto metros y
/// radianes, como OpenTrack) y se configuran en los ajustes; no se adivinan
/// por la magnitud del valor.
/// </summary>
public sealed class ExternalPoseReceiver : IDisposable
{
    public const int DefaultPort = 4247;

    private readonly object _gate = new();
    private readonly int _port;
    private readonly IPAddress _bindAddress;

    private UdpClient? _client;
    private CancellationTokenSource? _cancellation;
    private Task? _task;

    private long _packets;
    private long _rejected;
    private DateTime _lastPacketAt = DateTime.MinValue;
    private IPAddress? _remoteAddress;

    public ExternalPoseReceiver(int port = DefaultPort, IPAddress? bindAddress = null)
    {
        _port = port;
        _bindAddress = bindAddress ?? IPAddress.Loopback;
    }

    public event Action<HeadPose>? PoseReceived;
    public event Action<string>? LogReceived;

    /// <summary>Unidades de posición del emisor: "m" o "cm".</summary>
    public string PositionUnit { get; set; } = "m";

    /// <summary>Unidades de ángulo del emisor: "rad" o "deg".</summary>
    public string AngleUnit { get; set; } = "rad";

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

    public IPAddress? RemoteAddress
    {
        get { lock (_gate) { return _remoteAddress; } }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_cancellation is not null)
                return;

            var client = new UdpClient(AddressFamily.InterNetwork);
            client.Client.ReceiveBufferSize = 64 * 1024;
            client.Client.Bind(new IPEndPoint(_bindAddress, _port));

            _client = client;
            _cancellation = new CancellationTokenSource();
            _task = ReceiveAsync(client, _cancellation.Token);

            LogReceived?.Invoke($"Escuchando tracker externo (OpenTrack) en UDP {_port} ({_bindAddress}).");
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
                    _remoteAddress = result.RemoteEndPoint.Address;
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
            LogReceived?.Invoke($"Error en tracker externo: {ex.Message}");
        }
    }

    private HeadPose? TryParse(byte[] data)
    {
        if (data.Length < 48)
            return null;

        var values = new double[6];

        for (var i = 0; i < 6; i++)
        {
            long bits = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(i * 8, 8));
            values[i] = BitConverter.Int64BitsToDouble(bits);

            if (!double.IsFinite(values[i]))
                return null;
        }

        double x = values[0];
        double y = values[1];
        double z = values[2];

        // Unidades explícitas: por defecto OpenTrack (metros y radianes).
        if (!string.Equals(PositionUnit, "cm", StringComparison.OrdinalIgnoreCase))
        {
            x *= 100.0;
            y *= 100.0;
            z *= 100.0;
        }

        double yaw = values[3];
        double pitch = values[4];
        double roll = values[5];

        if (!string.Equals(AngleUnit, "deg", StringComparison.OrdinalIgnoreCase))
        {
            const double radToDeg = 180.0 / Math.PI;
            yaw *= radToDeg;
            pitch *= radToDeg;
            roll *= radToDeg;
        }

        // Rangos plausibles: se recorta en vez de propagar valores absurdos.
        x = Math.Clamp(x, -200.0, 200.0);
        y = Math.Clamp(y, -200.0, 200.0);
        z = Math.Clamp(z, -100.0, 300.0);
        yaw = Wrap(yaw);
        pitch = Wrap(pitch);
        roll = Wrap(roll);

        return new HeadPose
        {
            X = x,
            Y = y,
            Z = z,
            YawDeg = yaw,
            PitchDeg = pitch,
            RollDeg = roll,
            ReceivedAt = DateTime.UtcNow,
            Source = "OpenTrack"
        };
    }

    private static double Wrap(double degrees)
    {
        double d = degrees % 360.0;

        if (d > 180.0) d -= 360.0;
        if (d <= -180.0) d += 360.0;

        return d;
    }

    public void Dispose()
    {
        Stop();
    }
}
