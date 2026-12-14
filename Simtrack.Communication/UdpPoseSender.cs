using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Simtrack.Communication;

/// <summary>
/// Salida UDP opcional con el mismo paquete que acepta la entrada de tracker
/// externo (48 bytes = 6 double little-endian): X, Y, Z en cm y yaw, pitch,
/// roll en grados. Pensada para OpenTrack u otras apps que escuchen por UDP.
/// </summary>
public sealed class UdpPoseSender : IDisposable
{
    public const int PacketSize = 48;

    private readonly UdpClient _client = new();
    private readonly IPEndPoint _target;

    public UdpPoseSender(string host, int port)
    {
        if (string.IsNullOrWhiteSpace(host))
            host = "127.0.0.1";

        if (port < 1 || port > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));

        _target = new IPEndPoint(Resolve(host), port);
    }

    /// <summary>Codifica la pose en el paquete de 48 bytes.</summary>
    public static byte[] Encode(double x, double y, double z, double yawDeg, double pitchDeg, double rollDeg)
    {
        byte[] buffer = new byte[PacketSize];
        BinaryPrimitives.WriteDoubleLittleEndian(buffer.AsSpan(0), x);
        BinaryPrimitives.WriteDoubleLittleEndian(buffer.AsSpan(8), y);
        BinaryPrimitives.WriteDoubleLittleEndian(buffer.AsSpan(16), z);
        BinaryPrimitives.WriteDoubleLittleEndian(buffer.AsSpan(24), yawDeg);
        BinaryPrimitives.WriteDoubleLittleEndian(buffer.AsSpan(32), pitchDeg);
        BinaryPrimitives.WriteDoubleLittleEndian(buffer.AsSpan(40), rollDeg);
        return buffer;
    }

    public void Send(double x, double y, double z, double yawDeg, double pitchDeg, double rollDeg)
    {
        byte[] packet = Encode(x, y, z, yawDeg, pitchDeg, rollDeg);
        _client.Send(packet, packet.Length, _target);
    }

    private static IPAddress Resolve(string host)
    {
        if (IPAddress.TryParse(host, out IPAddress? address))
            return address;

        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            return IPAddress.Loopback;

        throw new ArgumentException("Host UDP no válido: " + host, nameof(host));
    }

    public void Dispose()
    {
        _client.Dispose();
    }
}
