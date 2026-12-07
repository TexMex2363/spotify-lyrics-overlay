using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LyricsOverlay.Services.Spotify
{
    public sealed class SpotifyAuthException : Exception
    {
        public bool InvalidGrant { get; }
        public SpotifyAuthException(string message, bool invalidGrant = false, Exception? inner = null) : base(message, inner)
        {
            InvalidGrant = invalidGrant;
        }
    }

    /// <summary>
    /// Spotify-Anmeldung per "Authorization Code with PKCE" – geeignet für Desktop-Apps ohne Client-Secret.
    /// Die Rückleitung landet auf einem kleinen lokalen Listener (http://127.0.0.1:PORT/callback).
    /// </summary>
    public static class SpotifyAuth
    {
        public const string Scopes = "user-read-currently-playing user-read-playback-state";
        private const string AuthorizeUrl = "https://accounts.spotify.com/authorize";
        private const string TokenUrl = "https://accounts.spotify.com/api/token";

        public static string RedirectUri(int port) => $"http://127.0.0.1:{port}/callback";

        // ---------- PKCE ----------

        public static string CreateCodeVerifier()
        {
            var bytes = RandomNumberGenerator.GetBytes(64);
            return Base64Url(bytes); // 86 Zeichen, erlaubt sind 43–128
        }

        public static string CreateCodeChallenge(string verifier)
        {
            var hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
            return Base64Url(hash);
        }

        public static string Base64Url(byte[] data)
            => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        public static string BuildAuthorizeUrl(string clientId, string redirectUri, string challenge, string state)
        {
            var q = new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["response_type"] = "code",
                ["redirect_uri"] = redirectUri,
                ["code_challenge_method"] = "S256",
                ["code_challenge"] = challenge,
                ["scope"] = Scopes,
                ["state"] = state
            };
            var sb = new StringBuilder(AuthorizeUrl).Append('?');
            bool first = true;
            foreach (var kv in q)
            {
                if (!first) sb.Append('&');
                first = false;
                sb.Append(Uri.EscapeDataString(kv.Key)).Append('=').Append(Uri.EscapeDataString(kv.Value));
            }
            return sb.ToString();
        }

        // ---------- Login ----------

        /// <summary>Öffnet den Browser, wartet auf die Rückleitung und tauscht den Code gegen Tokens.</summary>
        public static async Task<SpotifyTokens> LoginAsync(string clientId, int port, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(clientId))
                throw new SpotifyAuthException("Bitte zuerst die Spotify Client ID eintragen.");

            var verifier = CreateCodeVerifier();
            var challenge = CreateCodeChallenge(verifier);
            var state = Base64Url(RandomNumberGenerator.GetBytes(16));
            var redirect = RedirectUri(port);

            TcpListener listener;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
            }
            catch (SocketException ex)
            {
                throw new SpotifyAuthException(
                    $"Port {port} ist bereits belegt. Bitte in den Einstellungen einen anderen Port wählen " +
                    "und die Redirect-URI im Spotify-Dashboard entsprechend anpassen.", false, ex);
            }

            try
            {
                var url = BuildAuthorizeUrl(clientId.Trim(), redirect, challenge, state);
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromMinutes(5));

                string code = await WaitForCodeAsync(listener, state, timeout.Token).ConfigureAwait(false);
                return await ExchangeCodeAsync(clientId.Trim(), code, redirect, verifier, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new SpotifyAuthException("Die Anmeldung wurde nicht innerhalb von 5 Minuten abgeschlossen.");
            }
            finally
            {
                try { listener.Stop(); } catch { }
            }
        }

        private static async Task<string> WaitForCodeAsync(TcpListener listener, string expectedState, CancellationToken ct)
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                using var stream = client.GetStream();
                // Browser öffnen teils "Vorab-Verbindungen" ohne Anfrage – diese nach kurzer Zeit verwerfen.
                string requestLine;
                using (var perConn = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    perConn.CancelAfter(TimeSpan.FromSeconds(4));
                    try
                    {
                        requestLine = await ReadRequestLineAsync(stream, perConn.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        continue;
                    }
                    catch (IOException)
                    {
                        continue;
                    }
                }
                if (string.IsNullOrEmpty(requestLine)) continue;
                // Beispiel: "GET /callback?code=...&state=... HTTP/1.1"
                var parts = requestLine.Split(' ');
                if (parts.Length < 2 || !parts[1].StartsWith("/callback", StringComparison.Ordinal))
                {
                    await RespondAsync(stream, 404, "Nicht gefunden", "").ConfigureAwait(false);
                    continue;
                }

                var query = ParseQuery(parts[1]);
                query.TryGetValue("state", out var state);
                if (query.TryGetValue("error", out var error))
                {
                    await RespondAsync(stream, 200, "Anmeldung abgebrochen",
                        "Die Spotify-Anmeldung wurde abgebrochen. Du kannst dieses Fenster schließen.").ConfigureAwait(false);
                    throw new SpotifyAuthException(error == "access_denied"
                        ? "Du hast den Zugriff in Spotify abgelehnt."
                        : "Spotify hat die Anmeldung abgelehnt: " + error);
                }
                if (state != expectedState || !query.TryGetValue("code", out var code) || string.IsNullOrEmpty(code))
                {
                    await RespondAsync(stream, 400, "Ungültige Anfrage",
                        "Die Antwort passte nicht zur Anmeldung. Bitte in der App erneut auf „Verbinden“ klicken.").ConfigureAwait(false);
                    throw new SpotifyAuthException("Ungültige Antwort von Spotify (state stimmt nicht überein).");
                }

                await RespondAsync(stream, 200, "Verbunden",
                    "Spotify Lyrics Overlay ist jetzt mit deinem Spotify-Konto verbunden. Du kannst dieses Fenster schließen.").ConfigureAwait(false);
                return code;
            }
        }

        private static async Task<string> ReadRequestLineAsync(NetworkStream stream, CancellationToken ct)
        {
            var buffer = new byte[8192];
            var sb = new StringBuilder();
            while (sb.Length < 16384)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (n <= 0) break;
                sb.Append(Encoding.ASCII.GetString(buffer, 0, n));
                var s = sb.ToString();
                if (s.Contains("\r\n\r\n") || s.Contains("\n\n")) break;
            }
            var text = sb.ToString();
            int idx = text.IndexOf('\n');
            return (idx >= 0 ? text.Substring(0, idx) : text).Trim();
        }

        internal static Dictionary<string, string> ParseQuery(string pathAndQuery)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            int q = pathAndQuery.IndexOf('?');
            if (q < 0) return result;
            foreach (var pair in pathAndQuery.Substring(q + 1).Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                var k = Uri.UnescapeDataString((eq >= 0 ? pair.Substring(0, eq) : pair).Replace('+', ' '));
                var v = eq >= 0 ? Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' ')) : "";
                result[k] = v;
            }
            return result;
        }

        private static async Task RespondAsync(NetworkStream stream, int status, string title, string message)
        {
            var html = $@"<!DOCTYPE html><html lang=""de""><head><meta charset=""utf-8""><title>{WebUtility.HtmlEncode(title)}</title>
<style>body{{background:#121212;color:#fff;font-family:Segoe UI,sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;margin:0}}
.card{{background:#1e1e1e;border-radius:16px;padding:32px 40px;max-width:480px;text-align:center}}h1{{color:#1ed760;font-size:22px}}p{{color:#b3b3b3}}</style></head>
<body><div class=""card""><h1>{WebUtility.HtmlEncode(title)}</h1><p>{WebUtility.HtmlEncode(message)}</p></div></body></html>";
            var body = Encoding.UTF8.GetBytes(html);
            var header = $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
            var h = Encoding.ASCII.GetBytes(header);
            try
            {
                await stream.WriteAsync(h).ConfigureAwait(false);
                await stream.WriteAsync(body).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch (IOException) { }
        }

        // ---------- Token-Endpunkt ----------

        public static Task<SpotifyTokens> ExchangeCodeAsync(string clientId, string code, string redirectUri, string verifier, CancellationToken ct)
            => PostTokenAsync(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["client_id"] = clientId,
                ["code_verifier"] = verifier
            }, clientId, null, ct);

        public static Task<SpotifyTokens> RefreshAsync(string clientId, string refreshToken, CancellationToken ct)
            => PostTokenAsync(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
                ["client_id"] = clientId
            }, clientId, refreshToken, ct);

        private static async Task<SpotifyTokens> PostTokenAsync(Dictionary<string, string> form, string clientId, string? oldRefresh, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, TokenUrl) { Content = new FormUrlEncodedContent(form) };
            using var resp = await Http.Client.SendAsync(req, ct).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                string err = "", desc = "";
                try
                {
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? "";
                    if (doc.RootElement.TryGetProperty("error_description", out var d)) desc = d.GetString() ?? "";
                }
                catch { }
                bool invalidGrant = err == "invalid_grant";
                string msg = err switch
                {
                    "invalid_client" => "Die Client ID ist ungültig. Bitte im Spotify-Dashboard prüfen.",
                    "invalid_grant" => "Die Spotify-Anmeldung ist abgelaufen oder wurde widerrufen. Bitte neu verbinden.",
                    _ => $"Spotify-Anmeldung fehlgeschlagen ({(int)resp.StatusCode} {err} {desc}).".Trim()
                };
                if (desc.Contains("redirect", StringComparison.OrdinalIgnoreCase))
                    msg = "Die Redirect-URI stimmt nicht mit dem Spotify-Dashboard überein: " + desc;
                throw new SpotifyAuthException(msg, invalidGrant);
            }

            using var ok = JsonDocument.Parse(json);
            var root = ok.RootElement;
            var tokens = new SpotifyTokens
            {
                AccessToken = root.GetProperty("access_token").GetString() ?? "",
                RefreshToken = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() ?? oldRefresh ?? "" : oldRefresh ?? "",
                ExpiresAtUtc = DateTime.UtcNow.AddSeconds(root.TryGetProperty("expires_in", out var ex) ? ex.GetInt32() : 3600),
                Scope = root.TryGetProperty("scope", out var sc) ? sc.GetString() ?? "" : "",
                ClientId = clientId
            };
            return tokens;
        }
    }
}
