using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LyricsOverlay.Models;

namespace LyricsOverlay.Services.Lyrics
{
    public sealed class LyricsResult
    {
        public LyricsDocument Document { get; init; } = LyricsDocument.Empty;
        public string Status { get; init; } = "";
        /// <summary>True, wenn die Suche wegen eines Netzwerkfehlers scheiterte (später erneut versuchen).</summary>
        public bool NetworkError { get; init; }
    }

    /// <summary>
    /// Beschafft Lyrics in dieser Reihenfolge: eigener Import → Zwischenspeicher → LRCLIB.
    /// Verwaltet außerdem die Synchronisationskorrektur je Song.
    /// </summary>
    public sealed class LyricsService
    {
        private sealed class CacheEntry
        {
            public DateTime FetchedUtc { get; set; }
            public bool NotFound { get; set; }
            public LrclibRecord? Record { get; set; }
        }

        private static readonly TimeSpan NotFoundTtl = TimeSpan.FromHours(24);
        private static readonly TimeSpan FoundTtl = TimeSpan.FromDays(60);
        private readonly SettingsService _settings;

        public LyricsService(SettingsService settings) => _settings = settings;

        public static string FileKey(TrackInfo track)
        {
            var hash = SHA1.HashData(Encoding.UTF8.GetBytes(track.Key));
            return Convert.ToHexString(hash, 0, 10).ToLowerInvariant();
        }

        public async Task<LyricsResult> LoadAsync(TrackInfo track, CancellationToken ct, bool bypassCache = false)
        {
            var key = FileKey(track);

            // 1) Eigener Import
            var custom = LoadCustom(key);
            if (custom != null)
                return new LyricsResult { Document = custom, Status = custom.IsSynced ? "Eigene LRC-Datei" : "Eigene Textdatei" };

            bool preferSynced = _settings.Settings.PreferSynced;
            var cachePath = Path.Combine(AppPaths.CacheDir, key + ".json");

            // 2) Zwischenspeicher
            if (_settings.Settings.UseCache && !bypassCache)
            {
                var entry = ReadCache(cachePath);
                if (entry != null)
                {
                    var age = DateTime.UtcNow - entry.FetchedUtc;
                    if (entry.NotFound && age < NotFoundTtl)
                        return new LyricsResult { Document = LyricsDocument.Empty, Status = "Keine Lyrics gefunden (zwischengespeichert)." };
                    if (!entry.NotFound && entry.Record != null && age < FoundTtl)
                        return FromRecord(entry.Record, preferSynced, LyricsOrigin.Cache);
                }
            }

            // 3) LRCLIB
            try
            {
                var rec = await LrclibClient.FindAsync(track, preferSynced, ct).ConfigureAwait(false);
                if (_settings.Settings.UseCache)
                    WriteCache(cachePath, new CacheEntry { FetchedUtc = DateTime.UtcNow, NotFound = rec == null, Record = rec });
                if (rec == null)
                    return new LyricsResult { Document = LyricsDocument.Empty, Status = "Keine Lyrics gefunden. Du kannst eine LRC- oder TXT-Datei importieren." };
                return FromRecord(rec, preferSynced, LyricsOrigin.Lrclib);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (Http.IsNetworkError(ex))
            {
                Log.Warn("LRCLIB nicht erreichbar.", ex);
                // abgelaufenen Cache trotzdem nutzen, wenn vorhanden
                var stale = ReadCache(cachePath);
                if (stale?.Record != null) return FromRecord(stale.Record, preferSynced, LyricsOrigin.Cache);
                return new LyricsResult { Document = LyricsDocument.Empty, Status = "Lyrics-Dienst nicht erreichbar – neuer Versuch folgt.", NetworkError = true };
            }
            catch (JsonException ex)
            {
                Log.Warn("Unerwartete LRCLIB-Antwort.", ex);
                return new LyricsResult { Document = LyricsDocument.Empty, Status = "Unerwartete Antwort vom Lyrics-Dienst." };
            }
        }

        internal static LyricsResult FromRecord(LrclibRecord rec, bool preferSynced, LyricsOrigin origin)
        {
            if (rec.Instrumental && !rec.HasSynced && !rec.HasPlain)
                return new LyricsResult
                {
                    Document = new LyricsDocument { Kind = LyricsKind.Instrumental, Origin = origin },
                    Status = "Instrumental"
                };

            if (rec.HasSynced && (preferSynced || !rec.HasPlain))
            {
                var doc = LrcParser.ParseSynced(rec.SyncedLyrics!, origin);
                if (doc.IsSynced) return new LyricsResult { Document = doc, Status = "Synchronisierte Lyrics (LRCLIB)" };
            }
            if (rec.HasPlain)
            {
                var doc = LrcParser.ParsePlain(rec.PlainLyrics!, origin);
                return new LyricsResult
                {
                    Document = doc,
                    Status = preferSynced ? "Nur unsynchronisierte Lyrics verfügbar" : "Unsynchronisierte Lyrics (LRCLIB)"
                };
            }
            return new LyricsResult { Document = LyricsDocument.Empty, Status = "Keine Lyrics gefunden." };
        }

        // ---------- Eigene Dateien ----------

        private static LyricsDocument? LoadCustom(string key)
        {
            try
            {
                var lrc = Path.Combine(AppPaths.CustomLyricsDir, key + ".lrc");
                var txt = Path.Combine(AppPaths.CustomLyricsDir, key + ".txt");
                if (File.Exists(lrc))
                {
                    var d = LrcParser.Parse(File.ReadAllText(lrc), LyricsOrigin.ManualImport);
                    if (d.Lines.Count > 0) return d;
                }
                if (File.Exists(txt))
                {
                    var d = LrcParser.ParsePlain(File.ReadAllText(txt), LyricsOrigin.ManualImport);
                    if (d.Lines.Count > 0) return d;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Eigene Lyrics-Datei konnte nicht gelesen werden.", ex);
            }
            return null;
        }

        public bool HasCustom(TrackInfo track)
        {
            var key = FileKey(track);
            return File.Exists(Path.Combine(AppPaths.CustomLyricsDir, key + ".lrc"))
                || File.Exists(Path.Combine(AppPaths.CustomLyricsDir, key + ".txt"));
        }

        /// <summary>Importiert eine LRC- oder TXT-Datei für einen Song. Wirft InvalidLyricsFileException.</summary>
        public LyricsDocument Import(TrackInfo track, string sourcePath)
        {
            var fi = new FileInfo(sourcePath);
            if (!fi.Exists) throw new InvalidLyricsFileException("Die Datei wurde nicht gefunden.");
            if (fi.Length > 1_000_000) throw new InvalidLyricsFileException("Die Datei ist zu groß für einen Songtext.");

            string content = ReadTextAutoEncoding(sourcePath);
            LrcParser.Validate(content);

            bool isLrcExt = fi.Extension.Equals(".lrc", StringComparison.OrdinalIgnoreCase);
            var doc = LrcParser.Parse(content, LyricsOrigin.ManualImport);
            if (doc.Lines.Count == 0)
                throw new InvalidLyricsFileException("In der Datei wurde kein Songtext erkannt.");
            if (isLrcExt && !doc.IsSynced)
                Log.Info("LRC-Datei ohne Zeitstempel – wird als normaler Text angezeigt.");

            RemoveCustom(track);
            var key = FileKey(track);
            var target = Path.Combine(AppPaths.CustomLyricsDir, key + (doc.IsSynced ? ".lrc" : ".txt"));
            File.WriteAllText(target, content, new UTF8Encoding(false));
            Log.Info($"Lyrics importiert für {track}: {sourcePath}");
            return doc;
        }

        public void RemoveCustom(TrackInfo track)
        {
            var key = FileKey(track);
            foreach (var ext in new[] { ".lrc", ".txt" })
            {
                var p = Path.Combine(AppPaths.CustomLyricsDir, key + ext);
                try { if (File.Exists(p)) File.Delete(p); } catch (Exception ex) { Log.Warn("Löschen fehlgeschlagen: " + p, ex); }
            }
        }

        public int ClearCache()
        {
            int n = 0;
            try
            {
                foreach (var f in Directory.GetFiles(AppPaths.CacheDir, "*.json"))
                {
                    try { File.Delete(f); n++; } catch { }
                }
            }
            catch (Exception ex) { Log.Warn("Cache konnte nicht geleert werden.", ex); }
            return n;
        }

        public static string ReadTextAutoEncoding(string path)
        {
            var bytes = File.ReadAllBytes(path);
            // BOM-Erkennung, sonst UTF-8 versuchen und bei Fehlern Windows-1252 (Latin-1-kompatibel)
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.Latin1.GetString(bytes);
            }
        }

        // ---------- Synchronisationskorrektur ----------

        /// <summary>Gesamtversatz in ms (global + songbezogen). Positiv = Text erscheint später.</summary>
        public int GetOffsetMs(TrackInfo? track)
        {
            int total = _settings.Settings.GlobalOffsetMs;
            if (track != null && _settings.Settings.TrackOffsets.TryGetValue(track.Key, out var t)) total += t;
            return total;
        }

        public int GetTrackOffsetMs(TrackInfo? track)
            => track != null && _settings.Settings.TrackOffsets.TryGetValue(track.Key, out var t) ? t : 0;

        public void AdjustTrackOffset(TrackInfo track, int deltaMs)
        {
            int v = Math.Clamp(GetTrackOffsetMs(track) + deltaMs, -30000, 30000);
            if (v == 0) _settings.Settings.TrackOffsets.Remove(track.Key);
            else _settings.Settings.TrackOffsets[track.Key] = v;
            _settings.SaveSoon();
        }

        public void ResetTrackOffset(TrackInfo track)
        {
            _settings.Settings.TrackOffsets.Remove(track.Key);
            _settings.SaveSoon();
        }

        // ---------- Cache-Hilfen ----------

        private static CacheEntry? ReadCache(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return JsonSerializer.Deserialize<CacheEntry>(File.ReadAllText(path));
            }
            catch { return null; }
        }

        private static void WriteCache(string path, CacheEntry entry)
        {
            try { File.WriteAllText(path, JsonSerializer.Serialize(entry)); }
            catch (Exception ex) { Log.Warn("Cache konnte nicht geschrieben werden.", ex); }
        }
    }
}
