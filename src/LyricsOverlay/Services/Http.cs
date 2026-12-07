using System;
using System.Net;
using System.Net.Http;

namespace LyricsOverlay.Services
{
    /// <summary>Gemeinsamer HttpClient (vermeidet Socket-Erschöpfung, respektiert System-Proxy).</summary>
    public static class Http
    {
        public const string UserAgent = "SpotifyLyricsOverlay/1.0 (private Windows-Desktop-App)";

        public static readonly HttpClient Client = Create();

        private static HttpClient Create()
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectTimeout = TimeSpan.FromSeconds(8)
            };
            var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            return c;
        }

        /// <summary>True, wenn die Ausnahme auf ein Netzwerkproblem (statt Programmfehler) hindeutet.</summary>
        public static bool IsNetworkError(Exception ex)
            => ex is HttpRequestException || ex is System.Net.Sockets.SocketException
               || ex is System.Threading.Tasks.TaskCanceledException || ex is TimeoutException
               || ex is System.IO.IOException;
    }
}
