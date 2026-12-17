using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Simtrack.Communication;
using Simtrack.Core;
using Simtrack.Core.Models;
using Simtrack.Core.Replay;
using Simtrack.Core.Tracking;
using Simtrack.Kinect;

// Tests mínimos sin framework externo: se ejecutan con
//   dotnet run --project Simtrack.Tests
// y salen con código != 0 si algo falla (lo usa la CI).

int failures = 0;
int passes = 0;

void Check(string name, bool condition, string detail = "")
{
    Console.WriteLine($"{(condition ? "OK  " : "FALLO")} {name}{(detail.Length > 0 ? "  (" + detail + ")" : "")}");
    if (!condition)
        failures++;
    else
        passes++;
}

void Near(string name, double actual, double expected, double tolerance = 0.001)
    => Check(name, Math.Abs(actual - expected) <= tolerance,
        $"esperado {expected:F4}, obtenido {actual:F4}");

static HeadPose Pose(double yawDeg = 0, double pitchDeg = 0, double rollDeg = 0,
    double x = 0, double y = 0, double z = 0, double quality = 1.0) => new()
{
    YawDeg = yawDeg,
    PitchDeg = pitchDeg,
    RollDeg = rollDeg,
    X = x,
    Y = y,
    Z = z,
    Quality = quality,
    ReceivedAt = DateTime.UtcNow
};

static PoseFusion Fusion()
{
    var fusion = new PoseFusion();
    fusion.Settings.RotationSmoothing = 0;
    fusion.Settings.PositionSmoothing = 0;
    fusion.Settings.InvertX = false;
    return fusion;
}

double Deg(double rad) => rad * 180.0 / Math.PI;

// 1. La primera muestra es la referencia: la pose sale centrada.
{
    PoseFusion f = Fusion();
    f.ApplySourcePose(Pose(yawDeg: 12, x: 5, z: 120), TimeSpan.FromMilliseconds(16));
    Near("baseline: yaw centrado", Deg(f.CurrentPose.Yaw), 0);
    Near("baseline: X centrada", f.CurrentPose.X, 0);
    Near("baseline: Z centrada", f.CurrentPose.Z, 0);
}

// 2. Ganancias e inversiones.
{
    PoseFusion f = Fusion();
    f.Settings.GainYaw = 2.0;
    f.Settings.InvertPitch = true;
    f.ApplySourcePose(Pose(), TimeSpan.FromMilliseconds(16));
    f.ApplySourcePose(Pose(yawDeg: 10, pitchDeg: 10), TimeSpan.FromMilliseconds(16));
    Near("ganancia yaw x2", Deg(f.CurrentPose.Yaw), 20);
    Near("inversión pitch", Deg(f.CurrentPose.Pitch), -10);
}

// 3. Una muestra no finita no envenena el filtro.
{
    PoseFusion f = Fusion();
    f.ApplySourcePose(Pose(yawDeg: 5), TimeSpan.FromMilliseconds(16));
    long before = f.SampleCount;
    f.ApplySourcePose(Pose(yawDeg: double.NaN), TimeSpan.FromMilliseconds(16));
    f.ApplySourcePose(Pose(yawDeg: double.PositiveInfinity), TimeSpan.FromMilliseconds(16));
    Check("NaN/Infinity rechazados", f.SampleCount == before);
    Check("pose sigue finita", double.IsFinite(f.CurrentPose.Yaw));
}

// 4. Clamp de posición y wrap de ángulos.
{
    PoseFusion f = Fusion();
    f.ApplySourcePose(Pose(), TimeSpan.FromMilliseconds(16));
    f.ApplySourcePose(Pose(yawDeg: 190, x: 9999, z: 9999), TimeSpan.FromMilliseconds(16));
    Near("yaw 190 -> -170", Deg(f.RawPose.Yaw), -170);
    Near("X acotada a 200", f.RawPose.X, 200);
    Near("Z acotada a 300", f.RawPose.Z, 300);
}

// 5. Zona neutra suave: ganancia smoothstep cerca del centro, meseta fuera.
{
    PoseFusion f = Fusion();
    f.Settings.DeadzoneYawDeg = 2.0;
    f.Settings.RotationSmoothing = 0.0;
    for (int i = 0; i < 60; i++) f.ApplySourcePose(Pose(), TimeSpan.FromMilliseconds(16));
    for (int i = 0; i < 60; i++) f.ApplySourcePose(Pose(yawDeg: 1), TimeSpan.FromMilliseconds(16));
    double small = Deg(f.CurrentPose.Yaw);
    Check("zona neutra suave atenua lo pequeno", small > 0 && small < 0.5);
    for (int i = 0; i < 60; i++) f.ApplySourcePose(Pose(yawDeg: 10), TimeSpan.FromMilliseconds(16));
    Near("zona neutra suave meseta fuera", Deg(f.CurrentPose.Yaw), 8.0, 0.05);
}

// 6. Curva de respuesta: exponente >1 afina lo pequeño.
{
    PoseFusion f = Fusion();
    f.Settings.CurveYaw = 2.0;
    f.ApplySourcePose(Pose(), TimeSpan.FromMilliseconds(16));
    f.ApplySourcePose(Pose(yawDeg: 90), TimeSpan.FromMilliseconds(16));
    // (90/180)^2 * 180 = 45
    Near("curva yaw 90 -> 45", Deg(f.CurrentPose.Yaw), 45, 0.01);
}

// 7. Calidad baja = más suavizado (la pose se mueve menos).
{
    static double MoveWithQuality(double quality)
    {
        var f = new PoseFusion();
        f.Settings.InvertX = false;
        f.ApplySourcePose(Pose(), TimeSpan.FromMilliseconds(16));
        f.ApplySourcePose(Pose(yawDeg: 30, quality: quality), TimeSpan.FromMilliseconds(16));
        return Math.Abs(f.CurrentPose.Yaw);
    }

    Check("calidad baja suaviza más", MoveWithQuality(0.1) < MoveWithQuality(1.0));
}

// 8. Tracker externo UDP: unidades explícitas y rechazo de basura.
{
    const int port = 44247;
    using var receiver = new ExternalPoseReceiver(port);
    var received = new TaskCompletionSource<HeadPose>();
    receiver.PoseReceived += pose => received.TrySetResult(pose);
    receiver.Start();

    using var sender = new UdpClient();
    byte[] packet = new byte[48];
    double[] values = { 0.10, 0.0, 1.20, Math.PI / 6, 0.0, 0.0 }; // m + rad
    for (int i = 0; i < values.Length; i++)
        BinaryPrimitives.WriteInt64LittleEndian(packet.AsSpan(i * 8, 8),
            BitConverter.DoubleToInt64Bits(values[i]));

    await sender.SendAsync(packet, packet.Length, new IPEndPoint(IPAddress.Loopback, port));
    HeadPose pose = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Near("externo: X m->cm", pose.X, 10);
    Near("externo: Z m->cm", pose.Z, 120);
    Near("externo: yaw rad->deg", pose.YawDeg, 30, 0.01);

    // Paquete corto y paquete con NaN: rechazados, no cuentan como pose.
    await sender.SendAsync(new byte[10], 10, new IPEndPoint(IPAddress.Loopback, port));
    byte[] nanPacket = new byte[48];
    for (int i = 0; i < 6; i++)
        BinaryPrimitives.WriteInt64LittleEndian(nanPacket.AsSpan(i * 8, 8),
            BitConverter.DoubleToInt64Bits(double.NaN));
    await sender.SendAsync(nanPacket, nanPacket.Length, new IPEndPoint(IPAddress.Loopback, port));
    await Task.Delay(300);
    Check("externo: basura rechazada", receiver.PacketsReceived == 1 && receiver.PacketsRejected == 2,
        $"recibidos {receiver.PacketsReceived}, rechazados {receiver.PacketsRejected}");
    receiver.Stop();
}

// 9. Receptor Kinect UDP: paquete de 72 B con secuencia y calidad,
//    duplicados descartados.
{
    using var receiver = new KinectReceiver();
    var poses = new List<HeadPose>();
    receiver.PoseReceived += pose => { lock (poses) poses.Add(pose); };
    receiver.Start();

    using var sender = new UdpClient();
    byte[] Packet(double seq, double quality)
    {
        byte[] data = new byte[KinectReceiver.PacketSizeWithQuality];
        double[] values = { 1, 2, 120, 10, -5, 3 };
        for (int i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(i * 8, 8),
                BitConverter.DoubleToInt64Bits(values[i]));
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(48, 8),
            BitConverter.DoubleToInt64Bits(0)); // marca de captura
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(56, 8),
            BitConverter.DoubleToInt64Bits(seq));
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(64, 8),
            BitConverter.DoubleToInt64Bits(quality));
        return data;
    }

    var endpoint = new IPEndPoint(IPAddress.Loopback, KinectReceiver.PosePort);
    await sender.SendAsync(Packet(1, 0.5), KinectReceiver.PacketSizeWithQuality, endpoint);
    await sender.SendAsync(Packet(1, 0.5), KinectReceiver.PacketSizeWithQuality, endpoint); // duplicado
    await sender.SendAsync(Packet(2, 0.8), KinectReceiver.PacketSizeWithQuality, endpoint);
    await Task.Delay(500);

    int count;
    double lastQuality;
    lock (poses)
    {
        count = poses.Count;
        lastQuality = poses.Count > 0 ? poses[^1].Quality : -1;
    }

    Check("kinect: duplicado descartado", count == 2, $"poses {count}");
    Near("kinect: calidad del paquete", lastQuality, 0.8);
    receiver.Stop();
}

// 10. Paquete de 96 B: calidad por eje de rotación.
{
    using var receiver = new KinectReceiver();
    var poses = new List<HeadPose>();
    receiver.PoseReceived += pose => { lock (poses) poses.Add(pose); };
    receiver.Start();

    using var sender = new UdpClient();
    byte[] data = new byte[KinectReceiver.PacketSizeWithAxisQuality];
    double[] values = { 1, 2, 120, 10, -5, 3 };
    for (int i = 0; i < values.Length; i++)
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(i * 8, 8),
            BitConverter.DoubleToInt64Bits(values[i]));
    BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(48, 8), BitConverter.DoubleToInt64Bits(0));
    BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(56, 8), BitConverter.DoubleToInt64Bits(1));
    BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(64, 8), BitConverter.DoubleToInt64Bits(0.9));
    BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(72, 8), BitConverter.DoubleToInt64Bits(0.8));
    BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(80, 8), BitConverter.DoubleToInt64Bits(0.5));
    BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(88, 8), BitConverter.DoubleToInt64Bits(0.2));

    await sender.SendAsync(data, data.Length, new IPEndPoint(IPAddress.Loopback, KinectReceiver.PosePort));
    await Task.Delay(400);

    HeadPose? pose;
    lock (poses) pose = poses.Count > 0 ? poses[^1] : null;

    Check("kinect: paquete de 96 B recibido", pose is not null);
    Near("kinect: calidad global", pose?.Quality ?? -1, 0.9);
    Near("kinect: calidad yaw", pose?.QualityYaw ?? -1, 0.8);
    Near("kinect: calidad pitch", pose?.QualityPitch ?? -1, 0.5);
    Near("kinect: calidad roll", pose?.QualityRoll ?? -1, 0.2);
    receiver.Stop();
}

// 10. Aviso de versión nueva: parseo de tag y comparación.
{
    Check("update: tag v1.3.1 > 1.3.0", UpdateCheck.IsNewer("v1.3.1", new Version(1, 3, 0)));
    Check("update: tag v1.3.1 == 1.3.1.0", !UpdateCheck.IsNewer("v1.3.1", new Version(1, 3, 1, 0)));
    Check("update: tag viejo no avisa", !UpdateCheck.IsNewer("v1.2.3", new Version(1, 3, 1)));
    Check("update: tag basura no avisa", !UpdateCheck.IsNewer("simtrack", new Version(1, 3, 1)));
    Check("update: extrae tag_name",
        UpdateCheck.ExtractLatestTag("{\"tag_name\":\"v1.3.1\"}") == "v1.3.1");
    Check("update: JSON roto -> null", UpdateCheck.ExtractLatestTag("no es json") is null);
}

// 11. Ajustes: ida y vuelta JSON sin perder valores.
{
    var settings = new PoseSettings
    {
        GainYaw = 1.7,
        CurvePitch = 1.4,
        DeadzoneRollDeg = 0.8,
        PredictionMs = 40,
        ExternalPositionUnit = "cm",
        ExternalAngleUnit = "deg"
    };
    PoseSettings? back = JsonSerializer.Deserialize<PoseSettings>(JsonSerializer.Serialize(settings));
    Check("ajustes JSON ida y vuelta", back is not null
        && Math.Abs(back.GainYaw - 1.7) < 1e-9
        && Math.Abs(back.CurvePitch - 1.4) < 1e-9
        && Math.Abs(back.DeadzoneRollDeg - 0.8) < 1e-9
        && Math.Abs(back.PredictionMs - 40) < 1e-9
        && back.ExternalPositionUnit == "cm"
        && back.ExternalAngleUnit == "deg");
}

// Ajustes antiguos con KinectMode: se ignora el valor guardado sin romper la carga.
{
    PoseSettings loaded = JsonSerializer.Deserialize<PoseSettings>(
        "{\"KinectMode\":\"ir\",\"RotationSmoothing\":0.2}")!;

    Check("ajustes viejos: KinectMode ignorado", loaded.RotationSmoothing == 0.2);
}

// Telemetría del host (UDP 4251): parser y recepción.
{
    HostTelemetry? parsed = HostTelemetry.TryParse(
        "fps=30;poses=29;acc=29;noface=1;err=2;gate=0;range=0;spike=1;det50=2.10;det95=3.50;lbf50=8.00;lbf95=11.00;pnp50=0.40;pnp95=0.60;filt50=0.10;filt95=0.20;age50=4.50;age95=7.00;mode=RGB;dist=118;focal=506;focalerr=8.5;g=12;m=3;r=1;gr=lost");

    Check("telemetria: parseo", parsed is not null
        && Math.Abs(parsed.Fps - 30) < 1e-9 && parsed.Accepted == 29 && parsed.NoFace == 1
        && parsed.DetectP50Ms == 2.1 && parsed.LbfP95Ms == 11 && parsed.Mode == "RGB" && parsed.DistanceCm == 118 && parsed.FocalPx == 506 && parsed.FocalSpreadPx == 8.5
        && parsed.GlobalFrames == 12 && parsed.Misses == 3 && parsed.Reacquires == 1 && parsed.GlobalReason == "lost");
    Check("telemetria: basura rechazada", HostTelemetry.TryParse("hola") is null);

    using var receiver = new TelemetryReceiver(44251);
    var got = new TaskCompletionSource<HostTelemetry>();
    receiver.TelemetryReceived += t => got.TrySetResult(t);
    receiver.Start();
    using var sender = new UdpClient();
    byte[] data = System.Text.Encoding.UTF8.GetBytes("fps=30;poses=28;acc=28;noface=0;mode=IR");
    await sender.SendAsync(data, data.Length, new IPEndPoint(IPAddress.Loopback, 44251));
    HostTelemetry received = await got.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check("telemetria: UDP", Math.Abs(received.Fps - 30) < 1e-9 && received.Accepted == 28 && received.Mode == "IR");
    receiver.Stop();
}

// Banco de regresión: lectores de rawlog y de poses.csv.
{
    bool rawOk = PoseLog.TryParseRawLogLine("1000.5;12.500;-3.250;1.000;0.85;140", out ReplaySample raw);
    Check("replay: rawlog", rawOk && Math.Abs(raw.YawDeg - 12.5) < 1e-9 && Math.Abs(raw.PitchDeg + 3.25) < 1e-9 && raw.Quality == 0.85);

    bool csvOk = PoseLog.TryParsePoseCsvLine(
        "2026-12-14 12:00:00.000;20261214120000000;kinect;1.00;-2.00;120.00;10.00;-5.00;2.50;6.0;;;;;;", out ReplaySample csv);
    Check("replay: poses.csv", csvOk && csv.X == 1 && csv.Z == 120 && csv.YawDeg == 10 && csv.RollDeg == 2.5);

    Check("replay: cabecera ignorada", !PoseLog.TryParsePoseCsvLine("utc;ms;source;x_cm;y_cm;z_cm;yaw_deg;pitch_deg;roll_deg;latency_ms", out _));

    bool raw12 = PoseLog.TryParseRawLogLine("1000.5;1.000;2.000;3.000;0.90;140;25.0;27.0;1.5;2.0;5.1;6.2", out ReplaySample r12);
    Check("replay: rawlog extendido", raw12 && Math.Abs(r12.YawDeg - 1.0) < 1e-9 && r12.Quality == 0.9);
}

// Filtro rotacional por cuaterniones (RotationFilter.cs del host, enlazado aquí).
{
    (double yaw, double pitch, double roll)[] poses =
    {
        (0, 0, 0), (30, 10, 5), (-60, 40, -20), (45, -35, 25), (85, -10, 0)
    };

    foreach (var p in poses)
    {
        RotationMath.FromEuler(p.yaw, p.pitch, p.roll, out double w, out double x, out double y, out double z);
        RotationMath.ToEuler(w, x, y, z, out double y2, out double p2, out double r2);
        Near($"cuaternion ida/vuelta yaw {p.yaw}", y2, p.yaw, 1e-5);
        Near($"cuaternion ida/vuelta pitch {p.pitch}", p2, p.pitch, 1e-5);
        Near($"cuaternion ida/vuelta roll {p.roll}", r2, p.roll, 1e-5);
    }

    // La descomposicion del host (yaw 2D, pitch/roll PnP) vive en |yaw|<90:
    // se comprueba que siga giros grandes sin saltos ni NaN.
    var qf = new QuaternionOneEuro();
    qf.Update(60.0, 0, 0, 1.0 / 30, 0.5, 0.06, 1.0, out double oy, out _, out _);
    bool smooth = true;
    double prev = oy;

    foreach (double inYaw in new[] { 70.0, 80.0, 85.0, 80.0, 70.0 })
    {
        qf.Update(inYaw, 0, 0, 1.0 / 30, 0.5, 0.06, 1.0, out oy, out _, out _);
        double d = Math.Abs(oy - prev);
        if (d > 20 || double.IsNaN(oy) || Math.Abs(oy) > 90) smooth = false;
        prev = oy;
    }

    Check("cuaternion: yaw grande sin saltos", smooth);

    var qf2 = new QuaternionOneEuro();
    qf2.Update(0, 0, 0, 1.0 / 30, 0.5, 0.06, 1.0, out double o, out _, out _);
    double sum = 0, sum2 = 0; int n = 0;

    for (int i = 0; i < 120; i++)
    {
        qf2.Update(i % 2 == 0 ? 1.0 : -1.0, 0, 0, 1.0 / 30, 0.5, 0.06, 1.0, out o, out _, out _);
        if (i >= 10) { sum += o; sum2 += o * o; n++; }
    }

    double sd = Math.Sqrt(Math.Max(0, sum2 / n - (sum / n) * (sum / n)));
    Check("cuaternion: suaviza el temblor", sd < 0.5, $"sd {sd:F3}");
}

// Compensacion de inclinacion del motor (grados, R = Rx(tilt)*R).
{
    double y = 0, p = 0, r = 0;
    RotationMath.CompensateTiltDeg(0.0, ref y, ref p, ref r);
    Check("tilt: 0 grados no cambia", y == 0 && p == 0 && r == 0);

    // Camara inclinada 20 grados hacia arriba y cabeza nivelada: la medida es
    // pitch = -20 y la compensada debe volver a 0.
    y = 0; p = -20; r = 0;
    RotationMath.CompensateTiltDeg(20.0, ref y, ref p, ref r);
    Near("tilt: cabeza nivelada (pitch)", p, 0.0, 1e-6);
    Near("tilt: cabeza nivelada (yaw)", y, 0.0, 1e-6);
    Near("tilt: cabeza nivelada (roll)", r, 0.0, 1e-6);

    // Ida y vuelta con angulos combinados.
    y = 25; p = -12; r = 8;
    double y0 = y, p0 = p, r0 = r;
    RotationMath.CompensateTiltDeg(20.0, ref y, ref p, ref r);
    RotationMath.CompensateTiltDeg(-20.0, ref y, ref p, ref r);
    Near("tilt: ida y vuelta yaw", y, y0, 1e-6);
    Near("tilt: ida y vuelta pitch", p, p0, 1e-6);
    Near("tilt: ida y vuelta roll", r, r0, 1e-6);

    double px = 3, py = 10, pz = 100;
    RotationMath.RotateTiltPositionDeg(20.0, ref px, ref py, ref pz);
    double t = 20.0 * Math.PI / 180.0;
    Near("tilt: posicion y", py, Math.Cos(t) * 10 - Math.Sin(t) * 100, 1e-9);
    Near("tilt: posicion z", pz, Math.Sin(t) * 10 + Math.Cos(t) * 100, 1e-9);
    Near("tilt: posicion x", px, 3.0, 1e-9);
}

// Salida UDP opcional: paquete de 48 B y envio real.
{
    byte[] packet = UdpPoseSender.Encode(1.5, -2.25, 120, 10, -5, 2.5);
    Check("udp: tamano 48", packet.Length == 48);
    double[] v = new double[6];
    for (int i = 0; i < 6; i++) v[i] = System.Buffers.Binary.BinaryPrimitives.ReadDoubleLittleEndian(packet.AsSpan(i * 8));
    Check("udp: codificacion", v[0] == 1.5 && v[1] == -2.25 && v[2] == 120 && v[3] == 10 && v[4] == -5 && v[5] == 2.5);

    using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 44252));
    using var sender = new UdpPoseSender("127.0.0.1", 44252);
    sender.Send(3, 4, 100, 30, -10, 5);
    UdpReceiveResult result = await receiver.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(5));
    double z = System.Buffers.Binary.BinaryPrimitives.ReadDoubleLittleEndian(result.Buffer.AsSpan(16));
    double yaw = System.Buffers.Binary.BinaryPrimitives.ReadDoubleLittleEndian(result.Buffer.AsSpan(24));
    Check("udp: envio", result.Buffer.Length == 48 && Math.Abs(z - 100) < 1e-9 && Math.Abs(yaw - 30) < 1e-9);
}

// Umbral de confianza: una pose por debajo no mueve la salida (continuidad).
{
    PoseFusion f = Fusion();
    f.Settings.MinQuality = 0.5;
    f.ApplySourcePose(Pose(yawDeg: 0, quality: 1.0), TimeSpan.FromMilliseconds(16));
    f.ApplySourcePose(Pose(yawDeg: 30, quality: 0.9), TimeSpan.FromMilliseconds(16));
    double before = f.CurrentPose.Yaw;
    f.ApplySourcePose(Pose(yawDeg: 60, quality: 0.2), TimeSpan.FromMilliseconds(16));
    Check("calidad minima: pose baja descartada", Math.Abs(f.CurrentPose.Yaw - before) < 1e-12);
    f.ApplySourcePose(Pose(yawDeg: 90, quality: 0.8), TimeSpan.FromMilliseconds(16));
    Check("calidad minima: pose alta aceptada", Math.Abs(f.CurrentPose.Yaw - before) > 1e-6);
}

// Recentrado rapido: solo giro, solo posicion y total.
{
    PoseFusion f = Fusion();
    HeadPose start = Pose(yawDeg: 30, pitchDeg: 10, rollDeg: 5, x: 10, y: 5, z: 100);
    HeadPose moved = Pose(yawDeg: 40, pitchDeg: 20, rollDeg: 15, x: 20, y: 15, z: 150);

    for (int i = 0; i < 60; i++) f.ApplySourcePose(start, TimeSpan.FromMilliseconds(16));
    for (int i = 0; i < 120; i++) f.ApplySourcePose(moved, TimeSpan.FromMilliseconds(16));
    PoseSample before = f.CurrentPose;

    f.RecenterRotation();
    for (int i = 0; i < 80; i++) f.ApplySourcePose(moved, TimeSpan.FromMilliseconds(16));
    System.Threading.Thread.Sleep(300);
    PoseSample afterRot = f.CurrentPose;
    Near("recenter giro: yaw a cero", Deg(afterRot.Yaw), 0, 0.5);
    Near("recenter giro: pitch a cero", Deg(afterRot.Pitch), 0, 0.5);
    Near("recenter giro: roll a cero", Deg(afterRot.Roll), 0, 0.5);
    Near("recenter giro: posicion intacta X", afterRot.X, before.X, 0.01);
    Near("recenter giro: posicion intacta Z", afterRot.Z, before.Z, 0.01);

    f.RecenterPosition();
    for (int i = 0; i < 80; i++) f.ApplySourcePose(moved, TimeSpan.FromMilliseconds(16));
    System.Threading.Thread.Sleep(300);
    PoseSample afterPos = f.CurrentPose;
    Near("recenter posicion: X a cero", afterPos.X, 0, 0.01);
    Near("recenter posicion: Z a cero", afterPos.Z, 0, 0.01);
    Near("recenter posicion: yaw intacto", Deg(afterPos.Yaw), 0, 0.5);

    f.Recenter();
    for (int i = 0; i < 80; i++) f.ApplySourcePose(moved, TimeSpan.FromMilliseconds(16));
    System.Threading.Thread.Sleep(300);
    Near("recenter total: yaw a cero", Deg(f.CurrentPose.Yaw), 0, 0.5);
    Near("recenter total: Z a cero", f.CurrentPose.Z, 0, 0.01);
}

// Reset total: cada grabación de referencia parte de cero (PRUEBAS §25).
{
    PoseFusion f = Fusion();
    for (int i = 0; i < 60; i++) f.ApplySourcePose(Pose(yawDeg: 20, x: 50, z: 150), TimeSpan.FromMilliseconds(16));
    Check("reset: tiene muestras antes del reset", f.SampleCount == 60, $"n={f.SampleCount}");
    Check("reset: pose fresca antes del reset", f.HasFreshPose);

    f.Reset();
    Check("reset: sin muestras después del reset", f.SampleCount == 0, $"n={f.SampleCount}");
    Check("reset: sin pose fresca después del reset", !f.HasFreshPose);

    // La primera muestra tras el reset vuelve a ser la referencia (centrada),
    // aunque esté lejos de la baseline de la sesión anterior.
    f.ApplySourcePose(Pose(yawDeg: 35, x: -40, z: 90), TimeSpan.FromMilliseconds(16));
    Near("reset: yaw centrado en la nueva baseline", Deg(f.CurrentPose.Yaw), 0, 0.01);
    Near("reset: X centrada en la nueva baseline", f.CurrentPose.X, 0, 0.01);
    Near("reset: Z centrada en la nueva baseline", f.CurrentPose.Z, 0, 0.01);
}

// Detector de marcadores reflectantes en la imagen IR (4.6).
{
    byte[] img = new byte[640 * 480];
    for (int i = 0; i < img.Length; i++) img[i] = 100;

    void Blob(int cx, int cy, int w, int h, byte v)
    {
        for (int y = cy; y < cy + h; y++)
            for (int x = cx; x < cx + w; x++)
                img[y * 640 + x] = v;
    }

    Blob(100, 100, 5, 5, 250);   // 25 px
    Blob(300, 200, 8, 6, 255);   // 48 px
    Blob(500, 300, 3, 3, 240);   // 9 px
    Blob(50, 50, 1, 1, 255);     // 1 px: por debajo de minArea

    IrMarker[] buf = new IrMarker[8];
    int n = IrMarkerDetector.Detect(img, 640, 480, 230, 3, 4000, buf);
    Check("marcadores IR: detecta 3", n == 3, $"n={n}");
    Check("marcadores IR: orden por area", n == 3 && buf[0].Area == 48 && buf[1].Area == 25 && buf[2].Area == 9);
    Check("marcadores IR: centroide", n == 3 && Math.Abs(buf[0].X - 303.5) < 1e-9 && Math.Abs(buf[0].Y - 202.5) < 1e-9);
    Check("marcadores IR: pico", n == 3 && buf[0].Peak == 255);
    Check("marcadores IR: fondo oscuro sin marcas", IrMarkerDetector.Detect(new byte[640 * 480], 640, 480, 230, 3, 4000, buf) == 0);

    byte[] low = new byte[640 * 480];
    for (int i = 0; i < low.Length; i++) low[i] = 200;
    Check("marcadores IR: umbral descarta gris", IrMarkerDetector.Detect(low, 640, 480, 230, 3, 4000, buf) == 0);
}

// Presets de ajustes (5.2).
{
    PoseSettings s = new();
    s.InvertX = true;
    s.FocalPx = 612;
    s.FocalAuto = false;
    s.UdpOutputEnabled = true;
    s.UdpOutputPort = 4300;
    s.LogCsv = true;

    PresetLibrary.Apply(s, PresetKind.Equilibrado);
    Near("preset equilibrado: giro", s.RotationSmoothing, 0.15, 1e-9);
    Near("preset equilibrado: posicion", s.PositionSmoothing, 0.25, 1e-9);

    PresetLibrary.Apply(s, PresetKind.Suave);
    Check("preset suave", Math.Abs(s.RotationSmoothing - 0.35) < 1e-9 && Math.Abs(s.PositionSmoothing - 0.45) < 1e-9);

    PresetLibrary.Apply(s, PresetKind.Agil);
    Check("preset agil", Math.Abs(s.RotationSmoothing - 0.04) < 1e-9 && Math.Abs(s.PositionSmoothing - 0.10) < 1e-9);

    PresetLibrary.Apply(s, PresetKind.Simracing);
    Check("preset simracing", Math.Abs(s.GainYaw - 1.15) < 1e-9 && Math.Abs(s.CurveYaw - 1.5) < 1e-9
        && Math.Abs(s.PredictionMs - 8.0) < 1e-9 && Math.Abs(s.MinQuality - 0.15) < 1e-9);

    Check("presets: no tocan inversiones/focal/salida", s.InvertX && Math.Abs(s.FocalPx - 612) < 1e-9
        && !s.FocalAuto && s.UdpOutputEnabled && s.UdpOutputPort == 4300 && s.LogCsv);
    Check("presets: cuatro nombres", PresetLibrary.Names.Count == 4);
}

// Perfiles exportados/importados (5.2).
{
    PoseSettings s = new() { GainYaw = 1.4, RotationSmoothing = 0.22, CurvePitch = 1.3, FocalPx = 590 };
    string json = JsonSerializer.Serialize(s);
    Check("perfil: json valido", ProfileFile.TryParse(json, out PoseSettings parsed)
        && Math.Abs(parsed.GainYaw - 1.4) < 1e-9 && Math.Abs(parsed.RotationSmoothing - 0.22) < 1e-9
        && Math.Abs(parsed.CurvePitch - 1.3) < 1e-9 && Math.Abs(parsed.FocalPx - 590) < 1e-9);
    Check("perfil: json invalido", !ProfileFile.TryParse("no es json", out _));
    Check("perfil: json vacio", !ProfileFile.TryParse("", out _));
}

// Confianza por eje (AxisConfidence): la entrada es GRADOS, no radianes.
// Fija el bug de unidades en el que el yaw (ya en grados) se multiplicaba
// por 180/pi otra vez y qPitch/qRoll caian a su suelo con |yaw| > ~1,3 grados.
{
    Near("AxisConfidence: yaw 0 no penaliza pitch", AxisConfidence.PitchFactor(0), 1.0);
    Near("AxisConfidence: yaw 30 penaliza lineal", AxisConfidence.PitchFactor(30), 1.0 - 30.0 / 75.0);
    Near("AxisConfidence: pitch suelo a 75", AxisConfidence.PitchFactor(75), 0.25);
    Near("AxisConfidence: pitch suelo por debajo de 75", AxisConfidence.PitchFactor(120), 0.25);
    Near("AxisConfidence: roll 0 vale 0,85", AxisConfidence.RollFactor(0), 0.85);
    Near("AxisConfidence: roll 30 vale 0,425", AxisConfidence.RollFactor(30), 0.85 * (1.0 - 30.0 / 60.0));
    Near("AxisConfidence: roll suelo a 60", AxisConfidence.RollFactor(60), 0.85 * 0.15);
    Near("AxisConfidence: signo irrelevante pitch", AxisConfidence.PitchFactor(-30), AxisConfidence.PitchFactor(30));
    Near("AxisConfidence: signo irrelevante roll", AxisConfidence.RollFactor(-30), AxisConfidence.RollFactor(30));
    // Regresion del bug: con 1,31 grados el factor viejo (yaw*180/pi) ya tocaba
    // el suelo; el correcto es 1 - 1,31/75 = 0,9825.
    Near("AxisConfidence: 1,31 grados no toca el suelo", AxisConfidence.PitchFactor(1.31), 1.0 - 1.31 / 75.0);
    // Fija la unidad: si alguien pasara radianes (0,5 rad = 28,6 grados) el
    // factor deberia seguir siendo ~0,993, no el de 0,5 grados.
    Check("AxisConfidence: entrada en magnitud de grados", AxisConfidence.PitchFactor(0.5) > 0.99
        && Math.Abs(AxisConfidence.PitchFactor(30) - 0.6) < 1e-9);
}

// FakeNect roundtrip RGB→IR→RGB (bloqueos 32/34): el modo IR de libfreenect
// es 640x488, no el 640x480 de la cabecera. El replay debe sobrevivir la
// conmutación sin declarar la sesión dañada, entregar los frames bit-exactos
// y conservar el tilt de la cabecera.
{
    string dir = Path.Combine(Path.GetTempPath(), "skrec_roundtrip_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    string path = Path.Combine(dir, "sesion.skrec");

    const int W = 640, H = 480;
    const int RgbBytes = W * H * 3;
    const int IrBytes = 640 * 488 * 2;
    const int DepthBytes = W * H * 2;

    byte[] rgb = new byte[RgbBytes];
    byte[] ir = new byte[IrBytes];
    var depth = new short[W * H];
    for (int i = 0; i < rgb.Length; i++) rgb[i] = (byte)(i & 0xFF);
    for (int i = 0; i < ir.Length; i++) ir[i] = (byte)((i * 7) & 0xFF);
    for (int i = 0; i < depth.Length; i++) depth[i] = (short)(1000 + i % 500);

    // Grabación sintética: profundidad primero en cada iteración (como en la
    // sesión viva con profundidad activa), conmutando RGB→IR→RGB→IR.
    using (var rec = new SessionRecorder(path, W, H, true, -5.5))
    {
        rec.AddDepth(depth); rec.AddVideo(false, rgb);
        rec.AddDepth(depth); rec.AddVideo(true, ir);
        rec.AddDepth(depth); rec.AddVideo(false, rgb);
        rec.AddDepth(depth); rec.AddVideo(true, ir);
    }

    long expectedBytes = 28 + 4 * (12 + DepthBytes) + 2 * (12 + RgbBytes) + 2 * (12 + IrBytes);
    Check("skrec: tamaño exacto (cabecera+eventos)", new FileInfo(path).Length == expectedBytes,
        $"esperado {expectedBytes}, obtenido {new FileInfo(path).Length}");

    using (var rep = new SessionReplayer(path))
    {
        Near("skrec: tilt de cabecera conservado", rep.GetTilt(), -5.5);
        Check("skrec: ancho de cabecera", rep.VideoWidth == W);

        int rgbFrames = 0, irFrames = 0, depthDeliveries = 0;
        bool contentOk = true;

        // TryGetFrames entrega el video aunque la profundidad que le acompaña
        // haya quedado vieja (>MaxAgeMs): desde la auditoria de captura la
        // profundidad es opcional en la entrega y se devuelve depth=null. El
        // bucle reintenta hasta EOF con plazo para tolerar cualquier descarte.
        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (!rep.Eof && DateTime.UtcNow < deadline)
        {
            byte[] video;
            bool isIr;
            short[] d;

            if (!rep.TryGetFrames(out video, out isIr, out d))
            {
                if (!rep.Eof)
                {
                    Thread.Sleep(5);
                    continue;
                }

                break;
            }

            // El replayer entrega el buffer completo de trabajo; el payload IR
            // ocupa los primeros IrBytes y el host lo interpreta con
            // VideoWidth/VideoHeight, ignorando el resto.
            if (isIr)
            {
                irFrames++;
                if (video.Length < IrBytes || !video.AsSpan(0, IrBytes).SequenceEqual(ir))
                    contentOk = false;
                if (rep.VideoHeight != 488)
                    contentOk = false;
            }
            else
            {
                rgbFrames++;
                if (video.Length != RgbBytes || !video.AsSpan(0, RgbBytes).SequenceEqual(rgb))
                    contentOk = false;
                if (rep.VideoHeight != 480)
                    contentOk = false;
            }

            if (d != null) depthDeliveries++;
        }

        Check("skrec: EOF limpio al agotar", rep.Eof);
        Check("skrec: conmutación RGB→IR→RGB sobrevive", rgbFrames >= 1 && irFrames >= 1,
            $"rgb={rgbFrames}, ir={irFrames}");
        Check("skrec: contenido bit-exacto y alto por frame", contentOk && rgbFrames + irFrames >= 2);
        Check("skrec: profundidad entregada con el video", depthDeliveries >= 1, $"n={depthDeliveries}");
    }

    // Compatibilidad con los .skrec ya grabados (solo RGB+profundidad, sin
    // eventos IR): el replay debe seguirlos sin cambios de comportamiento.
    string oldPath = Path.Combine(dir, "viejo.skrec");
    using (var rec = new SessionRecorder(oldPath, W, H, true, 0))
    {
        rec.AddDepth(depth); rec.AddVideo(false, rgb);
        rec.AddDepth(depth); rec.AddVideo(false, rgb);
    }

    using (var rep = new SessionReplayer(oldPath))
    {
        int rgbFrames = 0;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!rep.Eof && DateTime.UtcNow < deadline)
        {
            byte[] video;
            bool isIr;
            short[] d;

            if (!rep.TryGetFrames(out video, out isIr, out d))
            {
                if (!rep.Eof)
                {
                    Thread.Sleep(5);
                    continue;
                }

                break;
            }

            if (!isIr && video.Length == RgbBytes)
                rgbFrames++;
        }

        Check("skrec: formato antiguo (RGB+profundidad) compatible", rgbFrames >= 1 && rep.Eof,
            $"rgb={rgbFrames}");
    }

    try { Directory.Delete(dir, true); } catch { }
}

// Auditoria de captura (docs/AUDITORIA_CAPTURA.md): la perdida de profundidad
// no debe bloquear el tracking RGB. Una sesion cuya cabecera declara
// profundidad pero cuyos eventos de profundidad nunca llegan (o llegan tarde)
// debe entregar video con depth=null. Antes de la correccion, TryGetFrames
// devolvia false en bucle y el proceso se congelaba sin frames.
{
    string dir = Path.Combine(Path.GetTempPath(), "skrec_nodepth_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    string path = Path.Combine(dir, "sinprof.skrec");

    const int W = 64, H = 48;
    byte[] rgb = new byte[W * H * 3];
    for (int i = 0; i < rgb.Length; i++) rgb[i] = (byte)(i & 0xFF);

    using (var rec = new SessionRecorder(path, W, H, true, 0))
    {
        rec.AddVideo(false, rgb);
        rec.AddVideo(false, rgb);
        rec.AddVideo(false, rgb);
    }

    using (var rep = new SessionReplayer(path))
    {
        int deliveries = 0;
        bool depthNull = true;

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!rep.Eof && DateTime.UtcNow < deadline)
        {
            byte[] video;
            bool isIr;
            short[] d;

            if (rep.TryGetFrames(out video, out isIr, out d))
            {
                deliveries++;
                if (d != null)
                    depthNull = false;
            }
            else
            {
                Thread.Sleep(5);
            }
        }

        Check("captura: profundidad declarada pero ausente no bloquea el RGB",
            deliveries >= 1 && depthNull && rep.Eof,
            $"deliveries={deliveries}, depthNull={depthNull}, eof={rep.Eof}");
    }

    try { Directory.Delete(dir, true); } catch { }
}

// --- ROI tracker (fase 1 de docs/ADAPTIVE_TRACKING_KINECT_V1.md) ---
{
    var roi = new RoiTracker();
    Check("roi: sin estado -> global", !roi.TryPredict(out _, out _, out _, out _));

    roi.Update(300, 200, 100, 120);
    bool ok = roi.TryPredict(out int x, out int y, out int w, out int h);
    Check("roi: con cara -> predice", ok);
    Check("roi: la caja cabe en el ROI", x <= 300 && y <= 200 && x + w >= 400 && y + h >= 320);
    Check("roi: dentro del frame", x >= 0 && y >= 0 && x + w <= RoiTracker.FrameWidth && y + h <= RoiTracker.FrameHeight);
    Check("roi: la ventana es 4:3 (sin deformar YuNet)", Math.Abs(w * 3.0 - h * 4.0) <= 4);
    Check("roi: contador de actualizaciones", roi.Updates == 1);

    // Velocidad: el ROI propuesto cubre la ultima caja y su centro se ha
    // desplazado en el sentido del movimiento.
    var roiV = new RoiTracker();
    roiV.Update(300, 200, 100, 120);
    for (int i = 1; i <= 5; i++) roiV.Update(300 + 10 * i, 200, 100, 120);
    Check("roi: cubre la caja y predice el desplazamiento",
        roiV.TryPredict(out int x2, out int y2, out int w2, out int h2)
        && x2 <= 350 && x2 + w2 >= 450 && y2 <= 200 && y2 + h2 >= 320
        && x2 + w2 / 2.0 > 360);

    // Recorte al frame con la cara en la esquina.
    var roiE = new RoiTracker();
    roiE.Update(560, 400, 80, 80);
    Check("roi: recortada al frame", roiE.TryPredict(out int xb, out int yb, out int wb, out int hb)
        && xb >= 0 && yb >= 0 && xb + wb <= RoiTracker.FrameWidth && yb + hb <= RoiTracker.FrameHeight);

    // Rancio: sin actualizaciones -> global.
    var roiS = new RoiTracker();
    roiS.Update(300, 200, 100, 120);
    for (int i = 0; i <= roiS.MaxStaleFrames + 1; i++) roiS.TryPredict(out _, out _, out _, out _);
    Check("roi: rancio -> global", !roiS.TryPredict(out _, out _, out _, out _));

    // Perdidos: tras MaxMissed invalida el estado.
    var roiM = new RoiTracker();
    roiM.Update(300, 200, 100, 120);
    for (int i = 0; i <= roiM.MaxMissed; i++) roiM.NotifyMiss();
    Check("roi: tras perdidos -> global", !roiM.TryPredict(out _, out _, out _, out _));

    // Deshabilitado.
    var roiD = new RoiTracker { Enabled = false };
    roiD.Update(300, 200, 100, 120);
    Check("roi: deshabilitado -> global", !roiD.TryPredict(out _, out _, out _, out _));

    // Caja invalida no crea estado.
    var roiZ = new RoiTracker();
    roiZ.Update(0, 0, 0, 0);
    Check("roi: caja invalida no crea estado", !roiZ.TryPredict(out _, out _, out _, out _));
}

// --- ROI tracker fase 2: estados, predictores y reacquisition ---
{
    // Maquina de estados.
    var st = new RoiTracker();
    Check("roi2: estado inicial Searching", st.State == RoiState.Searching);
    st.Update(300, 200, 100, 120);
    Check("roi2: una deteccion -> Acquiring", st.State == RoiState.Acquiring && st.CleanHits == 1);
    st.Update(301, 200, 100, 120);
    st.Update(302, 200, 100, 120);
    Check("roi2: tres detecciones limpias -> Tracking", st.State == RoiState.Tracking);
    st.NotifyMiss();
    Check("roi2: una perdida -> Uncertain", st.State == RoiState.Uncertain);
    for (int i = 0; i < st.MaxMissed; i++) st.NotifyMiss();
    Check("roi2: perdidas suficientes -> Lost", st.State == RoiState.Lost);
    Check("roi2: Lost -> busqueda global", !st.TryPredict(out _, out _, out _, out _));

    // Reacquisition progresiva: el estado no salta a la deteccion aislada.
    var rc = new RoiTracker();
    rc.Update(300, 200, 100, 120);
    for (int i = 0; i <= rc.MaxMissed; i++) rc.NotifyMiss();
    rc.Update(400, 300, 100, 120);
    Check("roi2: deteccion tras Lost -> Acquiring", rc.State == RoiState.Acquiring);
    int rx3, ry3, rw3, rh3;
    Check("roi2: TryPredict tras reacquisition", rc.TryPredict(out rx3, out ry3, out rw3, out rh3));
    double ccx = rx3 + rw3 / 2.0;
    double ccy = ry3 + rh3 / 2.0;
    // Centro viejo (350,260), deteccion nueva (450,360): con RecenterGain 0,5
    // el estado debe quedar a mitad de camino (~400,310), no en la deteccion.
    Check("roi2: recentrado progresivo (no salta)", Math.Abs(ccx - 400) < 25 && Math.Abs(ccy - 310) < 25);
    rc.Update(400, 300, 100, 120);
    rc.Update(400, 300, 100, 120);
    Check("roi2: detecciones repetidas -> Tracking", rc.State == RoiState.Tracking);

    // Alpha-beta vs EMA. En rampa limpia ambos son insesgados (la velocidad
    // de la EMA compensa su retardo de posicion); la diferencia aparece con
    // ruido de medicion: la EMA lo mete en la velocidad y ensancha la cola
    // del error de prediccion (simulado y medido en PRUEBAS 30).
    var ema = new RoiTracker { Predictor = RoiPredictor.Ema };
    var ab = new RoiTracker { Predictor = RoiPredictor.AlphaBeta };
    double trueCx = 200 + 4 * 25 + 50;
    for (int i = 0; i < 25; i++)
    {
        double bx = 200 + 4 * i;
        ema.Update(bx, 200, 100, 120);
        ab.Update(bx, 200, 100, 120);
    }
    ema.TryPredict(out int ex, out _, out int ew, out _);
    ab.TryPredict(out int ax, out _, out int aw, out _);
    Check("roi2: ambos insesgados en rampa limpia",
        Math.Abs(ax + aw / 2.0 - trueCx) < 2.0 && Math.Abs(ex + ew / 2.0 - trueCx) < 2.0);

    // Rampa con ruido determinista: alpha-beta debe mejorar la cola (p95) del
    // error de prediccion frente a la EMA. Rastreadores frescos (el estado de
    // la rampa anterior contaminaria el transitorio).
    var ema2 = new RoiTracker { Predictor = RoiPredictor.Ema };
    var ab2 = new RoiTracker { Predictor = RoiPredictor.AlphaBeta };
    double[] eE = new double[59];
    double[] eA = new double[59];
    for (int i = 0; i < 60; i++)
    {
        double jitter = (((i * 7919) % 5) - 2) * 0.5;
        double bx = 200 + 4 * i + jitter;
        ema2.Update(bx, 200, 100, 120);
        ab2.Update(bx, 200, 100, 120);

        if (i < 59)
        {
            double njit = ((((i + 1) * 7919) % 5) - 2) * 0.5;
            double nextCx = 200 + 4 * (i + 1) + njit + 50;
            ema2.TryPredict(out int ex2, out _, out int ew2, out _);
            ab2.TryPredict(out int ax2, out _, out int aw2, out _);
            eE[i] = Math.Abs(ex2 + ew2 / 2.0 - nextCx);
            eA[i] = Math.Abs(ax2 + aw2 / 2.0 - nextCx);
        }
    }
    Array.Sort(eE);
    Array.Sort(eA);
    double emaP95 = eE[(int)(0.95 * 59)];
    double abP95 = eA[(int)(0.95 * 59)];
    Check("roi2: alpha-beta mejora la cola del error con ruido", abP95 < emaP95);

    // Kalman constante-velocidad: finito y siguiendo el movimiento.
    var kal = new RoiTracker { Predictor = RoiPredictor.KalmanCv };
    for (int i = 0; i < 30; i++) kal.Update(200 + 3 * i, 200, 100, 120);
    int kx2, ky2, kw2, kh2;
    bool kok = kal.TryPredict(out kx2, out ky2, out kw2, out kh2);
    Check("roi2: kalman predice", kok);
    Check("roi2: kalman sigue velocidad constante (<2px)",
        Math.Abs(kx2 + kw2 / 2.0 - (200 + 3 * 30 + 50)) < 2.0);

    // El margen crece con el cambio de escala (|vw|): la cara que se acerca
    // o aleja necesita mas ventana.
    var smA = new RoiTracker();
    for (int i = 0; i < 10; i++) smA.Update(300, 200, 120, 120);
    var smC = new RoiTracker();
    for (int i = 0; i < 8; i++) smC.Update(300, 200, 120, 120);
    smC.Update(300, 200, 126, 120);
    smC.Update(300, 200, 132, 120);
    smA.TryPredict(out _, out _, out int wa, out _);
    smC.TryPredict(out _, out _, out int wc, out _);
    Check("roi2: margen crece con el cambio de escala", wc > wa);
}

// --- Asociacion de candidatas de YuNet (fase 2, punto 2.2 del plan maestro) ---
{
    // r0: cerca del hint pero pequena y con confianza baja; r1: distancia y
    // tamano correctos con confianza alta; r2: lejos pero enorme (fuera de la
    // puerta de 260 px).
    float[] boxes = new float[]
    {
        290, 190, 40, 48,
        320, 180, 100, 120,
        520, 100, 200, 240,
    };
    double[] scores = new double[] { 0.4, 0.9, 0.95 };

    Check("assoc: sin hint -> caja mayor",
        FaceAssociation.Select(3, boxes, scores, double.NaN, double.NaN, 0, 0) == 2);

    Check("assoc: candidata unica -> esa",
        FaceAssociation.Select(1, new float[] { 100, 100, 80, 96 },
            new double[] { 0.5 }, 300, 200, 0, 0) == 0);

    // Con hint (300,200) y cara anterior 100x120: el codigo viejo elegia r0
    // (la mas cercana); el puntuador debe elegir r1 (tamano + confianza).
    Check("assoc: tamano y confianza ganan a la cercana pequena",
        FaceAssociation.Select(3, boxes, scores, 300, 200, 100, 120) == 1);

    // Misma distancia y tamano, distinto confianza: gana la de mas confianza.
    float[] tie = new float[] { 300, 180, 100, 120, 300, 180, 100, 120 };
    Check("assoc: empate de distancia y tamano -> mayor confianza",
        FaceAssociation.Select(2, tie, new double[] { 0.5, 0.9 }, 300, 240, 100, 120) == 1);

    // Puerta dura de tamano: la candidata mas cercana pero 4x el area de
    // referencia queda penada y pierde frente a la correcta.
    float[] big = new float[] { 320, 200, 200, 240, 450, 240, 100, 120 };
    Check("assoc: puerta de tamano penaliza la escala erronea",
        FaceAssociation.Select(2, big, new double[] { 0.9, 0.9 }, 400, 300, 100, 120) == 1);

    // Todas fuera de la puerta de distancia -> respaldo historico (la mayor).
    float[] far = new float[] { 600, 60, 200, 240, 620, 320, 120, 140 };
    Check("assoc: todas fuera de la puerta -> mayor",
        FaceAssociation.Select(2, far, new double[] { 0.9, 0.8 }, 100, 100, 100, 120) == 0);

    // Puerta consciente de escala (T2): con cara grande (cercana) los 260 px
    // absolutos quedaban cortos y la cara correcta a 459 px quedaba fuera de
    // puerta; con la puerta escalada (520 px) se elige la correcta.
    float[] close = new float[]
    {
        350, 180, 60, 72,     // r0: cercana, pequena y de baja confianza
        650, 170, 200, 240,   // r1: correcta, lejos pero dentro de la puerta
    };
    Check("assoc: puerta escalada deja pasar a la cara correcta en cara cercana",
        FaceAssociation.Select(2, close, new double[] { 0.7, 0.9 }, 300, 200, 200, 240) == 1);

    // Cara pequena (lejana): la puerta se queda en el suelo de 260 px y gana
    // la mas cercana, como antes (el suelo evita endurecer en demasia).
    float[] small = new float[]
    {
        410, 220, 40, 48,     // r0: correcta a 137 px
        450, 160, 120, 144,   // r1: ajena y mayor a 212 px
    };
    Check("assoc: cara pequena conserva la puerta de 260 px",
        FaceAssociation.Select(2, small, new double[] { 0.9, 0.6 }, 300, 200, 40, 48) == 0);
}

// --- Hint espacial con prediccion de velocidad (FASE 2, T1) ---
{
    var hint = new SpatialHint();
    hint.Update(100, 100);
    Check("hint: primer centro -> hint en el centro", hint.HintX == 100);

    hint.Update(110, 100);
    Check("hint: movimiento de 10 px -> EMA 5 px y lidera", hint.HintX == 115);

    hint.Update(120, 100);
    Check("hint: la velocidad converge a la real", hint.HintX == 127.5);

    hint.Update(130, 100);
    Check("hint: la EMA sigue liderando el movimiento", hint.HintX == 138.75);

    hint.NotifyLoss();
    hint.Update(300, 300);
    Check("hint: tras perdida la velocidad se reinicia", hint.HintX == 300);

    hint.Update(400, 300);   // salto de 100 px: EMA 50, sin recorte
    hint.Update(700, 300);   // salto de 300 px: la EMA se recorta a 60
    Check("hint: velocidad recortada por eje", hint.HintX == 760);
}

// --- Estadistica robusta de profundidad con validez (FASE 3) ---
{
    // Region densa y valida: mediana exacta, validez alta, MAD cero.
    short[] dense = new short[200 * 200];
    for (var i = 0; i < dense.Length; i++) dense[i] = 700;
    double mad; int used; double val;
    int med = DepthStats.MedianRegion(dense, 200, 200, 100, 100, 30, 30, out mad, out used, out val);
    Check("depth: region densa -> mediana y validez alta", med == 700 && val > 0.99 && mad == 0);

    // Region mayormente invalida (10 filas validas dentro de 120x120): la
    // validez por debajo del minimo descarta la medida aunque haya muestras de
    // sobra para el recuento absoluto antiguo.
    short[] sparse = new short[200 * 200];
    for (var y = 40; y < 50; y++)
        for (var x = 0; x < 200; x++)
            sparse[y * 200 + x] = 700;
    med = DepthStats.MedianRegion(sparse, 200, 200, 100, 100, 60, 60, out mad, out used, out val);
    Check("depth: region dispersa -> medida descartada por validez", med == 0 && used == 1200 && val < 0.10);

    // Oclusion parcial: media region valida conserva la medida.
    short[] half = new short[200 * 200];
    for (var y = 0; y < 200; y++)
        for (var x = 0; x < 100; x++)
            half[y * 200 + x] = 650;
    med = DepthStats.MedianRegion(half, 200, 200, 100, 100, 50, 50, out mad, out used, out val);
    Check("depth: oclusion parcial -> medida con validez media", med == 650 && val > 0.4 && val < 0.6);

    // Fuera de rango de cabeza (0,3-2,5 m) descartado de las muestras.
    short[] mixed = new short[200 * 200];
    for (var y = 0; y < 200; y++)
        for (var x = 0; x < 200; x++)
            mixed[y * 200 + x] = (short)(x < 100 ? 300 : (x < 120 ? 2500 : 700));
    med = DepthStats.MedianRegion(mixed, 200, 200, 100, 100, 60, 60, out mad, out used, out val);
    Check("depth: fuera de rango descartado, mediana de las validas", med == 700 && used == 4800);

    // Region recortada por el borde: la validez se mide sobre la region real.
    med = DepthStats.MedianRegion(dense, 200, 200, 10, 100, 30, 30, out mad, out used, out val);
    Check("depth: region en el borde recortada", med == 700 && used == 40 * 60);

    // Fase 4: perfiles de comportamiento (TrackingProfile).
    var pr = new RoiTracker();
    Check("perfil: nombre desconocido -> false", !TrackingProfile.Apply(pr, "turbo"));
    Check("perfil: precision reproduce los defaults medidos",
        TrackingProfile.Apply(pr, "precision")
        && pr.BaseMarginFraction == 0.15 && pr.Predictor == RoiPredictor.KalmanCv
        && pr.GlobalSearchEveryFrames == 0 && pr.MaxMissed == 4);

    var pe = new RoiTracker();
    Check("perfil: extended aplica margen y cadencia",
        TrackingProfile.Apply(pe, "extended")
        && pe.BaseMarginFraction == 0.25 && pe.GlobalSearchEveryFrames == 30);

    // Con la misma deteccion y el mismo movimiento, el ROI de Extended crece
    // mas (margen adaptativo mas amplio y crecimiento mas rapido).
    var p1 = new RoiTracker();
    var p2 = new RoiTracker();
    TrackingProfile.Apply(p1, "precision");
    TrackingProfile.Apply(p2, "extended");
    for (var i = 0; i < 4; i++) p1.Update(300 + i * 8, 200, 100, 100);
    for (var i = 0; i < 4; i++) p2.Update(300 + i * 8, 200, 100, 100);
    int x1 = 0, y1 = 0, w1 = 0, h1 = 0, x2 = 0, y2 = 0, w2 = 0, h2 = 0;
    Check("perfil: extended propone ROI mas amplia que precision",
        p1.TryPredict(out x1, out y1, out w1, out h1)
        && p2.TryPredict(out x2, out y2, out w2, out h2)
        && (double)w2 * h2 > (double)w1 * h1, $"p {w1}x{h1} e {w2}x{h2}");

    // Global programado: con cadencia 2, el segundo frame Tras confirmar
    // vuelve a global aunque la ROI sea fiable.
    var pg = new RoiTracker { GlobalSearchEveryFrames = 2 };
    pg.Update(300, 200, 100, 100);
    pg.Update(308, 200, 100, 100);
    pg.Update(316, 200, 100, 100);
    Check("perfil: global programado no bloquea el primer frame",
        pg.TryPredict(out _, out _, out _, out _));
    Check("perfil: global programado fuerza global en la cadencia",
        !pg.TryPredict(out _, out _, out _, out _));
    Check("perfil: tras el global programado vuelve a predecir",
        pg.TryPredict(out _, out _, out _, out _));

    // Fase 4 slice 2: motivos y contadores del rastreador (propuesta 6).
    var rr = new RoiTracker();
    Check("roi: sin cara -> motivo no-face",
        !rr.TryPredict(out _, out _, out _, out _) && rr.LastGlobalReason == "no-face");
    rr.Update(300, 200, 100, 100);
    Check("roi: con estado -> motivo de exito",
        rr.TryPredict(out _, out _, out _, out _) && rr.LastGlobalReason == "-"
        && rr.LastRoiW > 0 && rr.LastRoiH > 0 && rr.LastRoiX >= 0 && rr.LastRoiY >= 0);
    for (var i = 0; i < 5; i++) rr.NotifyMiss();
    Check("roi: perdidas suficientes -> motivo lost",
        !rr.TryPredict(out _, out _, out _, out _) && rr.LastGlobalReason == "lost");
    rr.Update(320, 200, 100, 100);
    Check("roi: reacquisition contada", rr.Reacquires == 1 && rr.Misses == 5);

    // Riesgos 5-6 de la auditoria de captura: deteccion de perdida de frames
    // por hueco en los timestamps nativos del sensor.
    {
        var det = new FrameLossDetector(33);
        Check("flujos: primer timestamp no cuenta nada", det.Feed(1000) == 0 && det.Dropped == 0);
        Check("flujos: cadencia normal sin perdida", det.Feed(1033) == 0 && det.Feed(1066) == 0 && det.Dropped == 0);
        Check("flujos: jitter de 40 ms se ignora", det.Feed(1106) == 0 && det.Dropped == 0);
        Check("flujos: hueco de 100 ms cuenta 2 perdidos", det.Feed(1206) == 2 && det.Dropped == 2);
        Check("flujos: hueco de 1 ms hacia atras no resta", det.Feed(900) == 0 && det.Dropped == 2);
        Check("flujos: vuelta a cadencia suma normal", det.Feed(933) == 0 && det.Dropped == 2);
    }

    // Duplicados medidos en vivo: mismo timestamp dos veces y salto de 2
    // periodos es entrega repetida, no perdida (PRUEBAS 41).
    {
        var dup = new FrameLossDetector(33);
        Check("flujos duplicados: patrón 0/+66 no cuenta perdida",
            dup.Feed(0) == 0 && dup.Feed(0) == 0 && dup.Feed(66) == 0 && dup.Feed(66) == 0
            && dup.Feed(132) == 0 && dup.Feed(132) == 0 && dup.Dropped == 0);
        Check("flujos duplicados: salto de 2 periodos sin duplicado si cuenta",
            dup.Feed(198) == 0 && dup.Feed(264) == 1 && dup.Dropped == 1);
    }
}

Console.WriteLine(failures == 0
    ? $"\nTodos los tests OK ({passes} comprobaciones)."
    : $"\n{failures} test(s) fallando de {passes + failures}.");

return failures == 0 ? 0 : 1;
