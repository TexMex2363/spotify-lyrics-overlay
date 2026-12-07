using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LyricsOverlay.Services
{
    public sealed class SpotifyTokens
    {
        public string AccessToken { get; set; } = "";
        public string RefreshToken { get; set; } = "";
        public DateTime ExpiresAtUtc { get; set; }
        public string Scope { get; set; } = "";
        public string ClientId { get; set; } = "";

        [JsonIgnore]
        public bool IsExpiredSoon => DateTime.UtcNow.AddSeconds(60) >= ExpiresAtUtc;
    }

    /// <summary>
    /// Speichert Tokens verschlüsselt mit der Windows Data Protection API (DPAPI, Benutzerbereich).
    /// Nur derselbe Windows-Benutzer auf demselben PC kann die Datei entschlüsseln.
    /// </summary>
    public static class TokenStore
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SpotifyLyricsOverlay.v1");

        public static void Save(SpotifyTokens tokens, string? path = null)
        {
            path ??= AppPaths.TokenFile;
            var json = JsonSerializer.SerializeToUtf8Bytes(tokens);
            var enc = Dpapi.Protect(json, Entropy);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, enc);
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }

        public static SpotifyTokens? Load(string? path = null)
        {
            path ??= AppPaths.TokenFile;
            try
            {
                if (!File.Exists(path)) return null;
                var dec = Dpapi.Unprotect(File.ReadAllBytes(path), Entropy);
                return JsonSerializer.Deserialize<SpotifyTokens>(dec);
            }
            catch (Exception ex)
            {
                Log.Warn("Gespeicherte Spotify-Anmeldung konnte nicht gelesen werden.", ex);
                return null;
            }
        }

        public static void Delete(string? path = null)
        {
            path ??= AppPaths.TokenFile;
            try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) { Log.Warn("Token-Datei konnte nicht gelöscht werden.", ex); }
        }
    }

    internal static class Dpapi
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DATA_BLOB
        {
            public int cbData;
            public IntPtr pbData;
        }

        private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string? szDataDescr, ref DATA_BLOB pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, ref DATA_BLOB pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static byte[] Protect(byte[] data, byte[] entropy) => Run(data, entropy, true);
        public static byte[] Unprotect(byte[] data, byte[] entropy) => Run(data, entropy, false);

        private static byte[] Run(byte[] data, byte[] entropy, bool protect)
        {
            var hData = GCHandle.Alloc(data, GCHandleType.Pinned);
            var hEnt = GCHandle.Alloc(entropy, GCHandleType.Pinned);
            var output = new DATA_BLOB();
            try
            {
                var input = new DATA_BLOB { cbData = data.Length, pbData = hData.AddrOfPinnedObject() };
                var ent = new DATA_BLOB { cbData = entropy.Length, pbData = hEnt.AddrOfPinnedObject() };
                bool ok = protect
                    ? CryptProtectData(ref input, "SpotifyLyricsOverlay", ref ent, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output)
                    : CryptUnprotectData(ref input, IntPtr.Zero, ref ent, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output);
                if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally
            {
                if (output.pbData != IntPtr.Zero) LocalFree(output.pbData);
                hData.Free();
                hEnt.Free();
            }
        }
    }
}
