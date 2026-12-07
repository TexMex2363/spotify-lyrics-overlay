using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LyricsOverlay.Models;
using Windows.Media.Control;

namespace LyricsOverlay.Services.Playback
{
    /// <summary>
    /// Liest die aktuelle Wiedergabe der Spotify-Desktop-App über die Windows-Mediensteuerung (SMTC).
    /// Funktioniert ohne Internet und ohne Web-API, aber nur für Spotify auf diesem PC.
    /// </summary>
    public sealed class WindowsMediaSource : IDisposable
    {
        private GlobalSystemMediaTransportControlsSessionManager? _manager;
        private readonly HashSet<GlobalSystemMediaTransportControlsSession> _hooked = new();
        private bool _initFailed;

        /// <summary>Wird ausgelöst, wenn sich Titel, Status oder Position geändert haben.</summary>
        public event Action? Changed;

        public bool Available => _manager != null;

        public async Task InitAsync()
        {
            if (_manager != null || _initFailed) return;
            try
            {
                _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                _manager.SessionsChanged += (_, _) => { HookSessions(); Changed?.Invoke(); };
                HookSessions();
            }
            catch (Exception ex)
            {
                _initFailed = true;
                Log.Warn("Windows-Mediensteuerung nicht verfügbar.", ex);
            }
        }

        private void HookSessions()
        {
            if (_manager == null) return;
            try
            {
                foreach (var s in _manager.GetSessions())
                {
                    if (!IsSpotify(s) || _hooked.Contains(s)) continue;
                    s.MediaPropertiesChanged += (_, _) => Changed?.Invoke();
                    s.PlaybackInfoChanged += (_, _) => Changed?.Invoke();
                    s.TimelinePropertiesChanged += (_, _) => Changed?.Invoke();
                    _hooked.Add(s);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("SMTC-Sitzungen konnten nicht überwacht werden.", ex);
            }
        }

        private static bool IsSpotify(GlobalSystemMediaTransportControlsSession s)
        {
            try { return s.SourceAppUserModelId?.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0; }
            catch { return false; }
        }

        /// <summary>Null, wenn Spotify keine Mediensitzung hat (z. B. nicht geöffnet).</summary>
        public async Task<PlaybackSnapshot?> GetSnapshotAsync()
        {
            if (_manager == null) await InitAsync();
            if (_manager == null) return null;
            try
            {
                var session = _manager.GetSessions().FirstOrDefault(IsSpotify);
                if (session == null) return null;

                var props = await session.TryGetMediaPropertiesAsync();
                var pb = session.GetPlaybackInfo();
                var tl = session.GetTimelineProperties();

                bool playing = pb?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                string title = props?.Title ?? "";
                string artist = props?.Artist ?? "";
                if (string.IsNullOrWhiteSpace(title))
                    return PlaybackSnapshot.Nothing(PlaybackSourceKind.WindowsMedia);

                long duration = tl != null ? (long)(tl.EndTime - tl.StartTime).TotalMilliseconds : 0;
                long pos = tl != null ? (long)tl.Position.TotalMilliseconds : 0;
                var stamp = DateTime.UtcNow;
                if (tl != null && playing && tl.LastUpdatedTime.Year > 2000)
                {
                    // Position zum Zeitpunkt jetzt hochrechnen
                    var age = DateTimeOffset.UtcNow - tl.LastUpdatedTime;
                    if (age > TimeSpan.Zero && age < TimeSpan.FromHours(6)) pos += (long)age.TotalMilliseconds;
                }
                if (duration > 0) pos = Math.Clamp(pos, 0, duration);

                return new PlaybackSnapshot
                {
                    Track = new TrackInfo
                    {
                        Title = title,
                        Artist = artist,
                        Album = props?.AlbumTitle ?? "",
                        DurationMs = Math.Max(0, duration)
                    },
                    IsPlaying = playing,
                    ProgressMs = pos,
                    TimestampUtc = stamp,
                    Source = PlaybackSourceKind.WindowsMedia
                };
            }
            catch (Exception ex)
            {
                Log.Warn("SMTC-Abfrage fehlgeschlagen.", ex);
                return null;
            }
        }

        public void Dispose()
        {
            _hooked.Clear();
            _manager = null;
        }
    }
}
