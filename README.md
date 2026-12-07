# Spotify Lyrics Overlay

Windows-Desktop-App (C# / .NET 8 / WPF), die die synchronisierten Songtexte der aktuellen
Spotify-Wiedergabe als frei positionierbares Overlay anzeigt.

- **Download:** Rechts unter „Releases“ das neueste `SpotifyLyricsOverlay-Setup-….exe` herunterladen.
- **Anleitung (Deutsch):** [docs/ANLEITUNG.md](docs/ANLEITUNG.md)

## Aufbau

```
src/LyricsOverlay/
  App.xaml(.cs)            Start, Einzelinstanz, Absturzbehandlung
  AppController.cs         Zentrale Steuerung
  Models/                  Einstellungen, Wiedergabe- und Lyrics-Modelle
  Services/
    Spotify/               OAuth PKCE, Web-API-Client, Sitzung/Token-Erneuerung
    Playback/              Wiedergabe-Monitor, Windows-Mediensteuerung (SMTC)
    Lyrics/                LRCLIB-Client, LRC-Parser, Cache/Import/Offsets
    HotkeyService, AutostartService, TrayIcon, SettingsService, TokenStore (DPAPI), Log
  Views/                   Overlay-Fenster, LyricsPresenter (3 Modi), Hauptfenster/Design-Editor
  Themes/Dark.xaml         Dunkles Design
tests/LyricsOverlay.Tests  xUnit-Tests (Parser, PKCE, API-Parsing, Einstellungen, Token-Verschlüsselung)
installer/setup.iss        Inno-Setup-Installationsprogramm
.github/workflows/build.yml  Build, Tests, .exe + Installer, Release
```

## Selbst bauen

Jeder Push auf `main` baut automatisch über GitHub Actions und veröffentlicht ein Release.
Lokal (Windows, .NET 8 SDK):

```
dotnet test
dotnet publish src/LyricsOverlay -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```
