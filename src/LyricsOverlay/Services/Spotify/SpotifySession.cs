using System;
using System.Threading;
using System.Threading.Tasks;

namespace LyricsOverlay.Services.Spotify
{
    /// <summary>Verwaltet die Anmeldung: Tokens laden, erneuern, speichern und widerrufen.</summary>
    public sealed class SpotifySession
    {
        private readonly SettingsService _settings;
        private readonly SemaphoreSlim _refreshLock = new(1, 1);
        private SpotifyTokens? _tokens;

        public event Action? LoginStateChanged;

        public SpotifySession(SettingsService settings)
        {
            _settings = settings;
            var t = TokenStore.Load();
            if (t != null && !string.IsNullOrEmpty(t.RefreshToken) && t.ClientId == ClientId) _tokens = t;
        }

        private string ClientId => (_settings.Settings.SpotifyClientId ?? "").Trim();

        public bool HasClientId => ClientId.Length > 0;

        public bool IsLoggedIn => _tokens != null && !string.IsNullOrEmpty(_tokens.RefreshToken) && _tokens.ClientId == ClientId;

        public async Task LoginAsync(CancellationToken ct)
        {
            var tokens = await SpotifyAuth.LoginAsync(ClientId, _settings.Settings.RedirectPort, ct).ConfigureAwait(false);
            _tokens = tokens;
            TokenStore.Save(tokens);
            Log.Info("Spotify-Anmeldung erfolgreich.");
            LoginStateChanged?.Invoke();
        }

        public void Logout()
        {
            _tokens = null;
            TokenStore.Delete();
            Log.Info("Spotify-Abmeldung.");
            LoginStateChanged?.Invoke();
        }

        /// <summary>Liefert ein gültiges Access-Token (erneuert es bei Bedarf). Null, wenn nicht angemeldet.</summary>
        public async Task<string?> GetAccessTokenAsync(CancellationToken ct, bool forceRefresh = false)
        {
            var t = _tokens;
            if (t == null || !IsLoggedIn) return null;
            if (!forceRefresh && !t.IsExpiredSoon) return t.AccessToken;

            await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                t = _tokens;
                if (t == null) return null;
                if (!forceRefresh && !t.IsExpiredSoon) return t.AccessToken;
                try
                {
                    var fresh = await SpotifyAuth.RefreshAsync(t.ClientId, t.RefreshToken, ct).ConfigureAwait(false);
                    _tokens = fresh;
                    TokenStore.Save(fresh);
                    return fresh.AccessToken;
                }
                catch (SpotifyAuthException ex) when (ex.InvalidGrant)
                {
                    Log.Warn("Refresh-Token ungültig – Abmeldung.", ex);
                    Logout();
                    return null;
                }
            }
            finally
            {
                _refreshLock.Release();
            }
        }
    }
}
