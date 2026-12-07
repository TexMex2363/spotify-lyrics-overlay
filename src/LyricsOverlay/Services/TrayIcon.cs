using System;
using System.Drawing;
using WinForms = System.Windows.Forms;

namespace LyricsOverlay.Services
{
    /// <summary>Symbol im Windows-Infobereich (System Tray) mit Menü.</summary>
    public sealed class TrayIcon : IDisposable
    {
        private readonly WinForms.NotifyIcon _icon;
        private readonly AppController _app;
        private readonly WinForms.ToolStripMenuItem _toggleItem;
        private readonly WinForms.ToolStripMenuItem _pauseItem;
        private readonly WinForms.ToolStripMenuItem _clickItem;
        private readonly WinForms.ToolStripMenuItem _modeMenu;

        public TrayIcon(AppController app)
        {
            _app = app;
            _icon = new WinForms.NotifyIcon
            {
                Icon = LoadIcon(),
                Text = "Spotify Lyrics Overlay",
                Visible = true
            };

            var menu = new WinForms.ContextMenuStrip
            {
                Renderer = new WinForms.ToolStripProfessionalRenderer(new DarkColors()),
                ForeColor = Color.White,
                BackColor = Color.FromArgb(32, 32, 32)
            };

            _toggleItem = new WinForms.ToolStripMenuItem("Overlay ausblenden", null, (_, _) => _app.ToggleOverlay());
            _modeMenu = new WinForms.ToolStripMenuItem("Anzeige-Modus");
            foreach (Models.DisplayMode m in Enum.GetValues(typeof(Models.DisplayMode)))
            {
                var mode = m;
                _modeMenu.DropDownItems.Add(new WinForms.ToolStripMenuItem(Views.StyleHelpers.ModeName(m), null, (_, _) => _app.SetMode(mode)) { Tag = m, ForeColor = Color.White });
            }
            _modeMenu.DropDown.Renderer = menu.Renderer;
            _modeMenu.DropDown.BackColor = menu.BackColor;
            _pauseItem = new WinForms.ToolStripMenuItem("Overlay pausieren", null, (_, _) => _app.TogglePause());
            _clickItem = new WinForms.ToolStripMenuItem("Durchklickbar", null, (_, _) => _app.ToggleClickThrough());

            menu.Items.Add(new WinForms.ToolStripMenuItem("Einstellungen öffnen", null, (_, _) => _app.OpenSettings()) { Font = new Font(menu.Font, FontStyle.Bold) });
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(_toggleItem);
            menu.Items.Add(_modeMenu);
            menu.Items.Add(_pauseItem);
            menu.Items.Add(_clickItem);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(new WinForms.ToolStripMenuItem("Beenden", null, (_, _) => _app.Exit()));
            foreach (WinForms.ToolStripItem it in menu.Items) it.ForeColor = Color.White;
            menu.Opening += (_, _) => Refresh();

            _icon.ContextMenuStrip = menu;
            _icon.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) _app.ToggleOverlay(); };
            _icon.MouseDoubleClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) _app.OpenSettings(); };
        }

        private static Icon LoadIcon()
        {
            try
            {
                var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
                if (res != null)
                {
                    using var s = res.Stream;
                    return new Icon(s, WinForms.SystemInformation.SmallIconSize);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Tray-Icon konnte nicht geladen werden.", ex);
            }
            return SystemIcons.Application;
        }

        public void Refresh()
        {
            var s = _app.Settings;
            _toggleItem.Text = s.OverlayVisible ? "Overlay ausblenden" : "Overlay einblenden";
            _pauseItem.Text = _app.IsPaused ? "Overlay fortsetzen" : "Overlay pausieren";
            _clickItem.Checked = s.ClickThrough;
            foreach (WinForms.ToolStripMenuItem it in _modeMenu.DropDownItems)
                it.Checked = it.Tag is Models.DisplayMode m && m == s.CurrentMode;

            var track = _app.CurrentTrack;
            var text = track != null ? $"Lyrics Overlay – {track.Title}" : "Spotify Lyrics Overlay";
            _icon.Text = text.Length > 63 ? text.Substring(0, 62) + "…" : text; // Windows-Limit 63 Zeichen
        }

        public void ShowInfo(string title, string text)
        {
            try { _icon.ShowBalloonTip(3000, title, text, WinForms.ToolTipIcon.Info); } catch { }
        }

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.ContextMenuStrip?.Dispose();
            _icon.Dispose();
        }

        private sealed class DarkColors : WinForms.ProfessionalColorTable
        {
            private static readonly Color Bg = Color.FromArgb(32, 32, 32);
            private static readonly Color Hover = Color.FromArgb(55, 55, 55);
            public override Color ToolStripDropDownBackground => Bg;
            public override Color MenuBorder => Color.FromArgb(60, 60, 60);
            public override Color MenuItemBorder => Hover;
            public override Color MenuItemSelected => Hover;
            public override Color MenuItemSelectedGradientBegin => Hover;
            public override Color MenuItemSelectedGradientEnd => Hover;
            public override Color MenuItemPressedGradientBegin => Hover;
            public override Color MenuItemPressedGradientEnd => Hover;
            public override Color ImageMarginGradientBegin => Bg;
            public override Color ImageMarginGradientMiddle => Bg;
            public override Color ImageMarginGradientEnd => Bg;
            public override Color SeparatorDark => Color.FromArgb(60, 60, 60);
            public override Color SeparatorLight => Color.FromArgb(60, 60, 60);
            public override Color CheckBackground => Color.FromArgb(30, 215, 96);
            public override Color CheckSelectedBackground => Color.FromArgb(30, 215, 96);
            public override Color CheckPressedBackground => Color.FromArgb(30, 215, 96);
        }
    }
}
