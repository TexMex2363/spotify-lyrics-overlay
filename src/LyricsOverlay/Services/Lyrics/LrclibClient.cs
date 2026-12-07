using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LyricsOverlay.Models;

namespace LyricsOverlay.Services.Lyrics
{
    public sealed class LrclibRecord
    {
        [JsonPropertyName("id")] public long Id { get; set; }
        [JsonPropertyName("trackName")] public string? TrackName { get; set; }
        [JsonPropertyName("artistName")] public string? ArtistName { get; set; }
        [JsonPropertyName("albumName")] public string? AlbumName { get; set; }
        [JsonPropertyName("duration")] public double? Duration { get; set; }
        [JsonPropertyName("instrumental")] public bool Instrumental { get; set; }
        [JsonPropertyName("plainLyrics")] public string? PlainLyrics { get; set; }
        [JsonPropertyName("syncedLyrics")] public string? SyncedLyrics { get; set; }

        [JsonIgnore] public bool HasSynced => !string.IsNullOrWhiteSpace(SyncedLyrics);
        [JsonIgnore] public bool HasPlain => !string.IsNullOrWhiteSpace(PlainLyrics);
    }

    /// <summary>
    /// Client für die offene, kostenlose LRCLIB-API (https://lrclib.net). Kein API-Schlüssel nötig;
    /// die Anfragen enthalten einen eindeutigen User-Agent, wie von LRCLIB erbeten.
    /// </summary>
    public static class LrclibClient
    {
        private const string BaseUrl = "https://lrclib.net/api";

        /// <summary>Sucht Lyrics zu einem Song. Null = nicht gefunden. Wirft bei Netzwerkfehlern.</summary>
        public static async Task<LrclibRecord?> FindAsync(TrackInfo track, bool preferSynced, CancellationToken ct)
        {
            var artist = PrimaryArtist(track.Artist);
            var title = track.Title;
            var cleanTitle = CleanTitle(title);
            int seconds = (int)Math.Round(track.DurationMs / 1000.0);

            // 1) Exakte Suche per Signatur (Titel, Interpret, Album, Dauer)
            if (seconds > 0)
            {
                var exact = await GetAsync(artist, title, track.Album, seconds, ct).ConfigureAwait(false);
                if (exact != null && (exact.HasSynced || !preferSynced || exact.Instrumental)) return exact;
                if (cleanTitle != title)
                {
                    var exact2 = await GetAsync(artist, cleanTitle, track.Album, seconds, ct).ConfigureAwait(false);
                    if (exact2 != null && (exact2.HasSynced || !preferSynced || exact2.Instrumental)) return exact2;
                    exact ??= exact2;
                }
                // Fallback auf Suche, gefundenes Ergebnis ohne Sync aber merken
                var searched = await SearchBestAsync(artist, cleanTitle, track.DurationMs, preferSynced, ct).ConfigureAwait(false);
                return Better(searched, exact, preferSynced);
            }

            // 2) Ohne Dauer (z. B. Windows-Medienquelle ohne Zeitachse) nur Suche
            return await SearchBestAsync(artist, cleanTitle, track.DurationMs, preferSynced, ct).ConfigureAwait(false);
        }

        private static LrclibRecord? Better(LrclibRecord? a, LrclibRecord? b, bool preferSynced)
        {
            if (a == null) return b;
            if (b == null) return a;
            if (preferSynced && a.HasSynced != b.HasSynced) return a.HasSynced ? a : b;
            return b; // exakter Treffer gewinnt sonst
        }

        private static async Task<LrclibRecord?> GetAsync(string artist, string title, string album, int seconds, CancellationToken ct)
        {
            var url = new StringBuilder(BaseUrl).Append("/get?")
                .Append("artist_name=").Append(Uri.EscapeDataString(artist))
                .Append("&track_name=").Append(Uri.EscapeDataString(title));
            if (!string.IsNullOrWhiteSpace(album)) url.Append("&album_name=").Append(Uri.EscapeDataString(album));
            url.Append("&duration=").Append(seconds);

            using var resp = await Http.Client.GetAsync(url.ToString(), ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotFound) return null;
            if (!resp.IsSuccessStatusCode)
            {
                if ((int)resp.StatusCode >= 500) throw new HttpRequestException($"LRCLIB-Serverfehler {(int)resp.StatusCode}");
                return null;
            }
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<LrclibRecord>(json);
        }

        private static async Task<LrclibRecord?> SearchBestAsync(string artist, string title, long durationMs, bool preferSynced, CancellationToken ct)
        {
            var url = $"{BaseUrl}/search?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
            using var resp = await Http.Client.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                if ((int)resp.StatusCode >= 500) throw new HttpRequestException($"LRCLIB-Serverfehler {(int)resp.StatusCode}");
                return null;
            }
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var list = JsonSerializer.Deserialize<List<LrclibRecord>>(json) ?? new();
            return PickBest(list, title, durationMs, preferSynced);
        }

        /// <summary>Wählt aus Suchergebnissen den passendsten Eintrag (Dauer, Sync, Titel).</summary>
        internal static LrclibRecord? PickBest(IEnumerable<LrclibRecord> candidates, string title, long durationMs, bool preferSynced)
        {
            double target = durationMs / 1000.0;
            var normTitle = Normalize(title);
            LrclibRecord? best = null;
            double bestScore = double.MaxValue;
            foreach (var c in candidates)
            {
                if (!c.HasPlain && !c.HasSynced && !c.Instrumental) continue;
                double score = 0;
                if (target > 0)
                {
                    double diff = Math.Abs((c.Duration ?? 0) - target);
                    if (diff > 8) continue; // andere Version des Songs
                    score += diff;
                }
                if (preferSynced && !c.HasSynced) score += 20;
                if (Normalize(c.TrackName ?? "") != normTitle) score += 5;
                if (score < bestScore) { best = c; bestScore = score; }
            }
            return best;
        }

        /// <summary>Entfernt Zusätze wie „- Remastered 2011“, „(feat. X)“ oder „- Live“.</summary>
        internal static string CleanTitle(string title)
        {
            var t = title ?? "";
            t = Regex.Replace(t, @"\s*[\(\[](feat\.?|ft\.?|with)\s[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"\s+-\s+(\d{4}\s+)?(remaster(ed)?|single version|radio edit|mono|stereo|live|bonus track|re-?recorded|version)\b.*$", "", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"\s*[\(\[](\d{4}\s+)?remaster(ed)?[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
            return t.Trim().Length > 0 ? t.Trim() : (title ?? "").Trim();
        }

        internal static string PrimaryArtist(string artists)
        {
            var a = artists ?? "";
            int comma = a.IndexOf(", ", StringComparison.Ordinal);
            return (comma > 0 ? a.Substring(0, comma) : a).Trim();
        }

        private static string Normalize(string s)
            => Regex.Replace(CleanTitle(s).ToLowerInvariant(), @"[^\p{L}\p{N}]+", "");
    }
}
