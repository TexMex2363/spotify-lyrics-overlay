using System;
using System.IO;
using System.Linq;
using System.Text;
using LyricsOverlay.Models;
using LyricsOverlay.Services;
using LyricsOverlay.Services.Lyrics;
using LyricsOverlay.Services.Spotify;
using Xunit;

namespace LyricsOverlay.Tests
{
    public class LrcParserTests
    {
        [Fact]
        public void ParsesBasicTimestamps()
        {
            var doc = LrcParser.Parse("[00:01.50]Erste Zeile\n[00:03.00]Zweite Zeile\n[01:02.123]Dritte", LyricsOrigin.ManualImport);
            Assert.Equal(LyricsKind.Synced, doc.Kind);
            Assert.Equal(3, doc.Lines.Count);
            Assert.Equal(1500, doc.Lines[0].TimeMs);
            Assert.Equal(3000, doc.Lines[1].TimeMs);
            Assert.Equal(62123, doc.Lines[2].TimeMs);
            Assert.Equal("Dritte", doc.Lines[2].Text);
        }

        [Fact]
        public void HandlesMultipleTimestampsPerLineAndSorts()
        {
            var doc = LrcParser.Parse("[00:10.00][00:30.00]Refrain\n[00:20.00]Strophe", LyricsOrigin.ManualImport);
            Assert.Equal(new long[] { 10000, 20000, 30000 }, doc.Lines.Select(l => l.TimeMs).ToArray());
            Assert.Equal("Refrain", doc.Lines[2].Text);
        }

        [Fact]
        public void AppliesOffsetTagAndIgnoresMetadata()
        {
            var doc = LrcParser.Parse("[ar:Jemand]\n[ti:Titel]\n[offset:+500]\n[00:02.00]Hallo", LyricsOrigin.ManualImport);
            Assert.Single(doc.Lines);
            Assert.Equal(1500, doc.Lines[0].TimeMs);
            Assert.Equal(500, doc.FileOffsetMs);
        }

        [Fact]
        public void StripsWordLevelTags()
        {
            var doc = LrcParser.Parse("[00:01.00]<00:01.00>Wort <00:01.50>für <00:02.00>Wort", LyricsOrigin.ManualImport);
            Assert.Equal("Wort für Wort", doc.Lines[0].Text);
        }

        [Fact]
        public void SupportsOneAndThreeDigitFractions()
        {
            var doc = LrcParser.Parse("[00:01.5]A\n[00:02.250]B\n[00:03]C", LyricsOrigin.ManualImport);
            Assert.Equal(new long[] { 1500, 2250, 3000 }, doc.Lines.Select(l => l.TimeMs).ToArray());
        }

        [Fact]
        public void PlainTextWithoutTimestampsIsUnsynced()
        {
            var doc = LrcParser.Parse("Zeile eins\nZeile zwei\n\n\nZeile drei\n", LyricsOrigin.ManualImport);
            Assert.Equal(LyricsKind.Plain, doc.Kind);
            Assert.Equal(new[] { "Zeile eins", "Zeile zwei", "", "Zeile drei" }, doc.Lines.Select(l => l.Text).ToArray());
            Assert.False(doc.IsSynced);
        }

        [Fact]
        public void EmptyOrWhitespaceGivesEmptyDocument()
        {
            Assert.Equal(LyricsKind.None, LrcParser.Parse("   \n ", LyricsOrigin.ManualImport).Kind);
            Assert.Equal(LyricsKind.None, LrcParser.Parse("[00:01.00]\n[00:02.00]", LyricsOrigin.ManualImport).Kind);
        }

        [Fact]
        public void ValidateRejectsBinaryAndEmpty()
        {
            Assert.Throws<InvalidLyricsFileException>(() => LrcParser.Validate(""));
            Assert.Throws<InvalidLyricsFileException>(() => LrcParser.Validate("abc\0def"));
            LrcParser.Validate("[00:01.00]ok");
        }

        [Fact]
        public void IndexAtFindsCurrentLine()
        {
            var doc = LrcParser.Parse("[00:01.00]A\n[00:02.00]B\n[00:04.00]C", LyricsOrigin.ManualImport);
            Assert.Equal(-1, doc.IndexAt(500));
            Assert.Equal(0, doc.IndexAt(1000));
            Assert.Equal(0, doc.IndexAt(1999));
            Assert.Equal(1, doc.IndexAt(2000));
            Assert.Equal(2, doc.IndexAt(99999));
        }
    }

    public class LrclibTests
    {
        [Theory]
        [InlineData("Song - Remastered 2011", "Song")]
        [InlineData("Song (feat. Jemand)", "Song")]
        [InlineData("Song - Live", "Song")]
        [InlineData("Song (2009 Remaster)", "Song")]
        [InlineData("Normaler Titel", "Normaler Titel")]
        public void CleanTitleRemovesSuffixes(string input, string expected)
            => Assert.Equal(expected, LrclibClient.CleanTitle(input));

        [Fact]
        public void PrimaryArtistTakesFirst()
            => Assert.Equal("A", LrclibClient.PrimaryArtist("A, B, C"));

        [Fact]
        public void PickBestPrefersSyncedAndCloseDuration()
        {
            var list = new[]
            {
                new LrclibRecord { Id = 1, TrackName = "Song", Duration = 200, PlainLyrics = "x" },
                new LrclibRecord { Id = 2, TrackName = "Song", Duration = 202, SyncedLyrics = "[00:01.00]x", PlainLyrics = "x" },
                new LrclibRecord { Id = 3, TrackName = "Song", Duration = 260, SyncedLyrics = "[00:01.00]x" },
            };
            var best = LrclibClient.PickBest(list, "Song", 200_000, preferSynced: true);
            Assert.Equal(2, best!.Id);
        }

        [Fact]
        public void FromRecordFallsBackToPlain()
        {
            var r = LyricsService.FromRecord(new LrclibRecord { PlainLyrics = "a\nb" }, true, LyricsOrigin.Lrclib);
            Assert.Equal(LyricsKind.Plain, r.Document.Kind);
            var i = LyricsService.FromRecord(new LrclibRecord { Instrumental = true }, true, LyricsOrigin.Lrclib);
            Assert.Equal(LyricsKind.Instrumental, i.Document.Kind);
        }
    }

    public class SpotifyTests
    {
        [Fact]
        public void PkceVerifierAndChallengeAreValid()
        {
            var v = SpotifyAuth.CreateCodeVerifier();
            Assert.InRange(v.Length, 43, 128);
            Assert.DoesNotContain('=', v);
            // Bekanntes Beispiel aus RFC 7636, Anhang B
            Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
                SpotifyAuth.CreateCodeChallenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
        }

        [Fact]
        public void AuthorizeUrlContainsRequiredParameters()
        {
            var url = SpotifyAuth.BuildAuthorizeUrl("abc", "http://127.0.0.1:5543/callback", "CH", "ST");
            Assert.Contains("client_id=abc", url);
            Assert.Contains("code_challenge_method=S256", url);
            Assert.Contains("redirect_uri=http%3A%2F%2F127.0.0.1%3A5543%2Fcallback", url);
            Assert.Contains("scope=user-read-currently-playing%20user-read-playback-state", url);
        }

        [Fact]
        public void ParseQueryDecodes()
        {
            var q = SpotifyAuth.ParseQuery("/callback?code=a%2Bb&state=xyz");
            Assert.Equal("a+b", q["code"]);
            Assert.Equal("xyz", q["state"]);
        }

        [Fact]
        public void ParsesCurrentlyPlaying()
        {
            const string json = @"{""is_playing"":true,""progress_ms"":12345,""item"":{""type"":""track"",""id"":""t1"",""name"":""Titel"",
""duration_ms"":200000,""artists"":[{""name"":""A""},{""name"":""B""}],""album"":{""name"":""Alb"",""images"":[{""url"":""big"",""width"":640},{""url"":""mid"",""width"":300}]}}}";
            var snap = SpotifyApi.Parse(json, DateTime.UtcNow)!;
            Assert.True(snap.IsPlaying);
            Assert.Equal(12345, snap.ProgressMs);
            Assert.Equal("A, B", snap.Track!.Artist);
            Assert.Equal("mid", snap.Track.CoverUrl);
            Assert.Equal(200000, snap.Track.DurationMs);
        }
    }

    public class SettingsTests
    {
        [Fact]
        public void SettingsRoundTripIncludingNaN()
        {
            var dir = Path.Combine(Path.GetTempPath(), "slo-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            AppPaths.OverrideRoot = dir;
            try
            {
                var path = Path.Combine(dir, "settings.json");
                var svc = new SettingsService(path);
                svc.Settings.CurrentMode = DisplayMode.Minimal;
                svc.Settings.GetStyle(DisplayMode.Normal).FontSize = 33;
                svc.Settings.TrackOffsets["a|b"] = 250;
                svc.SaveNow();
                var loaded = SettingsService.Load(path);
                Assert.Equal(DisplayMode.Minimal, loaded.CurrentMode);
                Assert.Equal(33, loaded.GetStyle(DisplayMode.Normal).FontSize);
                Assert.True(double.IsNaN(loaded.GetStyle(DisplayMode.Karaoke).Left));
                Assert.Equal(250, loaded.TrackOffsets["a|b"]);
                Assert.Equal("L", loaded.GetHotkey(HotkeyActions.ToggleOverlay).Key);
            }
            finally
            {
                AppPaths.OverrideRoot = null;
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Fact]
        public void CorruptSettingsFallBackToDefaults()
        {
            var dir = Path.Combine(Path.GetTempPath(), "slo-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            AppPaths.OverrideRoot = dir;
            try
            {
                var path = Path.Combine(dir, "settings.json");
                File.WriteAllText(path, "{ kaputt");
                var s = SettingsService.Load(path);
                Assert.Equal(DisplayMode.Karaoke, s.CurrentMode);
                Assert.Equal(3, s.Modes.Count);
            }
            finally
            {
                AppPaths.OverrideRoot = null;
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Fact]
        public void TokenStoreEncryptsAndDecrypts()
        {
            var path = Path.Combine(Path.GetTempPath(), "slo-token-" + Guid.NewGuid().ToString("N"));
            try
            {
                TokenStore.Save(new SpotifyTokens { AccessToken = "geheim123", RefreshToken = "r", ClientId = "c" }, path);
                var raw = File.ReadAllBytes(path);
                Assert.DoesNotContain("geheim123", Encoding.UTF8.GetString(raw));
                var t = TokenStore.Load(path);
                Assert.Equal("geheim123", t!.AccessToken);
            }
            finally { try { File.Delete(path); } catch { } }
        }

        [Fact]
        public void HotkeyKeyNamesResolve()
        {
            Assert.True(HotkeyService.TryGetVirtualKey("L", out var vk));
            Assert.Equal(0x4Cu, vk);
            Assert.False(HotkeyService.TryGetVirtualKey("KeinGültigerName", out _));
        }
    }

    public class UpdateTests
    {
        private const string Json = "{\"tag_name\":\"v1.0.9\",\"assets\":[{\"name\":\"SpotifyLyricsOverlay-1.0.9-portable.exe\",\"browser_download_url\":\"https://github.com/TexMex2363/x/p.exe\"},{\"name\":\"SpotifyLyricsOverlay-Setup-1.0.9.exe\",\"browser_download_url\":\"https://github.com/TexMex2363/x/s.exe\"}]}";

        [Fact]
        public void FindsNewerSetup()
        {
            using var d = System.Text.Json.JsonDocument.Parse(Json);
            var u = LyricsOverlay.Services.UpdateService.ParseRelease(d.RootElement, new Version(1, 0, 4));
            Assert.NotNull(u);
            Assert.Equal(new Version(1, 0, 9), u!.Version);
            Assert.EndsWith("s.exe", u.DownloadUrl);
        }

        [Fact]
        public void IgnoresSameOrOlder()
        {
            using var d = System.Text.Json.JsonDocument.Parse(Json);
            Assert.Null(LyricsOverlay.Services.UpdateService.ParseRelease(d.RootElement, new Version(1, 0, 9)));
        }
    }
}
