using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Simtrack.Communication;

/// <summary>
/// Recibe la telemetría que el host del Kinect envía por UDP 4251 (loopback).
/// No es crítica: si no llega nada, la app funciona igual.
/// </summary>
public sealed class TelemetryReceiver : IDisposable
{
    public const int TelemetryPort = 4251;

    private readonly int _port;
    private readonly object _gate = new();
    private UdpClient? _udp;
    private Thread? _thread;
    private volatile bool _running;

    public TelemetryReceiver(int port = TelemetryPort)
    {
        _port = port;
    }

    public HostTelemetry? Last { get; private set; }
    public DateTime LastAt { get; private set; }
    public long PacketsReceived { get; private set; }

    public event Action<HostTelemetry>? TelemetryReceived;

    public void Start()
    {
        if (_udp is not null)
            return;

        UdpClient udp;

        try
        {
            udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, _port));
        }
        catch
        {
            return;
        }

        lock (_gate)
        {
            _udp = udp;
            _running = true;
        }

        _thread = new Thread(() => Loop(udp)) { IsBackground = true, Name = "Simtrack.Telemetry" };
        _thread.Start();
    }

    private void Loop(UdpClient udp)
    {
        while (_running)
        {
            try
            {
                var remote = new IPEndPoint(IPAddress.Any, 0);
                byte[] data = udp.Receive(ref remote);
                HostTelemetry? telemetry = HostTelemetry.TryParse(Encoding.UTF8.GetString(data));

                if (telemetry is null)
                    continue;

                lock (_gate)
                {
                    Last = telemetry;
                    LastAt = DateTime.UtcNow;
                    PacketsReceived++;
                }

                TelemetryReceived?.Invoke(telemetry);
            }
            catch (SocketException)
            {
                if (!_running)
                    break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                if (!_running)
                    break;
            }
        }
    }

    public void Stop()
    {
        _running = false;

        lock (_gate)
        {
            try { _udp?.Close(); } catch { }
            _udp = null;
        }

        try { _thread?.Join(500); } catch { }
        _thread = null;
    }

    public void Dispose()
    {
        Stop();
    }
}
