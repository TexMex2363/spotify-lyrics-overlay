using System;
using System.IO;

namespace LyricsOverlay.Services
{
    public static class AppPaths
    {
        public const string AppFolderName = "SpotifyLyricsOverlay";

        /// <summary>Kann in Tests überschrieben werden.</summary>
        public static string? OverrideRoot { get; set; }

        public static string RoamingDir => Ensure(OverrideRoot != null
            ? Path.Combine(OverrideRoot, "roaming")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppFolderName));

        public static string LocalDir => Ensure(OverrideRoot != null
            ? Path.Combine(OverrideRoot, "local")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName));

        public static string SettingsFile => Path.Combine(RoamingDir, "settings.json");
        public static string TokenFile => Path.Combine(LocalDir, "spotify.token");
        public static string CacheDir => Ensure(Path.Combine(LocalDir, "cache"));
        public static string CustomLyricsDir => Ensure(Path.Combine(RoamingDir, "lyrics"));
        public static string LogDir => Ensure(Path.Combine(LocalDir, "logs"));

        private static string Ensure(string dir)
        {
            try { Directory.CreateDirectory(dir); } catch { /* wird beim Schreiben erneut gemeldet */ }
            return dir;
        }
    }
}
