using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace LyricsOverlay.Services
{
    /// <summary>
    /// Sucht auf GitHub nach einer neueren Version und startet auf Wunsch den Installer im Hintergrund.
    /// Funktioniert nur, wenn das Repository öffentlich ist (sonst bleibt die Suche still ohne Ergebnis).
    /// </summary>
    public sealed class UpdateInfo
    {
        public Version Version { get; init; } = new(0, 0, 0);
        public string DownloadUrl { get; init; } = "";
        public string FileName { get; init; } = "";
    }

    public static class UpdateService
    {
        private const string LatestUrl = "https://api.github.com/repos/TexMex2363/spotify-lyrics-overlay/releases/latest";

        public static Version CurrentVersion
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
                return new Version(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0));
            }
        }

        public static async Task<UpdateInfo?> CheckAsync()
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
                req.Headers.Add("Accept", "application/vnd.github+json");
                using var resp = await Http.Client.SendAsync(req).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    Log.Info("Update-Suche: HTTP " + (int)resp.StatusCode);
                    return null;
                }
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                return ParseRelease(doc.RootElement, CurrentVersion);
            }
            catch (Exception ex)
            {
                Log.Warn("Update-Suche fehlgeschlagen", ex);
                return null;
            }
        }

        internal static UpdateInfo? ParseRelease(JsonElement root, Version current)
        {
            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest)) return null;
            if (latest <= current) return null;
            if (!root.TryGetProperty("assets", out var assets)) return null;
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (name.Contains("Setup", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    var url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                    if (url.StartsWith("https://github.com/TexMex2363/", StringComparison.Ordinal))
                        return new UpdateInfo { Version = latest, DownloadUrl = url, FileName = name };
                }
            }
            return null;
        }

        /// <summary>Lädt den Installer herunter und startet ihn unsichtbar. Der Installer schließt die App und startet sie neu.</summary>
        public static async Task<bool> DownloadAndInstallAsync(UpdateInfo info)
        {
            try
            {
                var dir = Path.Combine(Path.GetTempPath(), "SpotifyLyricsOverlayUpdate");
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, info.FileName);
                using (var resp = await Http.Client.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    await using var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    await using var dst = File.Create(file);
                    await src.CopyToAsync(dst).ConfigureAwait(false);
                }
                Process.Start(new ProcessStartInfo(file, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS")
                {
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Update fehlgeschlagen", ex);
                return false;
            }
        }
    }
}
