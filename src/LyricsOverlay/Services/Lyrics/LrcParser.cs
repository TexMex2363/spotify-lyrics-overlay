using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using LyricsOverlay.Models;

namespace LyricsOverlay.Services.Lyrics
{
    public sealed class InvalidLyricsFileException : Exception
    {
        public InvalidLyricsFileException(string message) : base(message) { }
    }

    /// <summary>Parser für LRC-Dateien (inkl. mehrfacher Zeitstempel, [offset:] und Wort-Zeitstempeln) und Klartext.</summary>
    public static class LrcParser
    {
        private static readonly Regex TimeTag = new(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled);
        private static readonly Regex WordTag = new(@"<\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?>", RegexOptions.Compiled);
        private static readonly Regex MetaTag = new(@"^\[([a-zA-Z#]+):(.*)\]\s*$", RegexOptions.Compiled);

        public static bool HasTimestamps(string text) => TimeTag.IsMatch(text ?? "");

        /// <summary>Parst LRC-Text. Ohne Zeitstempel wird der Text als unsynchronisiert behandelt.</summary>
        public static LyricsDocument Parse(string? text, LyricsOrigin origin)
        {
            if (string.IsNullOrWhiteSpace(text)) return LyricsDocument.Empty;
            return HasTimestamps(text) ? ParseSynced(text, origin) : ParsePlain(text, origin);
        }

        public static LyricsDocument ParseSynced(string text, LyricsOrigin origin)
        {
            var lines = new List<(long time, int order, string text)>();
            int offset = 0;
            int order = 0;

            foreach (var raw in SplitLines(text))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;

                var matches = TimeTag.Matches(line);
                if (matches.Count == 0)
                {
                    var meta = MetaTag.Match(line);
                    if (meta.Success && meta.Groups[1].Value.Equals("offset", StringComparison.OrdinalIgnoreCase))
                    {
                        int.TryParse(meta.Groups[2].Value.Trim().TrimStart('+'), NumberStyles.Integer, CultureInfo.InvariantCulture, out offset);
                    }
                    continue; // Metadaten oder Zeilen ohne Zeit ignorieren
                }

                // Text steht hinter dem letzten führenden Zeitstempel
                int textStart = 0;
                var times = new List<long>();
                foreach (Match m in matches)
                {
                    if (m.Index != textStart) break; // nur führende Zeitstempel
                    times.Add(ToMs(m));
                    textStart = m.Index + m.Length;
                }
                if (times.Count == 0) continue;

                var content = WordTag.Replace(line.Substring(textStart), "").Trim();
                content = Regex.Replace(content, @"\s{2,}", " ");
                foreach (var t in times) lines.Add((t, order++, content));
            }

            if (lines.Count == 0) return LyricsDocument.Empty;

            var result = lines
                .OrderBy(l => l.time).ThenBy(l => l.order)
                .Select(l => new LyricLine(Math.Max(0, l.time - offset), l.text))
                .ToList();

            // Bei leeren Zeilen ganz am Anfang nichts verlieren, aber doppelte Leerzeilen zusammenfassen
            var compact = new List<LyricLine>(result.Count);
            foreach (var l in result)
            {
                if (l.Text.Length == 0 && compact.Count > 0 && compact[^1].Text.Length == 0) continue;
                compact.Add(l);
            }

            if (compact.All(l => l.Text.Length == 0)) return LyricsDocument.Empty;

            return new LyricsDocument
            {
                Kind = LyricsKind.Synced,
                Origin = origin,
                Lines = compact,
                FileOffsetMs = offset
            };
        }

        public static LyricsDocument ParsePlain(string text, LyricsOrigin origin)
        {
            var lines = new List<LyricLine>();
            foreach (var raw in SplitLines(text))
            {
                var line = raw.TrimEnd();
                if (MetaTag.IsMatch(line.Trim())) continue;
                // Mehrere Leerzeilen zu einer zusammenfassen (Strophen-Trenner)
                if (line.Trim().Length == 0)
                {
                    if (lines.Count == 0 || lines[^1].Text.Length == 0) continue;
                    lines.Add(new LyricLine(-1, ""));
                    continue;
                }
                lines.Add(new LyricLine(-1, line.Trim()));
            }
            while (lines.Count > 0 && lines[^1].Text.Length == 0) lines.RemoveAt(lines.Count - 1);
            if (lines.Count == 0) return LyricsDocument.Empty;
            return new LyricsDocument { Kind = LyricsKind.Plain, Origin = origin, Lines = lines };
        }

        private static long ToMs(Match m)
        {
            long min = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            long sec = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            long ms = 0;
            if (m.Groups[3].Success)
            {
                var f = m.Groups[3].Value;
                ms = f.Length switch
                {
                    1 => long.Parse(f, CultureInfo.InvariantCulture) * 100,
                    2 => long.Parse(f, CultureInfo.InvariantCulture) * 10,
                    _ => long.Parse(f, CultureInfo.InvariantCulture)
                };
            }
            return min * 60_000 + sec * 1000 + ms;
        }

        private static IEnumerable<string> SplitLines(string text)
            => text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        /// <summary>Prüft Dateiinhalt auf Plausibilität (keine Binärdatei, nicht leer).</summary>
        public static void Validate(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
                throw new InvalidLyricsFileException("Die Datei ist leer.");
            if (content.IndexOf('\0') >= 0)
                throw new InvalidLyricsFileException("Die Datei ist keine Textdatei.");
            if (content.Length > 1_000_000)
                throw new InvalidLyricsFileException("Die Datei ist zu groß für einen Songtext.");
        }
    }
}
