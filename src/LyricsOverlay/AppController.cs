using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using LyricsOverlay.Models;
using LyricsOverlay.Services;
using LyricsOverlay.Services.Lyrics;
using LyricsOverlay.Services.Playback;
using LyricsOverlay.Services.Spotify;
using LyricsOverlay.Views;

namespace LyricsOverlay
{
    /// <summary>Zentrale Steuerung: verbindet Wiedergabe, Lyrics, Overlay, Hauptfenster, Tray und Tastenkombinationen.</summary>
    public sealed class AppController : IDisposable
    {
        public SettingsService SettingsService { get; }
        public AppSettings Settings => SettingsService.Settings;
        public SpotifySession Session { get; }
        public PlaybackMonitor Monitor { get; }
        public LyricsService Lyrics { get; }
        public HotkeyService Hotkeys { get; }

        public TrackInfo? CurrentTrack { get; private set; }
        public LyricsDocument CurrentLyrics { get; private set; } = LyricsDocument.Empty;
        public string LyricsStatus { get; private set; } = "";
        public bool IsPaused { get; private set; }
        public bool IsExiting { get; private set; }
        public bool LoginInProgress { get; private set; }

        /// <summary>Für das Hauptfenster: irgendetwas am Zustand hat sich geändert.</summary>
        public event Action? StateChanged;

        private readonly OverlayWindow _overlay;
        private MainWindow? _main;
        private TrayIcon? _tray;
        private readonly DispatcherTimer _tick;
        private readonly DispatcherTimer _badgeTimer;
        private readonly DispatcherTimer _lyricsRetry;
        private CancellationTokenSource? _lyricsCts;
        private CancellationTokenSource? _loginCts;

        public AppController()
        {
            SettingsService = new SettingsService();
            Session = new SpotifySession(SettingsService);
            Monitor = new PlaybackMonitor(SettingsService, Session);
            Lyrics = new LyricsService(SettingsService);
            Hotkeys = new HotkeyService();

            _overlay = new OverlayWindow(this);

            _tick = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
            _tick.Tick += (_, _) => OnTick();
            _badgeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
            _badgeTimer.Tick += (_, _) => { _badgeTimer.Stop(); UpdateBadge(); };
            _lyricsRetry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _lyricsRetry.Tick += (_, _) => { _lyricsRetry.Stop(); ReloadLyrics(false); };

            Monitor.TrackChanged += OnTrackChanged;
            Monitor.SnapshotUpdated += OnSnapshot;
            Monitor.StatusChanged += () => { UpdateIdleMessage(); RaiseState(); };
            Session.LoginStateChanged += () => Application.Current.Dispatcher.BeginInvoke(new Action(RaiseState));
            Hotkeys.Pressed += OnHotkey;
        }

        public void Start(bool startedByAutostart)
        {
            AutostartService.RepairIfMoved();
            _tray = new TrayIcon(this);
            Hotkeys.RegisterAll(Settings);

            _overlay.ApplySettings();
            _overlay.LyricsView.SetMessage("Warte auf Spotify …");
            if (Settings.OverlayVisible) _overlay.Show();

            Monitor.Start();
            StartUpdateChecks();

            bool showMain = !Settings.FirstRunDone || !(startedByAutostart && Settings.StartMinimized);
            if (!Session.HasClientId) showMain = true;
            if (showMain) OpenSettings(Session.HasClientId ? null : "spotify");
            if (!Settings.FirstRunDone)
            {
                Settings.FirstRunDone = true;
                SaveSettingsSoon();
            }
            if (Hotkeys.FailedActions.Count > 0)
                _tray.ShowInfo("Tastenkombination belegt", "Mindestens eine Tastenkombination wird bereits von einem anderen Programm verwendet. Du kannst sie in den Einstellungen ändern.");
        }

        private System.Windows.Threading.DispatcherTimer? _updateTimer;
        private bool _updateAsked;

        private void StartUpdateChecks()
        {
            _updateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _updateTimer.Tick += async (_, _) =>
            {
                _updateTimer!.Interval = TimeSpan.FromHours(6);
                if (_updateAsked) return;
                var info = await Services.UpdateService.CheckAsync();
                if (info == null) return;
                _updateAsked = true;
                var r = System.Windows.MessageBox.Show(
                    $"Es gibt eine neue Version ({info.Version}). Du hast {Services.UpdateService.CurrentVersion}.\n\nJetzt aktualisieren? Die App startet danach automatisch neu.",
                    "Spotify Lyrics Overlay", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Information);
                if (r == System.Windows.MessageBoxResult.Yes)
                {
                    if (!await Services.UpdateService.DownloadAndInstallAsync(info))
                        System.Windows.MessageBox.Show("Das Update konnte nicht geladen werden. Es wird später erneut versucht.", "Spotify Lyrics Overlay");
                    else return;
                }
                _updateAsked = false;
                _updateTimer.Interval = TimeSpan.FromHours(24);
            };
            _updateTimer.Start();
        }

        public void SaveSettingsSoon() => SettingsService.SaveSoon();

        // ------------------------------------------------------------------ Wiedergabe → Lyrics

        private void OnTrackChanged(TrackInfo? track)
        {
            CurrentTrack = track;
            _overlay.SetTrack(track);
            _lyricsRetry.Stop();
            _lyricsCts?.Cancel();
            CurrentLyrics = LyricsDocument.Empty;

            if (track == null)
            {
                LyricsStatus = "";
                UpdateIdleMessage();
            }
            else
            {
                _ = LoadLyricsAsync(track, false);
            }
            _tray?.Refresh();
            UpdateTimer();
            RaiseState();
        }

        private void OnSnapshot(PlaybackSnapshot snap)
        {
            // Albumcover nachreichen, falls die Web API es liefert, nachdem SMTC den Song zuerst gemeldet hat
            if (snap.Track != null && CurrentTrack != null && snap.Track.SameTrackAs(CurrentTrack)
                && CurrentTrack.CoverUrl == null && snap.Track.CoverUrl != null)
            {
                CurrentTrack = snap.Track;
                _overlay.SetTrack(snap.Track);
            }
            UpdateBadge();
            UpdateTimer();
            OnTick();
            RaiseState();
        }

        private async Task LoadLyricsAsync(TrackInfo track, bool bypassCache)
        {
            var cts = new CancellationTokenSource();
            _lyricsCts = cts;
            LyricsStatus = "Suche Lyrics …";
            _overlay.LyricsView.SetMessage("Suche Lyrics …");
            RaiseState();
            try
            {
                var result = await Lyrics.LoadAsync(track, cts.Token, bypassCache);
                if (cts.IsCancellationRequested || !track.SameTrackAs(CurrentTrack)) return;

                CurrentLyrics = result.Document;
                LyricsStatus = result.Status;
                if (result.Document.Lines.Count > 0 || result.Document.Kind == LyricsKind.Instrumental)
                    _overlay.LyricsView.SetLyrics(result.Document);
                else
                    _overlay.LyricsView.SetMessage(result.NetworkError ? "Lyrics-Dienst nicht erreichbar …" : "Keine Lyrics gefunden");

                if (result.NetworkError) _lyricsRetry.Start();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Error("Lyrics konnten nicht geladen werden.", ex);
                LyricsStatus = "Fehler beim Laden der Lyrics.";
                _overlay.LyricsView.SetMessage("Fehler beim Laden der Lyrics");
                _lyricsRetry.Start();
            }
            UpdateTimer();
            OnTick();
            RaiseState();
        }

        public void ReloadLyrics(bool bypassCache)
        {
            var t = CurrentTrack;
            if (t == null) return;
            _lyricsCts?.Cancel();
            _ = LoadLyricsAsync(t, bypassCache);
        }

        private void UpdateIdleMessage()
        {
            if (CurrentTrack != null) return;
            _overlay.LyricsView.SetMessage(Monitor.StatusText switch
            {
                var s when s.Length > 0 => s,
                _ => "Es wird gerade nichts abgespielt."
            });
        }

        // ------------------------------------------------------------------ Taktgeber für die Hervorhebung

        private void UpdateTimer()
        {
            bool run = Settings.OverlayVisible && !IsPaused && CurrentTrack != null
                       && Monitor.Current.IsPlaying && CurrentLyrics.Lines.Count > 0;
            if (!run) { _tick.Stop(); return; }
            _tick.Interval = CurrentLyrics.IsSynced ? TimeSpan.FromMilliseconds(50) : TimeSpan.FromMilliseconds(500);
            if (!_tick.IsEnabled) _tick.Start();
        }

        private void OnTick()
        {
            if (IsPaused || CurrentTrack == null || CurrentLyrics.Lines.Count == 0) return;
            long pos = Monitor.PositionMs;
            if (CurrentLyrics.IsSynced)
            {
                int idx = CurrentLyrics.IndexAt(pos - Lyrics.GetOffsetMs(CurrentTrack));
                _overlay.LyricsView.SetCurrentIndex(idx);
            }
            else if (CurrentTrack.DurationMs > 0)
            {
                _overlay.LyricsView.SetPlainProgress((double)pos / CurrentTrack.DurationMs);
            }
        }

        private void UpdateBadge()
        {
            if (_badgeTimer.IsEnabled) return; // kurze Meldung gerade sichtbar
            if (IsPaused) _overlay.SetBadge("⏸ Overlay pausiert");
            else if (CurrentTrack != null && !Monitor.Current.IsPlaying) _overlay.SetBadge("⏸");
            else _overlay.SetBadge(null);
        }

        private void FlashBadge(string text)
        {
            _overlay.SetBadge(text);
            _badgeTimer.Stop();
            _badgeTimer.Start();
        }

        // ------------------------------------------------------------------ Aktionen (Menüs, Tastenkürzel, Einstellungen)

        private void OnHotkey(string action)
        {
            switch (action)
            {
                case HotkeyActions.ToggleOverlay: ToggleOverlay(); break;
                case HotkeyActions.NextMode: NextMode(); break;
                case HotkeyActions.OpenSettings: OpenSettings(); break;
                case HotkeyActions.PauseOverlay: TogglePause(); break;
                case HotkeyActions.ToggleClickThrough: ToggleClickThrough(); break;
            }
        }

        public void ToggleOverlay() => SetOverlayVisible(!Settings.OverlayVisible);

        public void SetOverlayVisible(bool visible)
        {
            Settings.OverlayVisible = visible;
            if (visible)
            {
                _overlay.Show();
                _overlay.ApplySettings();
                OnTick();
            }
            else _overlay.Hide();
            UpdateTimer();
            SaveSettingsSoon();
            _tray?.Refresh();
            RaiseState();
        }

        public void NextMode()
        {
            var next = Settings.CurrentMode switch
            {
                DisplayMode.Minimal => DisplayMode.Karaoke,
                DisplayMode.Karaoke => DisplayMode.Normal,
                _ => DisplayMode.Minimal
            };
            SetMode(next);
        }

        public void SetMode(DisplayMode mode)
        {
            Settings.CurrentMode = mode;
            ApplyOverlaySettings();
            if (!Settings.OverlayVisible) SetOverlayVisible(true);
            FlashBadge("Modus: " + StyleHelpers.ModeName(mode));
            SaveSettingsSoon();
            _tray?.Refresh();
            RaiseState();
        }

        /// <summary>Wendet geänderte Design-Einstellungen sofort auf das Overlay an.</summary>
        public void ApplyOverlaySettings()
        {
            _overlay.ApplySettings();
            OnTick();
        }

        /// <summary>Nur Position/Größe übernehmen (billig, z. B. beim Tippen in die Positionsfelder).</summary>
        public void ApplyOverlayBounds() => _overlay.ApplyBounds();

        /// <summary>Setzt alle Einstellungen zurück (Client ID, Anmeldung und Importe bleiben).</summary>
        public void ResetAllSettings()
        {
            SettingsService.ResetToDefaults();
            Hotkeys.RegisterAll(Settings);
            IsPaused = false;
            Monitor.SetSuspended(false);
            _overlay.ApplySettings();
            SetOverlayVisible(true);
            _main?.Close();
            OpenSettings("general");
        }

        public void TogglePause()
        {
            IsPaused = !IsPaused;
            Monitor.SetSuspended(IsPaused);
            UpdateBadge();
            UpdateTimer();
            if (!IsPaused) OnTick();
            _tray?.Refresh();
            RaiseState();
        }

        public void ToggleClickThrough() => SetClickThrough(!Settings.ClickThrough);

        public void SetClickThrough(bool enabled)
        {
            Settings.ClickThrough = enabled;
            _overlay.ApplyClickThrough(enabled);
            if (enabled && Settings.OverlayVisible)
                FlashBadge("Durchklickbar – " + Settings.GetHotkey(HotkeyActions.ToggleClickThrough) + " zum Aufheben");
            else if (Settings.OverlayVisible) FlashBadge("Durchklicken aus");
            SaveSettingsSoon();
            _tray?.Refresh();
            RaiseState();
        }

        public void SetLockPosition(bool locked)
        {
            Settings.LockPosition = locked;
            _overlay.ApplyClickThrough(Settings.ClickThrough); // aktualisiert Mauszeiger
            SaveSettingsSoon();
            RaiseState();
        }

        public void AdjustOffset(int deltaMs)
        {
            var t = CurrentTrack;
            if (t == null) return;
            Lyrics.AdjustTrackOffset(t, deltaMs);
            FlashBadge("Sync: " + CurrentTrackOffsetText());
            OnTick();
            RaiseState();
        }

        public void ResetOffset()
        {
            var t = CurrentTrack;
            if (t == null) return;
            Lyrics.ResetTrackOffset(t);
            FlashBadge("Sync zurückgesetzt");
            OnTick();
            RaiseState();
        }

        public string CurrentTrackOffsetText()
        {
            int ms = Lyrics.GetTrackOffsetMs(CurrentTrack);
            return ms == 0 ? "keine Korrektur" : (ms > 0 ? "+" : "−") + (Math.Abs(ms) / 1000.0).ToString("0.0") + " s";
        }

        public void ImportLyricsInteractive()
        {
            var t = CurrentTrack;
            if (t == null)
            {
                MessageBox.Show("Es wird gerade kein Song abgespielt. Starte zuerst den Song, zu dem die Datei gehört.",
                    "Lyrics importieren", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = $"Songtext für „{t.Title}“ importieren",
                Filter = "Songtexte (*.lrc;*.txt)|*.lrc;*.txt|LRC-Dateien (*.lrc)|*.lrc|Textdateien (*.txt)|*.txt",
                CheckFileExists = true
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                var doc = Lyrics.Import(t, dlg.FileName);
                if (!t.SameTrackAs(CurrentTrack)) return;
                CurrentLyrics = doc;
                LyricsStatus = doc.IsSynced ? "Eigene LRC-Datei" : "Eigene Textdatei";
                _overlay.LyricsView.SetLyrics(doc);
                UpdateTimer();
                OnTick();
                RaiseState();
            }
            catch (InvalidLyricsFileException ex)
            {
                MessageBox.Show("Die Datei kann nicht verwendet werden:\n\n" + ex.Message, "Ungültige Lyrics-Datei",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                Log.Error("Import fehlgeschlagen.", ex);
                MessageBox.Show("Die Datei konnte nicht gelesen werden:\n\n" + ex.Message, "Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        public void RemoveCustomLyrics()
        {
            var t = CurrentTrack;
            if (t == null) return;
            Lyrics.RemoveCustom(t);
            ReloadLyrics(false);
        }

        public void ReRegisterHotkeys()
        {
            Hotkeys.RegisterAll(Settings);
            SaveSettingsSoon();
            RaiseState();
        }

        // ------------------------------------------------------------------ Spotify-Anmeldung

        public async Task LoginAsync()
        {
            if (LoginInProgress) return;
            LoginInProgress = true;
            RaiseState();
            _loginCts = new CancellationTokenSource();
            try
            {
                SettingsService.SaveNow();
                await Session.LoginAsync(_loginCts.Token);
                _tray?.ShowInfo("Spotify verbunden", "Die Verbindung zu deinem Spotify-Konto steht.");
                Monitor.Poke();
            }
            catch (SpotifyAuthException ex)
            {
                MessageBox.Show(ex.Message, "Spotify-Anmeldung", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (Http.IsNetworkError(ex))
            {
                MessageBox.Show("Spotify ist nicht erreichbar. Bitte Internetverbindung prüfen.\n\n" + ex.Message,
                    "Spotify-Anmeldung", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                Log.Error("Anmeldung fehlgeschlagen.", ex);
                MessageBox.Show("Die Anmeldung ist fehlgeschlagen:\n\n" + ex.Message, "Spotify-Anmeldung", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                LoginInProgress = false;
                RaiseState();
            }
        }

        public void CancelLogin() => _loginCts?.Cancel();

        public void Logout()
        {
            Session.Logout();
            Monitor.Poke();
            RaiseState();
        }

        // ------------------------------------------------------------------ Fenster

        public void OpenSettings() => OpenSettings(null);

        public void OpenSettings(string? page)
        {
            if (_main == null)
            {
                _main = new MainWindow(this);
                _main.Closed += (_, _) => _main = null;
            }
            if (page != null) _main.ShowPage(page);
            _main.Show();
            if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
            _main.Activate();
            _main.Topmost = true;  // sicher in den Vordergrund holen
            _main.Topmost = false;
            _main.Focus();
        }

        public void ShowFirstInstanceSignal() => OpenSettings();

        private void RaiseState()
        {
            try { StateChanged?.Invoke(); }
            catch (Exception ex) { Log.Error("Fehler beim Aktualisieren der Oberfläche.", ex); }
        }

        public void Exit()
        {
            if (IsExiting) return;
            IsExiting = true;
            Dispose();
            Application.Current.Shutdown();
        }

        public void Dispose()
        {
            try { _tick.Stop(); } catch { }
            try { Monitor.Dispose(); } catch { }
            try { Hotkeys.Dispose(); } catch { }
            try { _tray?.Dispose(); } catch { }
            try { SettingsService.Dispose(); } catch { }
            try { _main?.Close(); } catch { }
            try { _overlay.Close(); } catch { }
        }
    }
}
