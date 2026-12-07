using System;
using System.IO;
using System.Text;

namespace LyricsOverlay.Services
{
    /// <summary>Einfaches, thread-sicheres Datei-Log mit Größenbegrenzung.</summary>
    public static class Log
    {
        private static readonly object Gate = new();
        private const long MaxBytes = 1_000_000;

        public static string FilePath => Path.Combine(AppPaths.LogDir, "app.log");

        public static void Info(string message) => Write("INFO ", message, null);
        public static void Warn(string message, Exception? ex = null) => Write("WARN ", message, ex);
        public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

        private static void Write(string level, string message, Exception? ex)
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(' ').Append(level).Append(' ').Append(message);
                if (ex != null) sb.AppendLine().Append("    ").Append(ex.GetType().Name).Append(": ").Append(ex.Message)
                                  .AppendLine().Append(ex.StackTrace);
                sb.AppendLine();
                lock (Gate)
                {
                    var path = FilePath;
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        var old = path + ".1";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(path, old);
                    }
                    File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
                }
                System.Diagnostics.Debug.Write(sb.ToString());
            }
            catch
            {
                // Logging darf niemals die Anwendung zum Absturz bringen.
            }
        }
    }
}
