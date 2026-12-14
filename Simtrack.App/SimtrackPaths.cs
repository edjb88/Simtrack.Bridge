using System;
using System.IO;

namespace Simtrack.App;

/// <summary>
/// Rutas de datos de la aplicacion. Si hay un simtrack.settings.json junto al
/// ejecutable (modo portable) se usa ese; si no, se escribe en
/// %LocalAppData%\Simtrack, que siempre es escribible aunque la app este
/// instalada en Program Files.
/// </summary>
internal static class SimtrackPaths
{
    private const string SettingsFileName = "simtrack.settings.json";

    private static string? _dataDirectory;

    public static string DataDirectory
    {
        get
        {
            if (_dataDirectory is not null)
                return _dataDirectory;

            string local = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Simtrack");

            try
            {
                Directory.CreateDirectory(local);
            }
            catch
            {
            }

            _dataDirectory = local;
            return _dataDirectory;
        }
    }

    public static string SettingsPath
    {
        get
        {
            string portable = Path.Combine(AppContext.BaseDirectory, SettingsFileName);

            if (File.Exists(portable))
                return portable;

            return Path.Combine(DataDirectory, SettingsFileName);
        }
    }

    /// <summary>
    /// Ruta de un log o CSV. En modo portable (hay simtrack.settings.json junto
    /// al .exe) se escribe al lado del ejecutable, igual que los ajustes; si no,
    /// en %LocalAppData%\Simtrack.
    /// </summary>
    public static string LogPath(string fileName)
    {
        string portable = Path.Combine(AppContext.BaseDirectory, SettingsFileName);

        if (File.Exists(portable))
            return Path.Combine(AppContext.BaseDirectory, fileName);

        return Path.Combine(DataDirectory, fileName);
    }
}
