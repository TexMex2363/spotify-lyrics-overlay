using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LyricsOverlay.Models;

namespace LyricsOverlay.Services.Spotify
{
    public enum ApiResultKind
    {
        Ok,
        NothingPlaying,
        Unauthorized,
        Forbidden,
        RateLimited,
        NetworkError,
        ServerError
    }

    public sealed class ApiResult
    {
        public ApiResultKind Kind { get; init; }
        public PlaybackSnapshot? Snapshot { get; init; }
        public TimeSpan RetryAfter { get; init; }
        public string Message { get; init; } = "";
    }

    /// <summary>Minimaler Client für den benötigten Teil der Spotify Web API.</summary>
    public static class SpotifyApi
    {
        private const string CurrentlyPlayingUrl = "https://api.spotify.com/v1/me/player/currently-playing?additional_types=track,episode";

        public static async Task<ApiResult> GetCurrentlyPlayingAsync(string accessToken, CancellationToken ct)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, CurrentlyPlayingUrl);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                var requestTime = DateTime.UtcNow;
                using var resp = await Http.Client.SendAsync(req, ct).ConfigureAwait(false);
                var responseTime = DateTime.UtcNow;

                switch (resp.StatusCode)
                {
                    case HttpStatusCode.NoContent:
                        return new ApiResult { Kind = ApiResultKind.NothingPlaying };
                    case HttpStatusCode.Unauthorized:
                        return new ApiResult { Kind = ApiResultKind.Unauthorized, Message = "Zugriffstoken abgelaufen." };
                    case HttpStatusCode.Forbidden:
                        var body403 = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        return new ApiResult
                        {
                            Kind = ApiResultKind.Forbidden,
                            Message = "Spotify verweigert den Zugriff. Ist dein Konto im Spotify-Dashboard unter „User Management“ eingetragen " +
                                      "und hat der App-Inhaber Premium? (" + Truncate(body403, 160) + ")"
                        };
                    case (HttpStatusCode)429:
                        var ra = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(10);
                        if (ra < TimeSpan.FromSeconds(1)) ra = TimeSpan.FromSeconds(5);
                        return new ApiResult { Kind = ApiResultKind.RateLimited, RetryAfter = ra, Message = "Zu viele Anfragen – Spotify bremst kurz." };
                }

                if ((int)resp.StatusCode >= 500)
                    return new ApiResult { Kind = ApiResultKind.ServerError, Message = $"Spotify-Serverfehler {(int)resp.StatusCode}." };
                if (!resp.IsSuccessStatusCode)
                    return new ApiResult { Kind = ApiResultKind.ServerError, Message = $"Unerwartete Antwort {(int)resp.StatusCode}." };

                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(json)) return new ApiResult { Kind = ApiResultKind.NothingPlaying };

                // Mitte zwischen Anfrage und Antwort als Messzeitpunkt (gleicht Netzwerklatenz aus)
                var stamp = requestTime + TimeSpan.FromTicks((responseTime - requestTime).Ticks / 2);
                var snap = Parse(json, stamp);
                return snap?.Track == null
                    ? new ApiResult { Kind = ApiResultKind.NothingPlaying }
                    : new ApiResult { Kind = ApiResultKind.Ok, Snapshot = snap };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (Http.IsNetworkError(ex))
            {
                return new ApiResult { Kind = ApiResultKind.NetworkError, Message = "Keine Verbindung zu Spotify: " + ex.Message };
            }
        }

        /// <summary>Wandelt die JSON-Antwort von /me/player/currently-playing in einen Snapshot um.</summary>
        internal static PlaybackSnapshot? Parse(string json, DateTime timestampUtc)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            bool isPlaying = root.TryGetProperty("is_playing", out var ip) && ip.ValueKind == JsonValueKind.True;
            long progress = root.TryGetProperty("progress_ms", out var pm) && pm.ValueKind == JsonValueKind.Number ? pm.GetInt64() : 0;

            if (!root.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object)
                return new PlaybackSnapshot { IsPlaying = isPlaying, ProgressMs = progress, TimestampUtc = timestampUtc, Source = PlaybackSourceKind.SpotifyWebApi };

            string type = item.TryGetProperty("type", out var t) ? t.GetString() ?? "track" : "track";
            string id = item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() ?? "" : "";
            string name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            long duration = item.TryGetProperty("duration_ms", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : 0;

            string artist = "", album = "";
            string? cover = null;
            if (type == "episode")
            {
                if (item.TryGetProperty("show", out var show))
                {
                    artist = show.TryGetProperty("publisher", out var pub) ? pub.GetString() ?? "" : "";
                    album = show.TryGetProperty("name", out var sn) ? sn.GetString() ?? "" : "";
                    cover = PickImage(show);
                }
            }
            else
            {
                if (item.TryGetProperty("artists", out var arts) && arts.ValueKind == JsonValueKind.Array)
                    artist = string.Join(", ", arts.EnumerateArray()
                        .Select(a => a.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "")
                        .Where(s => s.Length > 0));
                if (item.TryGetProperty("album", out var alb))
                {
                    album = alb.TryGetProperty("name", out var aln) ? aln.GetString() ?? "" : "";
                    cover = PickImage(alb);
                }
            }

            return new PlaybackSnapshot
            {
                Track = new TrackInfo
                {
                    Id = id,
                    Title = name,
                    Artist = artist,
                    Album = album,
                    DurationMs = duration,
                    CoverUrl = cover,
                    IsEpisode = type == "episode"
                },
                IsPlaying = isPlaying,
                ProgressMs = progress,
                TimestampUtc = timestampUtc,
                Source = PlaybackSourceKind.SpotifyWebApi
            };
        }

        private static string? PickImage(JsonElement obj)
        {
            if (!obj.TryGetProperty("images", out var imgs) || imgs.ValueKind != JsonValueKind.Array) return null;
            string? best = null;
            int bestDiff = int.MaxValue;
            foreach (var img in imgs.EnumerateArray())
            {
                var url = img.TryGetProperty("url", out var u) ? u.GetString() : null;
                int w = img.TryGetProperty("width", out var wEl) && wEl.ValueKind == JsonValueKind.Number ? wEl.GetInt32() : 300;
                int diff = Math.Abs(w - 300); // ~300 px reicht für das Overlay
                if (url != null && diff < bestDiff) { best = url; bestDiff = diff; }
            }
            return best;
        }

        private static string Truncate(string s, int max) => s.Length <= max ? s : s.Substring(0, max) + "…";
    }
}
