using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using LyricsOverlay.Models;

namespace LyricsOverlay.Services
{
    /// <summary>Globale Tastenkombinationen über RegisterHotKey (funktionieren auch, wenn die App nicht im Vordergrund ist).</summary>
    public sealed class HotkeyService : IDisposable
    {
        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_NOREPEAT = 0x4000;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private readonly HwndSource _source;
        private readonly Dictionary<int, string> _registered = new();
        private int _nextId = 0xB000;

        public event Action<string>? Pressed;

        /// <summary>Aktionen, deren Tastenkombination nicht registriert werden konnte (bereits von anderem Programm belegt).</summary>
        public IReadOnlyList<string> FailedActions { get; private set; } = Array.Empty<string>();

        /// <summary>Wenn true, werden Tastendrücke ignoriert (z. B. während eine Kombination neu aufgenommen wird).</summary>
        public bool Suspended { get; set; }

        public HotkeyService()
        {
            var p = new HwndSourceParameters("SpotifyLyricsOverlay.Hotkeys")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
                ParentWindow = new IntPtr(-3) // HWND_MESSAGE: unsichtbares Nachrichtenfenster
            };
            _source = new HwndSource(p);
            _source.AddHook(WndProc);
        }

        public IReadOnlyList<string> RegisterAll(AppSettings settings)
        {
            UnregisterAll();
            var failed = new List<string>();
            foreach (var action in HotkeyActions.All)
            {
                var hk = settings.GetHotkey(action);
                if (!hk.Enabled || string.IsNullOrEmpty(hk.Key)) continue;
                if (!TryGetVirtualKey(hk.Key, out uint vk)) { failed.Add(action); continue; }
                int id = _nextId++;
                if (RegisterHotKey(_source.Handle, id, hk.Modifiers | MOD_NOREPEAT, vk))
                {
                    _registered[id] = action;
                }
                else
                {
                    failed.Add(action);
                    Log.Warn($"Tastenkombination {hk} für {action} konnte nicht registriert werden (Fehler {Marshal.GetLastWin32Error()}).");
                }
            }
            FailedActions = failed;
            return failed;
        }

        public static bool TryGetVirtualKey(string keyName, out uint vk)
        {
            vk = 0;
            if (!Enum.TryParse<Key>(keyName, true, out var key) || key == Key.None) return false;
            vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            return vk != 0;
        }

        public void UnregisterAll()
        {
            foreach (var id in _registered.Keys) UnregisterHotKey(_source.Handle, id);
            _registered.Clear();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && _registered.TryGetValue(wParam.ToInt32(), out var action))
            {
                handled = true;
                if (!Suspended)
                {
                    try { Pressed?.Invoke(action); }
                    catch (Exception ex) { Log.Error("Fehler bei Tastenkombination " + action, ex); }
                }
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            UnregisterAll();
            _source.RemoveHook(WndProc);
            _source.Dispose();
        }
    }
}
