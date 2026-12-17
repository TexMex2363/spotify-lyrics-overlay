using System;
using System.ComponentModel;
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

namespace LyricsOverlay.Views
{
    public partial class OverlayWindow : Window
    {
        private readonly AppController _app;
        private IntPtr _hwnd;
        private bool _applying;
        private string? _coverUrl;
        private readonly DispatcherTimer _topmostTimer;

        public LyricsPresenter LyricsView => Presenter;

        public OverlayWindow(AppController app)
        {
            _app = app;
            InitializeComponent();

            SourceInitialized += OnSourceInitialized;
            LocationChanged += (_, _) => StoreBounds();
            SizeChanged += (_, _) => StoreBounds();
            MouseLeftButtonDown += OnMouseLeftButtonDown;
            MouseRightButtonUp += OnMouseRightButtonUp;
            MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left) _app.OpenSettings(); };

            // Manche Vollbild-Programme drängen sich nach vorn – Topmost regelmäßig bekräftigen.
            _topmostTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            _topmostTimer.Tick += (_, _) => ReassertTopmost();
            IsVisibleChanged += (_, _) => { if (IsVisible) _topmostTimer.Start(); else _topmostTimer.Stop(); };
            // Sofort nach vorn, wenn ein anderes Fenster (z. B. ein Spiel) in den Vordergrund kommt.
            _fgProc = (_, _, hwnd, _, _, _, _) => { try { LogForeground(hwnd); Dispatcher.BeginInvoke(new Action(ReassertTopmost), DispatcherPriority.Send); } catch { } };
            _fgHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _fgProc, 0, 0, WINEVENT_OUTOFCONTEXT);
            Closed += (_, _) => { if (_fgHook != IntPtr.Zero) UnhookWinEvent(_fgHook); };
        }

        // ------------------------------------------------------------------ Einstellungen anwenden

        public void ApplySettings()
        {
            var s = _app.Settings;
            var style = s.CurrentStyle;
            _applying = true;
            try
            {
                // Hintergrund, Ecken, Rahmen, Schatten
                Frame.Background = StyleHelpers.Brush(style.BackgroundColor, Colors.Black, style.BackgroundOpacity);
                Frame.CornerRadius = new CornerRadius(style.CornerRadius);
                Frame.BorderThickness = new Thickness(s.ShowBorder ? 1 : 0);
                Frame.Effect = style.WindowShadow && style.BackgroundOpacity > 0.02
                    ? new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.55, Color = Colors.Black }
                    : null;

                double pad = s.CurrentMode == DisplayMode.Minimal ? 8 : 16;
                ContentPanel.Margin = new Thickness(pad, s.CurrentMode == DisplayMode.Minimal ? 4 : 10, pad, s.CurrentMode == DisplayMode.Minimal ? 4 : 10);

                // Kopfzeile
                TitleText.FontFamily = ArtistText.FontFamily = StyleHelpers.ParseFont(style.FontFamily);
                TitleText.Foreground = StyleHelpers.Brush(style.TextColor, Colors.White);
                ArtistText.Foreground = StyleHelpers.Brush(style.PastColor, Colors.Gray);
                TitleText.FontSize = Math.Max(11, style.FontSize * 0.55);
                ArtistText.FontSize = Math.Max(10, style.FontSize * 0.45);
                UpdateHeaderVisibility();

                Presenter.ApplyStyle(style, s.CurrentMode);

                // Position und Größe (nur gültige Werte; auf sichtbaren Bildschirmbereich prüfen)
                Width = style.Width;
                Height = style.Height;
                if (!double.IsNaN(style.Left) && !double.IsNaN(style.Top) && IsOnScreen(style.Left, style.Top, style.Width, style.Height))
                {
                    Left = style.Left;
                    Top = style.Top;
                }
                else
                {
                    var wa = SystemParameters.WorkArea;
                    Left = wa.Left + (wa.Width - Width) / 2;
                    Top = s.CurrentMode == DisplayMode.Minimal ? wa.Bottom - Height - 60 : wa.Top + (wa.Height - Height) / 2;
                }
            }
            finally
            {
                _applying = false;
            }
            StoreBounds();
            ApplyClickThrough(s.ClickThrough);
        }

        public void ApplyBounds()
        {
            var style = _app.Settings.CurrentStyle;
            _applying = true;
            try
            {
                if (Math.Abs(Width - style.Width) > 0.5) Width = style.Width;
                if (Math.Abs(Height - style.Height) > 0.5) Height = style.Height;
                if (!double.IsNaN(style.Left) && !double.IsNaN(style.Top) && IsOnScreen(style.Left, style.Top, style.Width, style.Height))
                {
                    if (Math.Abs(Left - style.Left) > 0.5) Left = style.Left;
                    if (Math.Abs(Top - style.Top) > 0.5) Top = style.Top;
                }
            }
            finally { _applying = false; }
        }

        private static bool IsOnScreen(double left, double top, double width, double height)
        {
            var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                              SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            var r = new Rect(left, top, Math.Max(1, width), Math.Max(1, height));
            r.Intersect(vs);
            return !r.IsEmpty && r.Width >= 60 && r.Height >= 20;
        }

        private void UpdateHeaderVisibility()
        {
            var style = _app.Settings.CurrentStyle;
            bool hasTrack = !string.IsNullOrEmpty(TitleText.Text);
            bool showCover = style.ShowCover && CoverImage.Source != null;
            Header.Visibility = hasTrack && (style.ShowTitle || showCover) ? Visibility.Visible : Visibility.Collapsed;
            CoverHost.Visibility = showCover ? Visibility.Visible : Visibility.Collapsed;
            TitleText.Visibility = ArtistText.Visibility = style.ShowTitle ? Visibility.Visible : Visibility.Collapsed;
            double size = Math.Max(28, style.FontSize * 1.5);
            CoverHost.Width = CoverHost.Height = size;
        }

        public void SetTrack(TrackInfo? track)
        {
            TitleText.Text = track?.Title ?? "";
            ArtistText.Text = track?.Artist ?? "";
            var url = track?.CoverUrl;
            if (url != _coverUrl)
            {
                _coverUrl = url;
                CoverImage.Source = null;
                if (!string.IsNullOrEmpty(url))
                {
                    try
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.UriSource = new Uri(url);
                        bmp.DecodePixelWidth = 128;
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.EndInit();
                        bmp.DownloadCompleted += (_, _) => UpdateHeaderVisibility();
                        CoverImage.Source = bmp;
                    }
                    catch (Exception ex)
                    {
                        Services.Log.Warn("Albumcover konnte nicht geladen werden.", ex);
                    }
                }
            }
            UpdateHeaderVisibility();
        }

        public void SetBadge(string? text)
        {
            if (string.IsNullOrEmpty(text)) Badge.Visibility = Visibility.Collapsed;
            else
            {
                BadgeText.Text = text;
                Badge.Visibility = Visibility.Visible;
            }
        }

        private void StoreBounds()
        {
            if (_applying || !IsLoaded) return;
            var style = _app.Settings.CurrentStyle;
            if (WindowState != WindowState.Normal) return;
            bool changed = Math.Abs(style.Left - Left) > 0.5 || Math.Abs(style.Top - Top) > 0.5
                           || Math.Abs(style.Width - ActualWidth) > 0.5 || Math.Abs(style.Height - ActualHeight) > 0.5
                           || double.IsNaN(style.Left);
            if (!changed) return;
            style.Left = Left;
            style.Top = Top;
            if (ActualWidth > 0) style.Width = ActualWidth;
            if (ActualHeight > 0) style.Height = ActualHeight;
            _app.SaveSettingsSoon();
        }

        // ------------------------------------------------------------------ Maus

        private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_app.Settings.LockPosition || e.ClickCount > 1) return;
            try { DragMove(); } catch (InvalidOperationException) { }
        }

        private void OnMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            var menu = BuildContextMenu();
            menu.PlacementTarget = this;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private ContextMenu BuildContextMenu()
        {
            var s = _app.Settings;
            var menu = new ContextMenu();

            var modes = new MenuItem { Header = "Anzeige-Modus" };
            foreach (DisplayMode m in Enum.GetValues(typeof(DisplayMode)))
            {
                var mode = m;
                var item = new MenuItem { Header = StyleHelpers.ModeName(m), IsCheckable = true, IsChecked = s.CurrentMode == m };
                item.Click += (_, _) => _app.SetMode(mode);
                modes.Items.Add(item);
            }
            menu.Items.Add(modes);

            var sync = new MenuItem { Header = "Synchronisation korrigieren" };
            AddItem(sync, "Text 0,5 s früher", () => _app.AdjustOffset(-500));
            AddItem(sync, "Text 0,1 s früher", () => _app.AdjustOffset(-100));
            AddItem(sync, "Text 0,1 s später", () => _app.AdjustOffset(100));
            AddItem(sync, "Text 0,5 s später", () => _app.AdjustOffset(500));
            sync.Items.Add(new Separator());
            AddItem(sync, "Korrektur für diesen Song zurücksetzen", () => _app.ResetOffset());
            sync.Items.Add(new Separator());
            sync.Items.Add(new MenuItem { Header = $"Aktuell: {_app.CurrentTrackOffsetText()}", IsEnabled = false });
            menu.Items.Add(sync);

            AddItem(menu, "LRC-/TXT-Datei importieren …", () => _app.ImportLyricsInteractive());
            AddItem(menu, "Lyrics neu laden", () => _app.ReloadLyrics(true));
            menu.Items.Add(new Separator());

            var lockItem = new MenuItem { Header = "Position sperren", IsCheckable = true, IsChecked = s.LockPosition };
            lockItem.Click += (_, _) => _app.SetLockPosition(!s.LockPosition);
            menu.Items.Add(lockItem);
            var ct = new MenuItem { Header = "Durchklickbar machen (" + s.GetHotkey(HotkeyActions.ToggleClickThrough) + " zum Aufheben)" };
            ct.Click += (_, _) => _app.SetClickThrough(true);
            menu.Items.Add(ct);
            AddItem(menu, _app.IsPaused ? "Overlay fortsetzen" : "Overlay pausieren", () => _app.TogglePause());
            AddItem(menu, "Overlay ausblenden", () => _app.SetOverlayVisible(false));
            menu.Items.Add(new Separator());
            AddItem(menu, "Einstellungen öffnen", () => _app.OpenSettings());
            AddItem(menu, "Programm beenden", () => _app.Exit());
            return menu;
        }

        private static void AddItem(ItemsControl parent, string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            parent.Items.Add(item);
        }

        // ------------------------------------------------------------------ Win32: Durchklicken, Größe ändern, Alt+Tab

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x20;
        private const int WS_EX_TOOLWINDOW = 0x80;
        private const int WS_EX_LAYERED = 0x80000;
        private const int WM_NCHITTEST = 0x84;
        private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
        private const uint EVENT_SYSTEM_FOREGROUND = 0x3, WINEVENT_OUTOFCONTEXT = 0;
        private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        private WinEventProc? _fgProc;
        private IntPtr _fgHook;

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            var ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
            ex |= WS_EX_TOOLWINDOW | WS_EX_LAYERED; // nicht in Alt+Tab
            SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex));
            HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
            ApplyClickThrough(_app.Settings.ClickThrough);
        }

        public void ApplyClickThrough(bool enabled)
        {
            if (_hwnd == IntPtr.Zero) return;
            var ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
            ex = enabled ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
            SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex));
            Cursor = enabled ? null : (_app.Settings.LockPosition ? Cursors.Arrow : Cursors.SizeAll);
        }

        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

        // Diagnose: schreibt ins Protokoll, welches Programm in den Vordergrund kam und ob es den ganzen Bildschirm füllt.
        private void LogForeground(IntPtr hwnd)
        {
            try
            {
                if (hwnd == IntPtr.Zero || hwnd == _hwnd) return;
                GetWindowThreadProcessId(hwnd, out var pid);
                string name = "?";
                try { name = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch { }
                GetWindowRect(hwnd, out var r);
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                bool full = w >= System.Windows.SystemParameters.PrimaryScreenWidth * 0.98 && h >= System.Windows.SystemParameters.PrimaryScreenHeight * 0.98;
                Services.Log.Info($"Vordergrund: {name} ({w}x{h}{(full ? ", Vollbild" : "")})");
            }
            catch { }
        }

        public void ReassertTopmost()
        {
            if (_hwnd != IntPtr.Zero && IsVisible)
                SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_NCHITTEST && !_app.Settings.LockPosition && !_app.Settings.ClickThrough)
            {
                // Bildschirmkoordinaten (Pixel) aus lParam
                int x = unchecked((short)(long)lParam);
                int y = unchecked((short)((long)lParam >> 16));
                var p = PointFromScreen(new Point(x, y));
                const double grip = 10;
                bool left = p.X <= grip, right = p.X >= ActualWidth - grip;
                bool top = p.Y <= grip, bottom = p.Y >= ActualHeight - grip;
                int hit = 0;
                if (top && left) hit = HTTOPLEFT;
                else if (top && right) hit = HTTOPRIGHT;
                else if (bottom && left) hit = HTBOTTOMLEFT;
                else if (bottom && right) hit = HTBOTTOMRIGHT;
                else if (left) hit = HTLEFT;
                else if (right) hit = HTRIGHT;
                else if (top) hit = HTTOP;
                else if (bottom) hit = HTBOTTOM;
                if (hit != 0)
                {
                    handled = true;
                    return new IntPtr(hit);
                }
            }
            return IntPtr.Zero;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // Overlay wird nur ausgeblendet; Beenden läuft über AppController.Exit
            if (!_app.IsExiting)
            {
                e.Cancel = true;
                _app.SetOverlayVisible(false);
            }
            base.OnClosing(e);
        }
    }
}
