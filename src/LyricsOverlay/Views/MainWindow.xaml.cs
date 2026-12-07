using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LyricsOverlay.Models;
using LyricsOverlay.Services;
using LyricsOverlay.Services.Spotify;

namespace LyricsOverlay.Views
{
    public partial class MainWindow : Window
    {
        private readonly AppController _app;
        private readonly bool _ready;
        private bool _loading;
        private DisplayMode _editMode;
        private readonly DispatcherTimer _uiTimer;
        private readonly DispatcherTimer _previewTimer;
        private int _previewIndex;
        private string? _dashCoverUrl;
        private readonly Dictionary<string, TextBox> _hotkeyBoxes = new();
        private readonly Dictionary<string, CheckBox> _hotkeyChecks = new();

        private AppSettings S => _app.Settings;

        public MainWindow(AppController app)
        {
            _app = app;
            InitializeComponent();

            var v = typeof(MainWindow).Assembly.GetName().Version;
            VersionText.Text = $"Version {v?.Major}.{v?.Minor}.{v?.Build}";
            AboutText.Text = $"Spotify Lyrics Overlay {v?.Major}.{v?.Minor}.{v?.Build}\n" +
                             "Songerkennung: Spotify Web API / Windows-Mediensteuerung · Lyrics: LRCLIB (lrclib.net)\n" +
                             "Daten: " + AppPaths.RoamingDir;

            // Design-Editor vorbereiten
            CbFont.ItemsSource = Fonts.SystemFontFamilies.Select(f => f.Source).Distinct().OrderBy(n => n).ToList();
            CbAlign.Items.Add(new ComboBoxItem { Content = "Links", Tag = OverlayTextAlignment.Left });
            CbAlign.Items.Add(new ComboBoxItem { Content = "Zentriert", Tag = OverlayTextAlignment.Center });
            CbAlign.Items.Add(new ComboBoxItem { Content = "Rechts", Tag = OverlayTextAlignment.Right });

            foreach (DisplayMode m in Enum.GetValues(typeof(DisplayMode)))
                S.GetStyle(m).PropertyChanged += OnStylePropertyChanged;

            BuildHotkeyRows();

            _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _uiTimer.Tick += (_, _) => UpdateProgress();
            _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1700) };
            _previewTimer.Tick += (_, _) => AdvancePreview();

            _app.StateChanged += RefreshState;
            SourceInitialized += (_, _) => EnableDarkTitleBar();
            Loaded += (_, _) => { LoadAllControls(); RefreshState(); _uiTimer.Start(); };
            Closed += (_, _) =>
            {
                _uiTimer.Stop();
                _previewTimer.Stop();
                _app.StateChanged -= RefreshState;
                foreach (DisplayMode m in Enum.GetValues(typeof(DisplayMode)))
                    S.GetStyle(m).PropertyChanged -= OnStylePropertyChanged;
                _app.Hotkeys.Suspended = false;
            };
            IsVisibleChanged += (_, _) => { if (IsVisible) _uiTimer.Start(); else _uiTimer.Stop(); };

            _editMode = S.CurrentMode;
            _ready = true;
        }

        // ================================================================== Navigation

        public void ShowPage(string page)
        {
            var nav = page switch
            {
                "spotify" => NavSpotify,
                "lyrics" => NavLyrics,
                "design" => NavDesign,
                "modes" => NavModes,
                "hotkeys" => NavHotkeys,
                "autostart" => NavAutostart,
                "general" => NavGeneral,
                _ => NavDashboard
            };
            nav.IsChecked = true;
            SwitchTo(page);
        }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (!_ready) return;
            if (sender is RadioButton rb && rb.Tag is string page) SwitchTo(page);
        }

        private void SwitchTo(string page)
        {
            if (!_ready) return;
            var pages = new Dictionary<string, FrameworkElement>
            {
                ["dashboard"] = PageDashboard, ["spotify"] = PageSpotify, ["lyrics"] = PageLyrics, ["design"] = PageDesign,
                ["modes"] = PageModes, ["hotkeys"] = PageHotkeys, ["autostart"] = PageAutostart, ["general"] = PageGeneral
            };
            foreach (var kv in pages) kv.Value.Visibility = kv.Key == page ? Visibility.Visible : Visibility.Collapsed;
            PageScroll.ScrollToTop();

            if (page == "design")
            {
                LoadDesignEditor();
                _previewTimer.Start();
            }
            else _previewTimer.Stop();
            if (page == "autostart") CkAutostart.IsChecked = AutostartService.IsEnabled();
        }

        // ================================================================== Laden der Steuerelemente

        private void LoadAllControls()
        {
            _loading = true;
            try
            {
                // Spotify
                TbClientId.Text = S.SpotifyClientId;
                TbPort.Text = S.RedirectPort.ToString();
                TbRedirect.Text = SpotifyAuth.RedirectUri(S.RedirectPort);
                CbSource.SelectedIndex = (int)S.SourceMode;
                SlPoll.Value = S.ApiPollSeconds;
                LbPoll.Text = S.ApiPollSeconds + " s";

                // Lyrics
                CkPreferSynced.IsChecked = S.PreferSynced;
                CkUseCache.IsChecked = S.UseCache;
                SlGlobalOffset.Value = S.GlobalOffsetMs;
                LbGlobalOffset.Text = FormatOffset(S.GlobalOffsetMs);

                // Modi
                LoadModeOptions();

                // Autostart
                CkAutostart.IsChecked = AutostartService.IsEnabled();
                CkStartMinimized.IsChecked = S.StartMinimized;

                // Allgemein
                LoadGeneral();
                LoadHotkeys();
            }
            finally
            {
                _loading = false;
            }
        }

        private void LoadModeOptions()
        {
            var min = S.GetStyle(DisplayMode.Minimal);
            var kar = S.GetStyle(DisplayMode.Karaoke);
            var nor = S.GetStyle(DisplayMode.Normal);
            RbMinimal.IsChecked = S.CurrentMode == DisplayMode.Minimal;
            RbKaraoke.IsChecked = S.CurrentMode == DisplayMode.Karaoke;
            RbNormal.IsChecked = S.CurrentMode == DisplayMode.Normal;
            CkMinTitle.IsChecked = min.ShowTitle;
            CkMinHighlight.IsChecked = min.HighlightCurrent;
            SlKaraokeLines.Value = kar.VisibleLines;
            LbKaraokeLines.Text = kar.VisibleLines.ToString();
            CkKarTitle.IsChecked = kar.ShowTitle;
            CkKarCover.IsChecked = kar.ShowCover;
            CkNorHighlight.IsChecked = nor.HighlightCurrent;
            CkNorTitle.IsChecked = nor.ShowTitle;
            CkNorCover.IsChecked = nor.ShowCover;
            ModesSubtitle.Text = $"Wechsle jederzeit über diese Kacheln, das Rechtsklick-Menü des Overlays oder mit {S.GetHotkey(HotkeyActions.NextMode)}. Der zuletzt verwendete Modus wird gespeichert.";
        }

        private void LoadGeneral()
        {
            CkOverlayVisible.IsChecked = S.OverlayVisible;
            CkClickThrough.IsChecked = S.ClickThrough;
            CkLock.IsChecked = S.LockPosition;
            CkBorder.IsChecked = S.ShowBorder;
            LbClickHint.Text = $"Zum Aufheben: {S.GetHotkey(HotkeyActions.ToggleClickThrough)} oder über das Symbol im Infobereich.";
        }

        // ================================================================== Zustand anzeigen

        private void RefreshState()
        {
            if (!IsLoaded) return;
            var track = _app.CurrentTrack;
            var snap = _app.Monitor.Current;

            // Dashboard: Song
            DashTitle.Text = track?.Title ?? "—";
            DashArtist.Text = track?.Artist ?? "";
            DashAlbum.Text = track?.Album ?? "";
            DashPlayState.Text = track == null ? "NICHTS SPIELT" : (snap.IsPlaying ? "LÄUFT GERADE" : "PAUSIERT");
            DashPlayState.Foreground = track != null && snap.IsPlaying ? (Brush)FindResource("Accent") : (Brush)FindResource("TextMuted");
            var url = track?.CoverUrl;
            if (url != _dashCoverUrl)
            {
                _dashCoverUrl = url;
                DashCover.Source = null;
                if (!string.IsNullOrEmpty(url))
                {
                    try
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.UriSource = new Uri(url);
                        bmp.DecodePixelWidth = 240;
                        bmp.EndInit();
                        DashCover.Source = bmp;
                    }
                    catch { }
                }
            }
            UpdateProgress();

            // Dashboard: Status
            var (connText, connColor) = ConnectionText();
            DashConn.Text = connText;
            DashConnDot.Fill = new SolidColorBrush(connColor);
            DashMode.Text = StyleHelpers.ModeName(S.CurrentMode);
            DashOverlay.Text = !S.OverlayVisible ? "Ausgeblendet" : _app.IsPaused ? "Pausiert" : S.ClickThrough ? "Sichtbar · durchklickbar" : "Sichtbar";
            DashLyrics.Text = string.IsNullOrEmpty(_app.LyricsStatus) ? "—" : _app.LyricsStatus;
            DashStatus.Text = _app.Monitor.StatusText + SourceSuffix();
            BtnDashToggle.Content = S.OverlayVisible ? "Overlay ausblenden" : "Overlay einblenden";
            BtnDashPause.Content = _app.IsPaused ? "Overlay fortsetzen" : "Overlay pausieren";
            BtnDashClick.Content = S.ClickThrough ? "Durchklicken aus" : "Durchklicken ein";

            // Spotify-Seite
            SpStatus.Text = connText;
            SpDot.Fill = new SolidColorBrush(connColor);
            SpDetail.Text = _app.Monitor.ApiState == ConnectionState.Error ? _app.Monitor.StatusText
                : _app.Session.IsLoggedIn ? "Angemeldet. Die Verbindung wird bei jedem Start automatisch wiederhergestellt."
                : _app.Session.HasClientId ? "Klicke auf „Mit Spotify verbinden“. Es öffnet sich dein Browser zur Anmeldung."
                : "Bitte zuerst die Client ID aus dem Spotify-Dashboard eintragen (Anleitung unten).";
            BtnLogin.IsEnabled = _app.Session.HasClientId && !_app.LoginInProgress;
            BtnLogin.Content = _app.LoginInProgress ? "Warte auf Browser …" : (_app.Session.IsLoggedIn ? "Neu verbinden" : "Mit Spotify verbinden");
            BtnCancelLogin.Visibility = _app.LoginInProgress ? Visibility.Visible : Visibility.Collapsed;
            BtnLogout.IsEnabled = _app.Session.IsLoggedIn;

            // Lyrics-Seite
            LyCurrent.Text = track != null ? $"{track.Artist} – {track.Title}" : "Es wird gerade nichts abgespielt.";
            LyStatus.Text = _app.LyricsStatus;
            BtnRemoveCustom.IsEnabled = track != null && _app.Lyrics.HasCustom(track);
            LbTrackOffset.Text = track != null ? "Aktuell: " + _app.CurrentTrackOffsetText() : "";

            // Modus-Kacheln & Allgemein synchron halten (z. B. nach Tastenkürzel)
            _loading = true;
            try
            {
                RbMinimal.IsChecked = S.CurrentMode == DisplayMode.Minimal;
                RbKaraoke.IsChecked = S.CurrentMode == DisplayMode.Karaoke;
                RbNormal.IsChecked = S.CurrentMode == DisplayMode.Normal;
                LoadGeneral();
            }
            finally { _loading = false; }

            LbHotkeyStatus.Text = _app.Hotkeys.FailedActions.Count == 0 ? ""
                : "Nicht verfügbar (von einem anderen Programm belegt): " + string.Join(", ", _app.Hotkeys.FailedActions.Select(HotkeyActions.DisplayName));
        }

        private string SourceSuffix() => _app.Monitor.Current.Source switch
        {
            PlaybackSourceKind.SpotifyWebApi => " · Quelle: Spotify Web API",
            PlaybackSourceKind.WindowsMedia => " · Quelle: Windows-Mediensteuerung",
            _ => ""
        };

        private (string, Color) ConnectionText()
        {
            var green = Color.FromRgb(0x1E, 0xD7, 0x60);
            var gray = Color.FromRgb(0x7A, 0x7A, 0x7A);
            var orange = Color.FromRgb(0xFF, 0xB5, 0x47);
            var red = Color.FromRgb(0xF1, 0x5E, 0x6C);
            if (S.SourceMode == PlaybackSourceMode.WindowsMediaOnly)
                return (_app.Monitor.SpotifyRunning ? "Windows-Medien (ohne Web API)" : "Spotify nicht geöffnet", _app.Monitor.SpotifyRunning ? green : orange);
            return _app.Monitor.ApiState switch
            {
                ConnectionState.Connected => ("Verbunden", green),
                ConnectionState.Connecting => ("Verbinde …", orange),
                ConnectionState.NotConfigured => ("Nicht eingerichtet", gray),
                ConnectionState.NotLoggedIn => ("Nicht angemeldet", gray),
                ConnectionState.Offline => ("Offline – verbinde neu …", orange),
                ConnectionState.RateLimited => ("Kurz gebremst (Rate-Limit)", orange),
                _ => ("Fehler", red)
            };
        }

        private void UpdateProgress()
        {
            if (!IsLoaded) return;
            var track = _app.CurrentTrack;
            if (track == null || track.DurationMs <= 0)
            {
                DashProgress.Width = 0;
                DashTime.Text = "";
                return;
            }
            long pos = _app.Monitor.PositionMs;
            double frac = Math.Clamp((double)pos / track.DurationMs, 0, 1);
            if (DashProgress.Parent is Grid g && g.ActualWidth > 0) DashProgress.Width = g.ActualWidth * frac;
            DashTime.Text = $"{Fmt(pos)} / {Fmt(track.DurationMs)}";
        }

        private static string Fmt(long ms) => TimeSpan.FromMilliseconds(ms).ToString(ms >= 3_600_000 ? @"h\:mm\:ss" : @"m\:ss");

        private static string FormatOffset(int ms) => ms == 0 ? "0,0 s" : (ms > 0 ? "+" : "−") + (Math.Abs(ms) / 1000.0).ToString("0.00") + " s";

        // ================================================================== Dashboard

        private void BtnDashToggle_Click(object sender, RoutedEventArgs e) => _app.ToggleOverlay();
        private void BtnDashMode_Click(object sender, RoutedEventArgs e) => _app.NextMode();
        private void BtnDashPause_Click(object sender, RoutedEventArgs e) => _app.TogglePause();
        private void BtnDashClick_Click(object sender, RoutedEventArgs e) => _app.ToggleClickThrough();
        private void BtnImport_Click(object sender, RoutedEventArgs e) => _app.ImportLyricsInteractive();

        // ================================================================== Spotify

        private async void BtnLogin_Click(object sender, RoutedEventArgs e)
        {
            S.SpotifyClientId = TbClientId.Text.Trim();
            await _app.LoginAsync();
        }

        private void BtnCancelLogin_Click(object sender, RoutedEventArgs e) => _app.CancelLogin();

        private void BtnLogout_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Von Spotify abmelden? Die gespeicherte Anmeldung wird gelöscht.", "Abmelden",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                _app.Logout();
        }

        private void BtnOpenDashboard_Click(object sender, RoutedEventArgs e) => OpenUrl("https://developer.spotify.com/dashboard");

        private void TbClientId_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_ready || _loading) return;
            var id = TbClientId.Text.Trim();
            if (id == S.SpotifyClientId) return;
            S.SpotifyClientId = id;
            _app.SaveSettingsSoon();
            _app.Monitor.Poke();
            RefreshState();
        }

        private void BtnCopyRedirect_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(TbRedirect.Text); } catch { }
        }

        private void TbPort_LostFocus(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(TbPort.Text.Trim(), out int port) && port >= 1024 && port <= 65535)
            {
                S.RedirectPort = port;
                _app.SaveSettingsSoon();
            }
            TbPort.Text = S.RedirectPort.ToString();
            TbRedirect.Text = SpotifyAuth.RedirectUri(S.RedirectPort);
        }

        private void CbSource_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_ready || _loading || CbSource.SelectedIndex < 0) return;
            S.SourceMode = (PlaybackSourceMode)CbSource.SelectedIndex;
            _app.SaveSettingsSoon();
            _app.Monitor.Poke();
        }

        private void SlPoll_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_ready || _loading) return;
            S.ApiPollSeconds = (int)Math.Round(SlPoll.Value);
            LbPoll.Text = S.ApiPollSeconds + " s";
            _app.SaveSettingsSoon();
        }

        // ================================================================== Lyrics

        private void BtnRemoveCustom_Click(object sender, RoutedEventArgs e) => _app.RemoveCustomLyrics();
        private void BtnReload_Click(object sender, RoutedEventArgs e) => _app.ReloadLyrics(true);

        private void SlGlobalOffset_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_ready || _loading) return;
            S.GlobalOffsetMs = (int)Math.Round(SlGlobalOffset.Value);
            LbGlobalOffset.Text = FormatOffset(S.GlobalOffsetMs);
            _app.SaveSettingsSoon();
        }

        private void BtnOffset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && int.TryParse(b.Tag?.ToString(), out int delta)) _app.AdjustOffset(delta);
        }

        private void BtnOffsetReset_Click(object sender, RoutedEventArgs e) => _app.ResetOffset();

        private void LyricsOption_Click(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            bool preferChanged = S.PreferSynced != (CkPreferSynced.IsChecked == true);
            S.PreferSynced = CkPreferSynced.IsChecked == true;
            S.UseCache = CkUseCache.IsChecked == true;
            _app.SaveSettingsSoon();
            if (preferChanged) _app.ReloadLyrics(false);
        }

        private void BtnClearCache_Click(object sender, RoutedEventArgs e)
        {
            int n = _app.Lyrics.ClearCache();
            LbCache.Text = $"{n} Einträge gelöscht.";
        }

        // ================================================================== Design-Editor

        private void LoadDesignEditor()
        {
            _loading = true;
            try { CbEditMode.SelectedIndex = (int)_editMode; }
            finally { _loading = false; }
            BindEditor();
        }

        private void BindEditor()
        {
            var style = S.GetStyle(_editMode);
            DesignEditor.DataContext = style;
            BtnActivateEditMode.IsEnabled = S.CurrentMode != _editMode;
            BtnActivateEditMode.Content = S.CurrentMode == _editMode ? "Aktiver Modus" : "Diesen Modus aktivieren";
            _previewIndex = 0;
            PreviewPresenter.ApplyStyle(style, _editMode);
            PreviewPresenter.SetLyrics(SampleLyrics);
            PreviewPresenter.SetCurrentIndex(0, false);
            ApplyPreviewFrame();
        }

        private void CbEditMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_ready || _loading || CbEditMode.SelectedIndex < 0) return;
            _editMode = (DisplayMode)CbEditMode.SelectedIndex;
            BindEditor();
        }

        private void BtnActivateEditMode_Click(object sender, RoutedEventArgs e)
        {
            _app.SetMode(_editMode);
            BindEditor();
        }

        private void BtnResetStyle_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show($"Design des Modus „{StyleHelpers.ModeName(_editMode)}“ auf Standard zurücksetzen?", "Zurücksetzen",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            var target = S.GetStyle(_editMode);
            var def = ModeStyle.CreateDefault(_editMode);
            foreach (var p in typeof(ModeStyle).GetProperties())
                if (p.CanRead && p.CanWrite) p.SetValue(target, p.GetValue(def));
            LoadModeOptions();
        }

        private void Swatch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button b || b.Tag is not string prop) return;
            var style = S.GetStyle(_editMode);
            var pi = typeof(ModeStyle).GetProperty(prop);
            if (pi == null) return;
            var current = StyleHelpers.ParseColor(pi.GetValue(style) as string, Colors.White);
            using var dlg = new System.Windows.Forms.ColorDialog
            {
                FullOpen = true,
                AnyColor = true,
                Color = System.Drawing.Color.FromArgb(current.R, current.G, current.B)
            };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                pi.SetValue(style, StyleHelpers.ToHex(Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B)));
        }

        private void BtnCenter_Click(object sender, RoutedEventArgs e)
        {
            var style = S.GetStyle(_editMode);
            var wa = SystemParameters.WorkArea;
            style.Left = Math.Round(wa.Left + (wa.Width - style.Width) / 2);
            style.Top = Math.Round(wa.Top + (wa.Height - style.Height) / 2);
        }

        private void OnStylePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is not ModeStyle style) return;
            bool isBounds = e.PropertyName is nameof(ModeStyle.Left) or nameof(ModeStyle.Top) or nameof(ModeStyle.Width) or nameof(ModeStyle.Height);

            if (ReferenceEquals(style, S.CurrentStyle))
            {
                if (isBounds) _app.ApplyOverlayBounds();
                else _app.ApplyOverlaySettings();
            }
            if (ReferenceEquals(style, S.GetStyle(_editMode)) && !isBounds && PageDesign.Visibility == Visibility.Visible)
            {
                PreviewPresenter.ApplyStyle(style, _editMode);
                ApplyPreviewFrame();
            }
            _app.SaveSettingsSoon();
        }

        private void ApplyPreviewFrame()
        {
            var style = S.GetStyle(_editMode);
            PreviewFrame.Background = StyleHelpers.Brush(style.BackgroundColor, Colors.Black, style.BackgroundOpacity);
            PreviewFrame.CornerRadius = new CornerRadius(style.CornerRadius);
            PreviewFrame.Effect = style.WindowShadow && style.BackgroundOpacity > 0.02
                ? new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.55 } : null;
            PreviewFrame.Height = _editMode switch
            {
                DisplayMode.Minimal => Math.Max(50, style.FontSize * style.LineSpacing * 2 + 20),
                DisplayMode.Karaoke => 280,
                _ => 330
            };
            PreviewContent.Margin = _editMode == DisplayMode.Minimal ? new Thickness(8, 4, 8, 4) : new Thickness(16, 10, 16, 10);
            bool header = style.ShowTitle || style.ShowCover;
            PreviewHeader.Visibility = header ? Visibility.Visible : Visibility.Collapsed;
            PreviewCover.Visibility = style.ShowCover ? Visibility.Visible : Visibility.Collapsed;
            PreviewTitle.Visibility = PreviewArtist.Visibility = style.ShowTitle ? Visibility.Visible : Visibility.Collapsed;
            PreviewTitle.FontFamily = PreviewArtist.FontFamily = StyleHelpers.ParseFont(style.FontFamily);
            PreviewTitle.Foreground = StyleHelpers.Brush(style.TextColor, Colors.White);
            PreviewArtist.Foreground = StyleHelpers.Brush(style.PastColor, Colors.Gray);
            PreviewTitle.FontSize = Math.Max(11, style.FontSize * 0.55);
            PreviewArtist.FontSize = Math.Max(10, style.FontSize * 0.45);
        }

        private void AdvancePreview()
        {
            if (!IsVisible || PageDesign.Visibility != Visibility.Visible) return;
            _previewIndex = (_previewIndex + 1) % SampleLyrics.Lines.Count;
            PreviewPresenter.SetCurrentIndex(_previewIndex);
        }

        /// <summary>Eigener Beispieltext für die Vorschau.</summary>
        private static readonly LyricsDocument SampleLyrics = new()
        {
            Kind = LyricsKind.Synced,
            Origin = LyricsOrigin.None,
            Lines = new[]
            {
                new LyricLine(0, "Die Straßen glänzen nach dem Regen"),
                new LyricLine(1000, "und irgendwo spielt unser Lied"),
                new LyricLine(2000, "Ich zähl die Lichter auf dem Weg"),
                new LyricLine(3000, "bis die Nacht den Morgen sieht"),
                new LyricLine(4000, "♪"),
                new LyricLine(5000, "Wir singen leise, dann laut"),
                new LyricLine(6000, "jede Zeile kennt den Takt"),
                new LyricLine(7000, "Ein Refrain, der uns vertraut"),
                new LyricLine(8000, "hält die Stadt im Arm gepackt"),
            }
        };

        // ================================================================== Anzeige-Modi

        private void ModeTile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && Enum.TryParse<DisplayMode>(rb.Tag?.ToString(), out var m)) _app.SetMode(m);
        }

        private void ModeOption_Click(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            var min = S.GetStyle(DisplayMode.Minimal);
            var kar = S.GetStyle(DisplayMode.Karaoke);
            var nor = S.GetStyle(DisplayMode.Normal);
            min.ShowTitle = CkMinTitle.IsChecked == true;
            min.HighlightCurrent = CkMinHighlight.IsChecked == true;
            kar.ShowTitle = CkKarTitle.IsChecked == true;
            kar.ShowCover = CkKarCover.IsChecked == true;
            nor.HighlightCurrent = CkNorHighlight.IsChecked == true;
            nor.ShowTitle = CkNorTitle.IsChecked == true;
            nor.ShowCover = CkNorCover.IsChecked == true;
        }

        private void SlKaraokeLines_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_ready || _loading) return;
            int n = (int)Math.Round(SlKaraokeLines.Value);
            S.GetStyle(DisplayMode.Karaoke).VisibleLines = n;
            LbKaraokeLines.Text = n.ToString();
        }

        // ================================================================== Tastenkombinationen

        private void BuildHotkeyRows()
        {
            HotkeyRows.Children.Clear();
            foreach (var action in HotkeyActions.All)
            {
                var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var label = new TextBlock { Text = HotkeyActions.DisplayName(action), Style = (Style)FindResource("Label") };
                var box = new TextBox { IsReadOnly = true, Tag = action, Cursor = Cursors.Hand, IsReadOnlyCaretVisible = false };
                box.PreviewKeyDown += HotkeyBox_PreviewKeyDown;
                box.GotKeyboardFocus += (_, _) =>
                {
                    _app.Hotkeys.UnregisterAll(); // damit die Tasten hier ankommen
                    _app.Hotkeys.Suspended = true;
                    box.Text = "Tastenkombination drücken …";
                };
                box.LostKeyboardFocus += (_, _) =>
                {
                    _app.Hotkeys.Suspended = false;
                    _app.ReRegisterHotkeys();
                    LoadHotkeys();
                };
                var check = new CheckBox { Content = "aktiv", Margin = new Thickness(14, 0, 0, 0), Tag = action, VerticalAlignment = VerticalAlignment.Center };
                check.Click += (_, _) =>
                {
                    S.GetHotkey(action).Enabled = check.IsChecked == true;
                    _app.ReRegisterHotkeys();
                    LoadHotkeys();
                };
                var reset = new Button { Content = "Standard", Margin = new Thickness(14, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
                reset.Click += (_, _) =>
                {
                    S.Hotkeys[action] = HotkeyActions.Default(action);
                    _app.ReRegisterHotkeys();
                    LoadHotkeys();
                };

                Grid.SetColumn(box, 1);
                Grid.SetColumn(check, 2);
                Grid.SetColumn(reset, 3);
                grid.Children.Add(label);
                grid.Children.Add(box);
                grid.Children.Add(check);
                grid.Children.Add(reset);
                HotkeyRows.Children.Add(grid);
                _hotkeyBoxes[action] = box;
                _hotkeyChecks[action] = check;
            }
        }

        private void LoadHotkeys()
        {
            foreach (var action in HotkeyActions.All)
            {
                var hk = S.GetHotkey(action);
                if (_hotkeyBoxes.TryGetValue(action, out var box) && !box.IsKeyboardFocused) box.Text = hk.ToString();
                if (_hotkeyChecks.TryGetValue(action, out var ck)) ck.IsChecked = hk.Enabled;
            }
        }

        private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            if (sender is not TextBox box || box.Tag is not string action) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.ImeProcessed) key = e.ImeProcessedKey;

            if (key == Key.Escape) { Keyboard.ClearFocus(); FocusManager.SetFocusedElement(this, this); return; }
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
                return; // auf eigentliche Taste warten

            uint mods = 0;
            var km = Keyboard.Modifiers;
            if (km.HasFlag(ModifierKeys.Control)) mods |= HotkeySetting.MOD_CONTROL;
            if (km.HasFlag(ModifierKeys.Alt)) mods |= HotkeySetting.MOD_ALT;
            if (km.HasFlag(ModifierKeys.Shift)) mods |= HotkeySetting.MOD_SHIFT;
            if (km.HasFlag(ModifierKeys.Windows) || Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) mods |= HotkeySetting.MOD_WIN;

            if ((mods & (HotkeySetting.MOD_CONTROL | HotkeySetting.MOD_ALT | HotkeySetting.MOD_WIN)) == 0)
            {
                box.Text = "Bitte mit Strg, Alt oder Win kombinieren …";
                return;
            }
            if (!HotkeyService.TryGetVirtualKey(key.ToString(), out _))
            {
                box.Text = "Diese Taste wird nicht unterstützt …";
                return;
            }

            var candidate = new HotkeySetting(mods, key.ToString());
            var clash = HotkeyActions.All.FirstOrDefault(a => a != action && S.GetHotkey(a).Enabled
                                                              && S.GetHotkey(a).Modifiers == mods && S.GetHotkey(a).Key == candidate.Key);
            if (clash != null)
            {
                box.Text = $"Schon vergeben: {HotkeyActions.DisplayName(clash)}";
                return;
            }

            S.Hotkeys[action] = candidate;
            box.Text = candidate.ToString();
            _app.SaveSettingsSoon();
            Keyboard.ClearFocus(); // löst LostKeyboardFocus → Registrierung aus
            FocusManager.SetFocusedElement(this, this);
        }

        private void BtnHotkeysReset_Click(object sender, RoutedEventArgs e)
        {
            foreach (var a in HotkeyActions.All) S.Hotkeys[a] = HotkeyActions.Default(a);
            _app.ReRegisterHotkeys();
            LoadHotkeys();
            LoadModeOptions();
        }

        // ================================================================== Autostart

        private void CkAutostart_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                AutostartService.SetEnabled(CkAutostart.IsChecked == true);
            }
            catch (Exception ex)
            {
                Log.Error("Autostart konnte nicht geändert werden.", ex);
                MessageBox.Show("Der Autostart konnte nicht geändert werden:\n\n" + ex.Message, "Autostart", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            CkAutostart.IsChecked = AutostartService.IsEnabled();
        }

        private void CkStartMinimized_Click(object sender, RoutedEventArgs e)
        {
            S.StartMinimized = CkStartMinimized.IsChecked == true;
            _app.SaveSettingsSoon();
        }

        // ================================================================== Allgemein

        private void GeneralOption_Click(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            if (ReferenceEquals(sender, CkOverlayVisible)) _app.SetOverlayVisible(CkOverlayVisible.IsChecked == true);
            else if (ReferenceEquals(sender, CkClickThrough)) _app.SetClickThrough(CkClickThrough.IsChecked == true);
            else if (ReferenceEquals(sender, CkLock)) _app.SetLockPosition(CkLock.IsChecked == true);
            else if (ReferenceEquals(sender, CkBorder))
            {
                S.ShowBorder = CkBorder.IsChecked == true;
                _app.ApplyOverlaySettings();
                _app.SaveSettingsSoon();
            }
        }

        private void BtnOpenData_Click(object sender, RoutedEventArgs e) => OpenUrl(AppPaths.RoamingDir);
        private void BtnOpenLog_Click(object sender, RoutedEventArgs e) => OpenUrl(System.IO.File.Exists(Log.FilePath) ? Log.FilePath : AppPaths.LogDir);

        private void BtnResetAll_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Wirklich alle Einstellungen (Design, Modi, Tastenkombinationen, Sync-Korrekturen) zurücksetzen?",
                    "Alles zurücksetzen", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            _app.ResetAllSettings();
        }

        private void BtnExit_Click(object sender, RoutedEventArgs e) => _app.Exit();

        // ================================================================== Hilfen

        private static void OpenUrl(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Warn("Konnte nicht geöffnet werden: " + target, ex); }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        private void EnableDarkTitleBar()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int on = 1;
                if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0) // DWMWA_USE_IMMERSIVE_DARK_MODE
                    DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));       // ältere Windows-10-Versionen
                int corner = 2; // DWMWCP_ROUND (Windows 11)
                DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
            }
            catch { }
        }
    }
}
