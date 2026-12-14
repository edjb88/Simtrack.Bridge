using System.Text.Json;

namespace Simtrack.Core;

/// <summary>
/// Comprobación de versión nueva contra GitHub Releases. Lógica pura
/// (parseo y comparación) separada de la red para poder testearla.
/// </summary>
public static class UpdateCheck
{
    public const string LatestReleaseApiUrl =
        "https://api.github.com/repos/edjb88/Simtrack.Bridge/releases/latest";

    /// <summary>Extrae "tag_name" del JSON de la API de releases. Null si no está.</summary>
    public static string? ExtractLatestTag(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("tag_name", out JsonElement tag) &&
                tag.ValueKind == JsonValueKind.String)
                return tag.GetString();
        }
        catch (JsonException)
        {
        }

        return null;
    }

    /// <summary>Parsea "v1.3.1" / "1.3.1" a Version. Null si no es una versión.</summary>
    public static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return null;

        string text = tag.Trim().TrimStart('v', 'V');
        int dash = text.IndexOf('-');
        if (dash >= 0)
            text = text[..dash];

        return Version.TryParse(text, out Version? version) ? version : null;
    }

    /// <summary>True si el tag publicado es más nuevo que la versión actual.</summary>
    public static bool IsNewer(string? latestTag, Version current)
    {
        Version? latest = ParseTag(latestTag);
        if (latest is null)
            return false;

        // Normalizar a 3 componentes: 1.3.1 vs 1.3.1.0 son la misma.
        var latest3 = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));
        var current3 = new Version(current.Major, current.Minor, Math.Max(0, current.Build));
        return latest3 > current3;
    }
}
