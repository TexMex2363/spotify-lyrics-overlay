using System;
using System.Collections.Generic;

namespace LyricsOverlay.Models
{
    public enum ConnectionState
    {
        NotConfigured,   // keine Client ID
        NotLoggedIn,     // Client ID vorhanden, aber nicht angemeldet
        Connecting,
        Connected,
        Offline,         // keine Internetverbindung / Netzwerkfehler
        RateLimited,
        Error
    }

    public enum PlaybackSourceKind
    {
        None,
        SpotifyWebApi,
        WindowsMedia
    }

    /// <summary>Momentaufnahme der Wiedergabe.</summary>
    public sealed class TrackInfo
    {
        public string Id { get; init; } = "";
        public string Title { get; init; } = "";
        public string Artist { get; init; } = "";
        public string Album { get; init; } = "";
        public long DurationMs { get; init; }
        public string? CoverUrl { get; init; }
        public bool IsEpisode { get; init; }

        /// <summary>Stabiler Schlüssel für Cache und Offsets (unabhängig von der Quelle).</summary>
        public string Key => MakeKey(Artist, Title);

        public static string MakeKey(string artist, string title)
            => (Normalize(artist) + "|" + Normalize(title));

        private static string Normalize(string s)
            => (s ?? "").Trim().ToLowerInvariant();

        public bool SameTrackAs(TrackInfo? other)
        {
            if (other == null) return false;
            if (!string.IsNullOrEmpty(Id) && !string.IsNullOrEmpty(other.Id)) return Id == other.Id;
            return Key == other.Key;
        }

        public override string ToString() => $"{Artist} – {Title}";
    }

    public sealed class PlaybackSnapshot
    {
        public TrackInfo? Track { get; init; }
        public bool IsPlaying { get; init; }
        public long ProgressMs { get; init; }
        /// <summary>Zeitpunkt (UTC), zu dem ProgressMs gültig war.</summary>
        public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;
        public PlaybackSourceKind Source { get; init; }

        public static PlaybackSnapshot Nothing(PlaybackSourceKind source) => new() { Source = source };
    }

    public enum LyricsKind
    {
        None,
        Synced,
        Plain,
        Instrumental
    }

    public enum LyricsOrigin
    {
        None,
        Lrclib,
        Cache,
        ManualImport
    }

    public sealed class LyricLine
    {
        /// <summary>Startzeit in Millisekunden; -1 bei unsynchronisierten Texten.</summary>
        public long TimeMs { get; init; }
        public string Text { get; init; } = "";

        public LyricLine() { }
        public LyricLine(long timeMs, string text) { TimeMs = timeMs; Text = text; }
        public override string ToString() => $"[{TimeMs}] {Text}";
    }

    public sealed class LyricsDocument
    {
        public LyricsKind Kind { get; init; }
        public LyricsOrigin Origin { get; init; }
        public IReadOnlyList<LyricLine> Lines { get; init; } = Array.Empty<LyricLine>();
        /// <summary>Im LRC enthaltener [offset:]-Wert in ms (positiv = Text früher).</summary>
        public int FileOffsetMs { get; init; }

        public static readonly LyricsDocument Empty = new() { Kind = LyricsKind.None };

        public bool IsSynced => Kind == LyricsKind.Synced && Lines.Count > 0;

        /// <summary>
        /// Index der Zeile, die zur Position gehört (letzte Zeile mit TimeMs &lt;= Position).
        /// -1, wenn noch keine Zeile begonnen hat.
        /// </summary>
        public int IndexAt(long positionMs)
        {
            if (!IsSynced) return -1;
            int lo = 0, hi = Lines.Count - 1, ans = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (Lines[mid].TimeMs <= positionMs) { ans = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            return ans;
        }
    }
}
