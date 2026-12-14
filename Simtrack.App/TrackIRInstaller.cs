using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Simtrack.App;

/// <summary>
/// Registra el puente NPClient / TrackIR en Windows para que cualquier juego
/// que use el SDK de NaturalPoint detecte la pose sin tocar el juego.
///
/// - Copia NPClient64.dll (juegos de 64 bits) y NPClient.dll (32 bits) a una
///   carpeta estable dentro de %LocalAppData%\Simtrack\TrackIR.
/// - Escribe "Path" en
///   HKCU\Software\NaturalPoint\NATURALPOINT\NPClient Location (todos los
///   usuarios de la sesión, sin permisos de administrador) y, si se puede,
///   también en HKLM (las dos vistas, 64 y WOW6432Node) para todos.
/// </summary>
internal static class TrackIRInstaller
{
    public const string RegistrySubKey = @"Software\NaturalPoint\NATURALPOINT\NPClient Location";
    public const string RegistryValue = "Path";

    public sealed class Status
    {
        public bool Installed;
        public string Detail = "";
    }

    private const string BackupSubKey = @"Software\Simtrack\TrackIRBackup";

    public static string TargetDirectory =>
        Path.Combine(SimtrackPaths.DataDirectory, "TrackIR");

    public static Status GetStatus()
    {
        var status = new Status();

        string? dir = ReadPath(Registry.CurrentUser, RegistrySubKey);

        if (string.IsNullOrEmpty(dir))
            dir = ReadPath(Registry.LocalMachine, RegistrySubKey);

        if (string.IsNullOrEmpty(dir))
            dir = ReadPath(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\NaturalPoint\NATURALPOINT\NPClient Location");

        if (string.IsNullOrEmpty(dir))
        {
            status.Installed = false;
            status.Detail = "Sin clave NPClient Location en el registro";
            return status;
        }

        string folder = dir.TrimEnd('\\');
        bool dll64 = File.Exists(Path.Combine(folder, "NPClient64.dll"));
        bool dll32 = File.Exists(Path.Combine(folder, "NPClient.dll"));

        status.Installed = dll64;
        status.Detail = dir
            + " · 64 bits " + (dll64 ? "OK" : "falta")
            + " · 32 bits " + (dll32 ? "OK" : "falta");

        return status;
    }

    private static string? ReadPath(RegistryKey root, string subKey)
    {
        try
        {
            using RegistryKey? key = root.OpenSubKey(subKey);
            return key?.GetValue(RegistryValue) as string;
        }
        catch
        {
            return null;
        }
    }

    private static void BackupIfNeeded()
    {
        try
        {
            using RegistryKey backup = Registry.CurrentUser.CreateSubKey(BackupSubKey);

            if (backup.GetValue("Saved") as string == "1")
                return;

            string? userPath = ReadPath(Registry.CurrentUser, RegistrySubKey);
            string? machinePath = ReadPath(Registry.LocalMachine, RegistrySubKey);
            string? machine32Path = ReadPath(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\NaturalPoint\NATURALPOINT\NPClient Location");

            if (!string.IsNullOrEmpty(userPath)) backup.SetValue("UserPath", userPath);
            if (!string.IsNullOrEmpty(machinePath)) backup.SetValue("MachinePath", machinePath);
            if (!string.IsNullOrEmpty(machine32Path)) backup.SetValue("Machine32Path", machine32Path);

            backup.SetValue("Saved", "1", RegistryValueKind.String);
        }
        catch
        {
        }
    }

    /// <summary>Restaura el registro previo a la instalacion (o lo borra si no habia).</summary>
    public static string RestorePrevious()
    {
        try
        {
            using RegistryKey? backup = Registry.CurrentUser.OpenSubKey(BackupSubKey);

            if (backup is null || backup.GetValue("Saved") as string != "1")
                return "No hay copia previa del registro de TrackIR.";

            string? userPath = backup.GetValue("UserPath") as string;
            string? machinePath = backup.GetValue("MachinePath") as string;
            string? machine32Path = backup.GetValue("Machine32Path") as string;

            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistrySubKey))
            {
                if (string.IsNullOrEmpty(userPath))
                    key.DeleteValue(RegistryValue, false);
                else
                    key.SetValue(RegistryValue, userPath, RegistryValueKind.String);
            }

            // HKLM necesita administrador: se intenta con reg.exe elevado solo si habia valor.
            if (!string.IsNullOrEmpty(machinePath))
            {
                try
                {
                    var info = new ProcessStartInfo("reg.exe", $"add \"HKLM\\{RegistrySubKey}\" /v {RegistryValue} /t REG_SZ /d \"{machinePath}\" /f")
                    {
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    Process.Start(info)?.WaitForExit(15000);
                }
                catch
                {
                }
            }

            if (!string.IsNullOrEmpty(machine32Path))
            {
                try
                {
                    var info = new ProcessStartInfo("reg.exe", $"add \"HKLM\\SOFTWARE\\WOW6432Node\\NaturalPoint\\NATURALPOINT\\NPClient Location\" /v {RegistryValue} /t REG_SZ /d \"{machine32Path}\" /f")
                    {
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    Process.Start(info)?.WaitForExit(15000);
                }
                catch
                {
                }
            }

            using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(BackupSubKey, true))
            {
                key?.DeleteValue("Saved", false);
            }

            return "Registro de TrackIR restaurado al estado anterior.";
        }
        catch (Exception ex)
        {
            return "Error restaurando: " + ex.Message;
        }
    }

    /// <summary>Instalación para el usuario actual (sin UAC). Idempotente.</summary>
    public static string EnsureUserInstall()
    {
        try
        {
            BackupIfNeeded();
            bool inPlace;
            string target = ResolvePayloadDirectory(out inPlace);
            int copied;

            if (inPlace)
            {
                copied = File.Exists(Path.Combine(target, "NPClient.dll")) ? 2 : 1;
            }
            else
            {
                string baseDir = AppContext.BaseDirectory;
                bool have64 = File.Exists(Path.Combine(baseDir, "NPClient64.dll"));

                if (!have64)
                    return "error: falta NPClient64.dll junto a la aplicacion";

                Directory.CreateDirectory(target);
                copied = CopyPayload(target);
            }

            // La convencion del SDK (y el cliente de OpenTrack) espera la
            // carpeta CON barra final: luego le concatenan "NPClient64.dll".
            string regPath = target.EndsWith("\\") ? target : target + "\\";

            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistrySubKey))
                key.SetValue(RegistryValue, regPath, RegistryValueKind.String);

            return copied + "/2 DLLs en " + target;
        }
        catch (Exception ex)
        {
            return "error: " + ex.Message;
        }
    }

    /// <summary>Instalación completa: usuario + máquina (pide elevación si hace falta).</summary>
    private static string WithSlash(string dir)
    {
        return dir.EndsWith("\\") ? dir : dir + "\\";
    }

    public static string Install()
    {
        string user = EnsureUserInstall();

        if (user.StartsWith("error", StringComparison.OrdinalIgnoreCase))
            return user;

        bool machine = WriteMachineKeys();
        return "usuario OK · máquina " + (machine ? "OK" : "no (sin permisos de administrador)") + " · " + user;
    }

    /// <summary>Carpeta que contiene las DLL del puente que se van a registrar.</summary>
    private static string ResolvePayloadDirectory(out bool alreadyInPlace)
    {
        string baseDir = AppContext.BaseDirectory;
        string nextToExe = Path.Combine(baseDir, "TrackIR");

        if (File.Exists(Path.Combine(nextToExe, "NPClient64.dll")))
        {
            alreadyInPlace = true;
            return nextToExe;
        }

        alreadyInPlace = false;
        return TargetDirectory;
    }

    private static int CopyPayload(string target)
    {
        int copied = 0;
        string baseDir = AppContext.BaseDirectory;

        foreach (string name in new[] { "NPClient64.dll", "NPClient.dll" })
        {
            string src = Path.Combine(baseDir, "TrackIR", name);

            if (!File.Exists(src))
                src = Path.Combine(baseDir, name);

            if (!File.Exists(src))
                continue;

            string dst = Path.Combine(target, name);

            if (File.Exists(dst) && FilesEqual(src, dst))
            {
                copied++;
                continue;
            }

            File.Copy(src, dst, true);
            copied++;
        }

        string iniSrc = Path.Combine(baseDir, "TrackIR", "npclient_shim.ini");

        if (File.Exists(iniSrc))
        {
            string iniDst = Path.Combine(target, "npclient_shim.ini");

            if (!File.Exists(iniDst))
                File.Copy(iniSrc, iniDst, false);
        }

        return copied;
    }

    private static bool FilesEqual(string a, string b)
    {
        try
        {
            var fa = new FileInfo(a);
            var fb = new FileInfo(b);

            if (fa.Length != fb.Length)
                return false;

            byte[] da = File.ReadAllBytes(a);
            byte[] db = File.ReadAllBytes(b);

            if (da.Length != db.Length)
                return false;

            for (int i = 0; i < da.Length; i++)
            {
                if (da[i] != db[i])
                    return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool WriteMachineKeys()
    {
        string target = WithSlash(ResolvePayloadDirectory(out bool _));

        // Si ya está escrito y apunta a la carpeta, no molestar con UAC.
        if (ReadPath(Registry.LocalMachine, RegistrySubKey) == target &&
            ReadPath(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\NaturalPoint\NATURALPOINT\NPClient Location") == target)
        {
            return true;
        }

        string[] subKeys =
        {
            @"HKLM\SOFTWARE\NaturalPoint\NATURALPOINT\NPClient Location",
            @"HKLM\SOFTWARE\WOW6432Node\NaturalPoint\NATURALPOINT\NPClient Location"
        };

        foreach (string subKey in subKeys)
        {
            try
            {
                string args = $"add \"{subKey}\" /v {RegistryValue} /t REG_SZ /d \"{target}\" /f";
                var info = new ProcessStartInfo("reg.exe", args)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using Process? process = Process.Start(info);

                if (process is null || !process.WaitForExit(20000))
                    return false;
            }
            catch
            {
                return false;
            }
        }

        return true;
    }
}
