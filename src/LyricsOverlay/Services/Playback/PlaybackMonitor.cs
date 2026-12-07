using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using LyricsOverlay.Models;
using LyricsOverlay.Services.Spotify;

namespace LyricsOverlay.Services.Playback
{
    /// <summary>
    /// Fragt die Wiedergabe regelmäßig ab (Web API und/oder Windows-Mediensteuerung),
    /// rechnet die Position zwischen den Abfragen lokal hoch und meldet Song- und Statuswechsel.
    /// Alle Ereignisse werden auf dem UI-Thread ausgelöst.
    /// </summary>
    public sealed class PlaybackMonitor : IDisposable
    {
        private readonly SettingsService _settings;
        private readonly SpotifySession _session;
        private readonly WindowsMediaSource _smtc = new();
        private readonly SemaphoreSlim _wake = new(0, 1);
        private SynchronizationContext? _ui;
        private CancellationTokenSource? _cts;
        private Task? _loop;
        private DateTime _apiBlockedUntilUtc = DateTime.MinValue;
        private int _networkFailures;
        private volatile bool _suspended;

        public PlaybackSnapshot Current { get; private set; } = PlaybackSnapshot.Nothing(PlaybackSourceKind.None);
        public ConnectionState ApiState { get; private set; } = ConnectionState.NotConfigured;
        public string StatusText { get; private set; } = "Starte …";
        public bool SpotifyRunning { get; private set; }

        public event Action<PlaybackSnapshot>? SnapshotUpdated;
        public event Action<TrackInfo?>? TrackChanged;
        public event Action? StatusChanged;

        public PlaybackMonitor(SettingsService settings, SpotifySession session)
        {
            _settings = settings;
            _session = session;
            _smtc.Changed += Poke;
            _session.LoginStateChanged += () => { _apiBlockedUntilUtc = DateTime.MinValue; Poke(); };
        }

        /// <summary>Aktuelle (hochgerechnete) Abspielposition in ms.</summary>
        public long PositionMs
        {
            get
            {
                var c = Current;
                if (c.Track == null) return 0;
                long pos = c.ProgressMs;
                if (c.IsPlaying) pos += (long)(DateTime.UtcNow - c.TimestampUtc).TotalMilliseconds;
                if (c.Track.DurationMs > 0) pos = Math.Min(pos, c.Track.DurationMs);
                return Math.Max(0, pos);
            }
        }

        public void Start()
        {
            if (_loop != null) return;
            _ui = SynchronizationContext.Current;
            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => RunAsync(_cts.Token));
        }

        /// <summary>Pausiert die Abfragen (z. B. wenn das Overlay pausiert ist) – spart Ressourcen.</summary>
        public void SetSuspended(bool suspended)
        {
            _suspended = suspended;
            if (!suspended) Poke();
        }

        /// <summary>Sofortige Abfrage anstoßen.</summary>
        public void Poke()
        {
            try { _wake.Release(); } catch (SemaphoreFullException) { }
        }

        private async Task RunAsync(CancellationToken ct)
        {
            await _smtc.InitAsync().ConfigureAwait(false);
            while (!ct.IsCancellationRequested)
            {
                TimeSpan delay;
                try
                {
                    delay = _suspended ? TimeSpan.FromMinutes(10) : await PollOnceAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log.Error("Fehler in der Wiedergabe-Abfrage.", ex);
                    SetStatus(ApiState, "Interner Fehler – neuer Versuch in Kürze.");
                    delay = TimeSpan.FromSeconds(5);
                }

                try { await _wake.WaitAsync(delay, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                // kurze Entprellung, wenn mehrere SMTC-Ereignisse gleichzeitig kommen
                try { await Task.Delay(120, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
        }

        /// <summary>Eine Abfrage-Runde. Gibt zurück, wann die nächste stattfinden soll.</summary>
        private async Task<TimeSpan> PollOnceAsync(CancellationToken ct)
        {
            var mode = _settings.Settings.SourceMode;
            SpotifyRunning = Process.GetProcessesByName("Spotify").Length > 0;

            PlaybackSnapshot? snap = null;
            TimeSpan? apiDelay = null;
            bool useApi = mode != PlaybackSourceMode.WindowsMediaOnly;
            bool useSmtc = mode != PlaybackSourceMode.WebApiOnly;

            // ---- Web API ----
            if (useApi)
            {
                if (!_session.HasClientId) SetApiState(ConnectionState.NotConfigured);
                else if (!_session.IsLoggedIn) SetApiState(ConnectionState.NotLoggedIn);
                else if (DateTime.UtcNow < _apiBlockedUntilUtc)
                {
                    apiDelay = _apiBlockedUntilUtc - DateTime.UtcNow;
                }
                else
                {
                    var r = await QueryApiAsync(ct).ConfigureAwait(false);
                    switch (r.Kind)
                    {
                        case ApiResultKind.Ok:
                            _networkFailures = 0;
                            SetApiState(ConnectionState.Connected);
                            snap = r.Snapshot;
                            break;
                        case ApiResultKind.NothingPlaying:
                            _networkFailures = 0;
                            SetApiState(ConnectionState.Connected);
                            snap = PlaybackSnapshot.Nothing(PlaybackSourceKind.SpotifyWebApi);
                            break;
                        case ApiResultKind.RateLimited:
                            _apiBlockedUntilUtc = DateTime.UtcNow + r.RetryAfter;
                            SetApiState(ConnectionState.RateLimited);
                            apiDelay = r.RetryAfter;
                            Log.Warn($"Spotify Rate-Limit, Pause {r.RetryAfter.TotalSeconds:0} s.");
                            break;
                        case ApiResultKind.NetworkError:
                            _networkFailures++;
                            SetApiState(ConnectionState.Offline);
                            var backoff = TimeSpan.FromSeconds(Math.Min(60, 3 * Math.Pow(2, Math.Min(_networkFailures - 1, 5))));
                            _apiBlockedUntilUtc = DateTime.UtcNow + backoff;
                            apiDelay = backoff;
                            break;
                        case ApiResultKind.Forbidden:
                            SetApiState(ConnectionState.Error, r.Message);
                            _apiBlockedUntilUtc = DateTime.UtcNow + TimeSpan.FromMinutes(2);
                            Log.Warn(r.Message);
                            break;
                        default:
                            SetApiState(ConnectionState.Error, r.Message);
                            _apiBlockedUntilUtc = DateTime.UtcNow + TimeSpan.FromSeconds(15);
                            break;
                    }
                }
            }

            // ---- Windows-Mediensteuerung (Ersatz bzw. alleinige Quelle) ----
            if (snap == null && useSmtc)
            {
                snap = await _smtc.GetSnapshotAsync().ConfigureAwait(false);
            }
            // Web-API meldet "nichts", aber Spotify spielt lokal? (z. B. privater Modus) → SMTC nehmen
            else if (snap != null && snap.Track == null && useSmtc && SpotifyRunning)
            {
                var local = await _smtc.GetSnapshotAsync().ConfigureAwait(false);
                if (local?.Track != null && local.IsPlaying) snap = local;
            }

            snap ??= PlaybackSnapshot.Nothing(PlaybackSourceKind.None);
            Publish(snap);

            // ---- Nächstes Intervall bestimmen ----
            TimeSpan next;
            if (snap.Track != null && snap.IsPlaying)
            {
                // Web API: alle 3 s abgleichen (lokale Hochrechnung dazwischen); SMTC liefert Ereignisse.
                next = snap.Source == PlaybackSourceKind.SpotifyWebApi
                    ? TimeSpan.FromSeconds(Math.Clamp(_settings.Settings.ApiPollSeconds, 1, 30))
                    : TimeSpan.FromSeconds(5);
                long remaining = snap.Track.DurationMs - PositionMs;
                if (snap.Track.DurationMs > 0 && remaining > 0 && remaining + 400 < next.TotalMilliseconds)
                    next = TimeSpan.FromMilliseconds(remaining + 400); // pünktlich zum Songende neu abfragen
            }
            else if (snap.Track != null)
            {
                next = TimeSpan.FromSeconds(4); // pausiert
            }
            else
            {
                next = TimeSpan.FromSeconds(6); // nichts spielt
            }
            if (apiDelay.HasValue && snap.Source != PlaybackSourceKind.WindowsMedia && apiDelay.Value > next) next = apiDelay.Value;

            UpdateStatusText(snap);
            return next;
        }

        private async Task<ApiResult> QueryApiAsync(CancellationToken ct)
        {
            string? token;
            try
            {
                if (ApiState != ConnectionState.Connected) SetApiState(ConnectionState.Connecting);
                token = await _session.GetAccessTokenAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (Http.IsNetworkError(ex) && !ct.IsCancellationRequested)
            {
                return new ApiResult { Kind = ApiResultKind.NetworkError, Message = ex.Message };
            }
            catch (SpotifyAuthException ex)
            {
                return new ApiResult { Kind = ApiResultKind.ServerError, Message = ex.Message };
            }
            if (token == null)
            {
                SetApiState(ConnectionState.NotLoggedIn);
                return new ApiResult { Kind = ApiResultKind.Unauthorized };
            }

            var r = await SpotifyApi.GetCurrentlyPlayingAsync(token, ct).ConfigureAwait(false);
            if (r.Kind == ApiResultKind.Unauthorized)
            {
                // Token erneuern und einmal wiederholen
                try { token = await _session.GetAccessTokenAsync(ct, forceRefresh: true).ConfigureAwait(false); }
                catch (Exception ex) when (Http.IsNetworkError(ex) && !ct.IsCancellationRequested)
                {
                    return new ApiResult { Kind = ApiResultKind.NetworkError, Message = ex.Message };
                }
                catch (SpotifyAuthException ex)
                {
                    return new ApiResult { Kind = ApiResultKind.ServerError, Message = ex.Message };
                }
                if (token == null) return new ApiResult { Kind = ApiResultKind.Unauthorized };
                r = await SpotifyApi.GetCurrentlyPlayingAsync(token, ct).ConfigureAwait(false);
            }
            return r;
        }

        private void Publish(PlaybackSnapshot snap)
        {
            var old = Current;
            bool trackChanged = !(snap.Track?.SameTrackAs(old.Track) ?? old.Track == null);
            Current = snap;
            Post(() =>
            {
                if (trackChanged)
                {
                    Log.Info("Song: " + (snap.Track?.ToString() ?? "(keiner)") + " via " + snap.Source);
                    TrackChanged?.Invoke(snap.Track);
                }
                SnapshotUpdated?.Invoke(snap);
            });
        }

        private void SetApiState(ConnectionState state, string? message = null)
        {
            if (ApiState == state && message == null) return;
            ApiState = state;
            if (message != null) StatusText = message;
            Post(() => StatusChanged?.Invoke());
        }

        private void SetStatus(ConnectionState state, string text)
        {
            ApiState = state;
            StatusText = text;
            Post(() => StatusChanged?.Invoke());
        }

        private void UpdateStatusText(PlaybackSnapshot snap)
        {
            string text;
            if (snap.Track != null)
                text = snap.IsPlaying ? "Wiedergabe läuft" : "Wiedergabe pausiert";
            else if (ApiState == ConnectionState.Offline)
                text = "Keine Internetverbindung – neuer Versuch läuft automatisch.";
            else if (!SpotifyRunning && (ApiState != ConnectionState.Connected))
                text = "Spotify ist nicht geöffnet.";
            else
                text = "Es wird gerade nichts abgespielt.";

            if (ApiState == ConnectionState.Error && snap.Track == null) return; // Fehlermeldung stehen lassen
            if (text != StatusText)
            {
                StatusText = text;
                Post(() => StatusChanged?.Invoke());
            }
        }

        private void Post(Action a)
        {
            var ui = _ui;
            if (ui != null) ui.Post(_ => SafeInvoke(a), null);
            else SafeInvoke(a);
        }

        private static void SafeInvoke(Action a)
        {
            try { a(); }
            catch (Exception ex) { Log.Error("Fehler in Ereignisbehandlung.", ex); }
        }

        public void Dispose()
        {
            try { _cts?.Cancel(); } catch { }
            _smtc.Dispose();
        }
    }
}
