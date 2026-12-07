using System;
using Microsoft.Win32;

namespace LyricsOverlay.Services
{
    /// <summary>Autostart über HKCU\...\Run (nur für den aktuellen Benutzer, keine Admin-Rechte nötig).</summary>
    public static class AutostartService
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "SpotifyLyricsOverlay";
        public const string AutostartArg = "--autostart";

        private static string ExePath => Environment.ProcessPath ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? "";

        private static string Command => $"\"{ExePath}\" {AutostartArg}";

        public static bool IsEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
                return key?.GetValue(ValueName) is string s && s.Length > 0;
            }
            catch (Exception ex)
            {
                Log.Warn("Autostart-Status konnte nicht gelesen werden.", ex);
                return false;
            }
        }

        public static void SetEnabled(bool enabled)
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
            if (enabled) key.SetValue(ValueName, Command, RegistryValueKind.String);
            else if (key.GetValue(ValueName) != null) key.DeleteValue(ValueName, false);
            Log.Info("Autostart " + (enabled ? "aktiviert" : "deaktiviert"));
        }

        /// <summary>Korrigiert den Eintrag, falls die Programmdatei verschoben wurde.</summary>
        public static void RepairIfMoved()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
                if (key?.GetValue(ValueName) is string s && s.Length > 0 && !string.Equals(s, Command, StringComparison.OrdinalIgnoreCase))
                {
                    key.SetValue(ValueName, Command, RegistryValueKind.String);
                    Log.Info("Autostart-Pfad aktualisiert.");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Autostart-Pfad konnte nicht geprüft werden.", ex);
            }
        }
    }
}
