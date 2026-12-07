using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace LyricsOverlay.Models
{
    public enum DisplayMode
    {
        Minimal,
        Karaoke,
        Normal
    }

    public enum PlaybackSourceMode
    {
        /// <summary>Spotify Web API bevorzugt, Windows-Mediensteuerung als Ersatz.</summary>
        Auto,
        WebApiOnly,
        WindowsMediaOnly
    }

    public enum OverlayTextAlignment
    {
        Left,
        Center,
        Right
    }

    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(name);
            return true;
        }

        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>Design-Einstellungen eines Anzeige-Modus (jeder Modus hat eigene).</summary>
    public sealed class ModeStyle : ObservableObject
    {
        private string _fontFamily = "Segoe UI";
        private double _fontSize = 24;
        private string _fontWeight = "SemiBold";
        private string _textColor = "#FFFFFF";
        private string _highlightColor = "#1ED760";
        private string _pastColor = "#8A8A8A";
        private string _backgroundColor = "#121212";
        private double _backgroundOpacity = 0.6;
        private double _lineSpacing = 1.25;
        private OverlayTextAlignment _alignment = OverlayTextAlignment.Center;
        private double _cornerRadius = 14;
        private bool _textShadow = true;
        private bool _windowShadow = false;
        private bool _animations = true;
        private int _animationMs = 280;
        private int _visibleLines = 5;
        private bool _highlightCurrent = true;
        private bool _showTitle = true;
        private bool _showCover = false;
        private double _left = double.NaN;
        private double _top = double.NaN;
        private double _width = 640;
        private double _height = 260;

        public string FontFamily { get => _fontFamily; set => SetField(ref _fontFamily, value); }
        public double FontSize { get => _fontSize; set => SetField(ref _fontSize, Math.Clamp(value, 8, 120)); }
        /// <summary>Thin, Light, Normal, Medium, SemiBold, Bold, ExtraBold, Black</summary>
        public string FontWeight { get => _fontWeight; set => SetField(ref _fontWeight, value); }
        public string TextColor { get => _textColor; set => SetField(ref _textColor, value); }
        public string HighlightColor { get => _highlightColor; set => SetField(ref _highlightColor, value); }
        public string PastColor { get => _pastColor; set => SetField(ref _pastColor, value); }
        public string BackgroundColor { get => _backgroundColor; set => SetField(ref _backgroundColor, value); }
        /// <summary>0 = vollständig transparent, 1 = deckend.</summary>
        public double BackgroundOpacity { get => _backgroundOpacity; set => SetField(ref _backgroundOpacity, Math.Clamp(value, 0, 1)); }
        /// <summary>Zeilenhöhe als Vielfaches der Schriftgröße.</summary>
        public double LineSpacing { get => _lineSpacing; set => SetField(ref _lineSpacing, Math.Clamp(value, 0.8, 3)); }
        public OverlayTextAlignment Alignment { get => _alignment; set => SetField(ref _alignment, value); }
        public double CornerRadius { get => _cornerRadius; set => SetField(ref _cornerRadius, Math.Clamp(value, 0, 60)); }
        public bool TextShadow { get => _textShadow; set => SetField(ref _textShadow, value); }
        public bool WindowShadow { get => _windowShadow; set => SetField(ref _windowShadow, value); }
        public bool Animations { get => _animations; set => SetField(ref _animations, value); }
        public int AnimationMs { get => _animationMs; set => SetField(ref _animationMs, Math.Clamp(value, 50, 1500)); }
        /// <summary>Anzahl sichtbarer Zeilen (Karaoke / Normal).</summary>
        public int VisibleLines { get => _visibleLines; set => SetField(ref _visibleLines, Math.Clamp(value, 1, 25)); }
        public bool HighlightCurrent { get => _highlightCurrent; set => SetField(ref _highlightCurrent, value); }
        public bool ShowTitle { get => _showTitle; set => SetField(ref _showTitle, value); }
        public bool ShowCover { get => _showCover; set => SetField(ref _showCover, value); }
        public double Left { get => _left; set => SetField(ref _left, value); }
        public double Top { get => _top; set => SetField(ref _top, value); }
        public double Width { get => _width; set => SetField(ref _width, Math.Clamp(value, 120, 4000)); }
        public double Height { get => _height; set => SetField(ref _height, Math.Clamp(value, 30, 3000)); }

        public static ModeStyle CreateDefault(DisplayMode mode) => mode switch
        {
            DisplayMode.Minimal => new ModeStyle
            {
                FontSize = 22,
                BackgroundOpacity = 0.0,
                CornerRadius = 10,
                TextShadow = true,
                ShowTitle = false,
                ShowCover = false,
                VisibleLines = 1,
                Width = 720,
                Height = 60,
            },
            DisplayMode.Karaoke => new ModeStyle
            {
                FontSize = 26,
                FontWeight = "Bold",
                BackgroundOpacity = 0.55,
                VisibleLines = 5,
                ShowTitle = true,
                ShowCover = true,
                Width = 680,
                Height = 300,
            },
            _ => new ModeStyle
            {
                FontSize = 18,
                FontWeight = "Normal",
                PastColor = "#B3B3B3",
                BackgroundOpacity = 0.7,
                VisibleLines = 9,
                LineSpacing = 1.4,
                Alignment = OverlayTextAlignment.Left,
                HighlightCurrent = true,
                ShowTitle = true,
                ShowCover = false,
                Width = 460,
                Height = 420,
            }
        };

        public ModeStyle Clone()
        {
            var c = (ModeStyle)MemberwiseClone();
            return c;
        }
    }

    public sealed class HotkeySetting
    {
        /// <summary>Win32-Modifier: Alt=1, Strg=2, Umschalt=4, Win=8</summary>
        public uint Modifiers { get; set; }
        /// <summary>Name aus System.Windows.Input.Key, z. B. "L".</summary>
        public string Key { get; set; } = "";
        public bool Enabled { get; set; } = true;

        public HotkeySetting() { }
        public HotkeySetting(uint modifiers, string key) { Modifiers = modifiers; Key = key; }

        public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8;

        public override string ToString()
        {
            if (!Enabled || string.IsNullOrEmpty(Key)) return "(deaktiviert)";
            var parts = new List<string>();
            if ((Modifiers & MOD_CONTROL) != 0) parts.Add("Strg");
            if ((Modifiers & MOD_ALT) != 0) parts.Add("Alt");
            if ((Modifiers & MOD_SHIFT) != 0) parts.Add("Umschalt");
            if ((Modifiers & MOD_WIN) != 0) parts.Add("Win");
            parts.Add(Key);
            return string.Join(" + ", parts);
        }
    }

    public static class HotkeyActions
    {
        public const string ToggleOverlay = "ToggleOverlay";
        public const string NextMode = "NextMode";
        public const string OpenSettings = "OpenSettings";
        public const string PauseOverlay = "PauseOverlay";
        public const string ToggleClickThrough = "ToggleClickThrough";

        public static readonly string[] All = { ToggleOverlay, NextMode, OpenSettings, PauseOverlay, ToggleClickThrough };

        public static string DisplayName(string action) => action switch
        {
            ToggleOverlay => "Overlay ein-/ausblenden",
            NextMode => "Anzeige-Modus wechseln",
            OpenSettings => "Einstellungen öffnen",
            PauseOverlay => "Overlay pausieren / fortsetzen",
            ToggleClickThrough => "Durchklicken ein/aus",
            _ => action
        };

        public static HotkeySetting Default(string action) => action switch
        {
            ToggleOverlay => new HotkeySetting(HotkeySetting.MOD_CONTROL | HotkeySetting.MOD_ALT, "L"),
            NextMode => new HotkeySetting(HotkeySetting.MOD_CONTROL | HotkeySetting.MOD_ALT, "M"),
            OpenSettings => new HotkeySetting(HotkeySetting.MOD_CONTROL | HotkeySetting.MOD_ALT, "S"),
            PauseOverlay => new HotkeySetting(HotkeySetting.MOD_CONTROL | HotkeySetting.MOD_ALT, "H"),
            ToggleClickThrough => new HotkeySetting(HotkeySetting.MOD_CONTROL | HotkeySetting.MOD_ALT, "D"),
            _ => new HotkeySetting()
        };
    }

    public sealed class AppSettings
    {
        public int SettingsVersion { get; set; } = 1;

        // Spotify
        public string SpotifyClientId { get; set; } = "";
        public int RedirectPort { get; set; } = 5543;
        public PlaybackSourceMode SourceMode { get; set; } = PlaybackSourceMode.Auto;
        /// <summary>Abfrage-Intervall der Web API während der Wiedergabe (Sekunden).</summary>
        public int ApiPollSeconds { get; set; } = 3;

        // Anzeige
        public DisplayMode CurrentMode { get; set; } = DisplayMode.Karaoke;
        public Dictionary<string, ModeStyle> Modes { get; set; } = new();
        public bool OverlayVisible { get; set; } = true;
        public bool ClickThrough { get; set; } = false;
        public bool ShowBorder { get; set; } = false;
        public bool LockPosition { get; set; } = false;

        // Tastenkombinationen
        public Dictionary<string, HotkeySetting> Hotkeys { get; set; } = new();

        // Autostart / Allgemein
        public bool StartMinimized { get; set; } = true;
        public bool FirstRunDone { get; set; } = false;

        // Lyrics
        public bool PreferSynced { get; set; } = true;
        public bool UseCache { get; set; } = true;
        public int GlobalOffsetMs { get; set; } = 0;
        public Dictionary<string, int> TrackOffsets { get; set; } = new();

        [JsonIgnore]
        public ModeStyle CurrentStyle => GetStyle(CurrentMode);

        public ModeStyle GetStyle(DisplayMode mode)
        {
            var key = mode.ToString();
            if (!Modes.TryGetValue(key, out var s) || s == null)
            {
                s = ModeStyle.CreateDefault(mode);
                Modes[key] = s;
            }
            return s;
        }

        public HotkeySetting GetHotkey(string action)
        {
            if (!Hotkeys.TryGetValue(action, out var h) || h == null)
            {
                h = HotkeyActions.Default(action);
                Hotkeys[action] = h;
            }
            return h;
        }

        /// <summary>Ergänzt fehlende Einträge (z. B. nach Update oder beschädigter Datei).</summary>
        public void Normalize()
        {
            Modes ??= new();
            Hotkeys ??= new();
            TrackOffsets ??= new();
            SpotifyClientId ??= "";
            foreach (DisplayMode m in Enum.GetValues(typeof(DisplayMode))) GetStyle(m);
            foreach (var a in HotkeyActions.All) GetHotkey(a);
            if (RedirectPort < 1024 || RedirectPort > 65535) RedirectPort = 5543;
            GlobalOffsetMs = Math.Clamp(GlobalOffsetMs, -30000, 30000);
            ApiPollSeconds = Math.Clamp(ApiPollSeconds, 1, 30);
        }
    }
}
