using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Simtrack.Core.Models;
using Simtrack.Core.Replay;
using Simtrack.Core.Tracking;

const string Usage = """
Uso:
  dotnet run --project Simtrack.Replay -- <fichero> [--settings simtrack.settings.json] [--out salida.csv]

  <fichero>:
    - rawlog del host (--rawlog=crudo.csv): "ms;yaw;pitch;roll;calidad;ancho_cara"
    - poses.csv de la app (primeras 10 columnas; filas kinect/external)

Replaya las poses por PoseFusion (con los ajustes indicados o los de por
defecto) y saca media, sd y saltos de la salida tras 2 s de calentamiento.
""";

if (args.Length < 1 || args[0] is "-h" or "--help")
{
    Console.WriteLine(Usage);
    return args.Length < 1 ? 2 : 0;
}

string input = args[0];

if (!File.Exists(input))
{
    Console.Error.WriteLine("No existe " + input);
    return 2;
}

string? settingsPath = null;
string? outPath = null;

for (int i = 1; i < args.Length; i++)
{
    if (args[i] == "--settings" && i + 1 < args.Length) settingsPath = args[++i];
    else if (args[i] == "--out" && i + 1 < args.Length) outPath = args[++i];
    else
    {
        Console.Error.WriteLine("Argumento desconocido: " + args[i]);
        Console.WriteLine(Usage);
        return 2;
    }
}

var fusion = new PoseFusion();

if (settingsPath is not null)
{
    try
    {
        PoseSettings? loaded = JsonSerializer.Deserialize<PoseSettings>(File.ReadAllText(settingsPath));

        if (loaded is null)
        {
            Console.Error.WriteLine("No se pudo leer " + settingsPath);
            return 2;
        }

        CopySettings(loaded, fusion.Settings);
        Console.WriteLine("Ajustes: " + settingsPath);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("Ajustes invalidos: " + ex.Message);
        return 2;
    }
}
else
{
    Console.WriteLine("Ajustes: por defecto de PoseSettings");
}

string? firstLine = null;

using (IEnumerator<string> enumerator = File.ReadLines(input).GetEnumerator())
{
    if (enumerator.MoveNext())
        firstLine = enumerator.Current;
}

bool poseCsv = firstLine is not null && firstLine.StartsWith("utc;", StringComparison.OrdinalIgnoreCase);

var yaw = new List<double>(); var pitch = new List<double>(); var roll = new List<double>();
var px = new List<double>(); var py = new List<double>(); var pz = new List<double>();
var sYaw = new List<double>(); var sPitch = new List<double>(); var sRoll = new List<double>();
var sX = new List<double>(); var sY = new List<double>(); var sZ = new List<double>();

double? prevYaw = null, prevPitch = null, prevRoll = null, prevX = null, prevY = null, prevZ = null;
long firstMs = 0, prevMs = 0;
bool first = true;
int count = 0, skippedWarmup = 0, ignored = 0;

using StreamWriter? writer = outPath is null ? null : new StreamWriter(outPath, false, new UTF8Encoding(false));

if (writer is not null)
    writer.WriteLine("ms;yaw_deg;pitch_deg;roll_deg;x_cm;y_cm;z_cm");

foreach (string line in File.ReadLines(input))
{
    bool ok = poseCsv ? PoseLog.TryParsePoseCsvLine(line, out ReplaySample sample) : PoseLog.TryParseRawLogLine(line, out sample);

    if (!ok)
    {
        ignored++;
        continue;
    }

    if (first)
    {
        first = false;
        firstMs = sample.Ms;
    }

    double dt = firstMs == sample.Ms ? 1.0 / 30.0 : Math.Max(0.001, (sample.Ms - prevMs) / 1000.0);
    prevMs = sample.Ms;

    var pose = new HeadPose
    {
        X = sample.X,
        Y = sample.Y,
        Z = sample.Z,
        YawDeg = sample.YawDeg,
        PitchDeg = sample.PitchDeg,
        RollDeg = sample.RollDeg,
        Quality = sample.Quality,
        ReceivedAt = DateTime.UtcNow
    };

    fusion.ApplySourcePose(pose, TimeSpan.FromSeconds(dt));

    if (sample.Ms - firstMs < 2000)
    {
        skippedWarmup++;
        continue;
    }

    PoseSample p = fusion.CurrentPose;
    double ydeg = p.Yaw * 180.0 / Math.PI;
    double pdeg = p.Pitch * 180.0 / Math.PI;
    double rdeg = p.Roll * 180.0 / Math.PI;

    yaw.Add(ydeg); pitch.Add(pdeg); roll.Add(rdeg);
    px.Add(p.X); py.Add(p.Y); pz.Add(p.Z);

    if (prevYaw is not null)
    {
        sYaw.Add(Math.Abs(ydeg - prevYaw.Value));
        sPitch.Add(Math.Abs(pdeg - prevPitch!.Value));
        sRoll.Add(Math.Abs(rdeg - prevRoll!.Value));
        sX.Add(Math.Abs(p.X - prevX!.Value));
        sY.Add(Math.Abs(p.Y - prevY!.Value));
        sZ.Add(Math.Abs(p.Z - prevZ!.Value));
    }

    prevYaw = ydeg; prevPitch = pdeg; prevRoll = rdeg;
    prevX = p.X; prevY = p.Y; prevZ = p.Z;

    writer?.WriteLine(string.Format(CultureInfo.InvariantCulture,
        "{0};{1:F3};{2:F3};{3:F3};{4:F3};{5:F3};{6:F3}", sample.Ms, ydeg, pdeg, rdeg, p.X, p.Y, p.Z));

    count++;
}

Console.WriteLine($"Entrada: {input}  ({(poseCsv ? "poses.csv" : "rawlog")}; ignoradas {ignored})");
Console.WriteLine($"Muestras: {count}  (calentamiento {skippedWarmup})" + (count > 0 ? $"  duracion {(prevMs - firstMs) / 1000.0:F1} s" : ""));

if (count == 0)
{
    Console.WriteLine("Sin muestras validas.");
    return 1;
}

Console.WriteLine();
Console.WriteLine($"{"eje",-6} {"media",9} {"sd",9} {"salto medio",12} {"salto p95",10} {"salto max",10}");
Print("yaw", yaw, sYaw);
Print("pitch", pitch, sPitch);
Print("roll", roll, sRoll);
Print("X cm", px, sX);
Print("Y cm", py, sY);
Print("Z cm", pz, sZ);

return 0;

void Print(string name, List<double> values, List<double> steps)
{
    double mean = values.Average();
    double sd = Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / Math.Max(1, values.Count));

    double[] sorted = steps.ToArray();
    Array.Sort(sorted);
    double p95 = sorted.Length == 0 ? 0 : sorted[Math.Min(sorted.Length - 1, (int)Math.Round((sorted.Length - 1) * 0.95))];
    double stepMean = sorted.Length == 0 ? 0 : sorted.Average();
    double stepMax = sorted.Length == 0 ? 0 : sorted[^1];

    Console.WriteLine($"{name,-6} {mean,9:F2} {sd,9:F2} {stepMean,12:F2} {p95,10:F2} {stepMax,10:F2}");
}

static void CopySettings(PoseSettings from, PoseSettings to)
{
    foreach (PropertyInfo property in typeof(PoseSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
    {
        if (property.CanRead && property.CanWrite)
            property.SetValue(to, property.GetValue(from));
    }
}
