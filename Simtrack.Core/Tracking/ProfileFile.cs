using System.Text.Json;

namespace Simtrack.Core.Tracking;

/// <summary>
/// Lectura de un perfil (o preset) exportado como JSON de <see cref="PoseSettings"/>.
/// Se usa al importar y en los tests; no aplica nada por si solo.
/// </summary>
public static class ProfileFile
{
    public static bool TryParse(string? json, out PoseSettings settings)
    {
        settings = new PoseSettings();

        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            PoseSettings? parsed = JsonSerializer.Deserialize<PoseSettings>(json);

            if (parsed is null)
                return false;

            settings = parsed;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
