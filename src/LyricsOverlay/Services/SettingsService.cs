using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using LyricsOverlay.Models;

namespace LyricsOverlay.Services
{
    /// <summary>Lädt und speichert sämtliche Einstellungen als JSON (atomar, mit verzögertem Speichern).</summary>
    public sealed class SettingsService : IDisposable
    {
        public static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly string _path;
        private readonly Timer _debounce;
        private readonly object _gate = new();

        public AppSettings Settings { get; private set; }

        public SettingsService(string? path = null)
        {
            _path = path ?? AppPaths.SettingsFile;
            Settings = Load(_path);
            _debounce = new Timer(_ =>
            {
                // Auf dem UI-Thread serialisieren, damit sich nichts während des Speicherns ändert.
                var d = System.Windows.Application.Current?.Dispatcher;
                if (d != null && !d.HasShutdownStarted) d.BeginInvoke(new Action(SaveNow));
                else SaveNow();
            }, null, Timeout.Infinite, Timeout.Infinite);
        }

        public static AppSettings Load(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    var json = File.ReadAllText(path);
                    var s = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                    if (s != null)
                    {
                        s.Normalize();
                        return s;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Einstellungen konnten nicht gelesen werden – Standardwerte werden verwendet.", ex);
                try { File.Copy(path, path + ".defekt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); } catch { }
            }
            var d = new AppSettings();
            d.Normalize();
            return d;
        }

        /// <summary>Speichert nach kurzer Verzögerung (fasst viele schnelle Änderungen zusammen).</summary>
        public void SaveSoon() => _debounce.Change(600, Timeout.Infinite);

        public void SaveNow()
        {
            lock (_gate)
            {
                try
                {
                    string json;
                    // Serialisierung auf einer Kopie des aktuellen Zustands
                    json = JsonSerializer.Serialize(Settings, JsonOptions);
                    var tmp = _path + ".tmp";
                    File.WriteAllText(tmp, json);
                    if (File.Exists(_path)) File.Replace(tmp, _path, null);
                    else File.Move(tmp, _path);
                }
                catch (Exception ex)
                {
                    Log.Error("Einstellungen konnten nicht gespeichert werden.", ex);
                }
            }
        }

        public void ResetToDefaults()
        {
            var clientId = Settings.SpotifyClientId;
            Settings = new AppSettings { SpotifyClientId = clientId, FirstRunDone = true };
            Settings.Normalize();
            SaveNow();
        }

        public void Dispose()
        {
            _debounce.Dispose();
            SaveNow();
        }
    }
}
