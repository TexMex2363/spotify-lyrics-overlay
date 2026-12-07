# Spotify Lyrics Overlay – Installations- und Einrichtungsanleitung

Spotify Lyrics Overlay zeigt die Songtexte deiner aktuellen Spotify-Wiedergabe als frei
verschiebbares Overlay auf dem Desktop an – synchron zur Musik, in drei Anzeige-Modi.

---

## 1. Installation

1. Lade die Datei **SpotifyLyricsOverlay-Setup-x.y.z.exe** herunter (GitHub → dein Repository →
   rechts „Releases“ → neueste Version → unter „Assets“).
2. Doppelklick auf die Datei.
   - Falls Windows „Der Computer wurde durch Windows geschützt“ meldet: auf **Weitere Informationen**
     → **Trotzdem ausführen** klicken. (Die Meldung erscheint bei selbst gebauten Programmen ohne
     kostenpflichtiges Code-Signatur-Zertifikat.)
3. Im Installationsassistenten optional „Desktop-Verknüpfung“ und „Automatisch mit Windows starten“ wählen.
4. Fertig. Es werden **keine Administratorrechte**, kein Python und kein Visual Studio benötigt.

Alternativ gibt es eine **portable .exe**, die ohne Installation direkt gestartet werden kann.

---

## 2. Spotify einmalig einrichten (ca. 3 Minuten)

Spotify erlaubt den Zugriff auf die aktuell laufende Wiedergabe nur über eine eigene „Entwickler-App“.
Die legst du einmalig kostenlos an. Dafür wird ein **Spotify-Premium-Konto** benötigt (Spotify-Regel
seit Februar 2026 für Entwickler-Apps).

1. Öffne <https://developer.spotify.com/dashboard> und melde dich mit deinem Spotify-Konto an.
   Beim ersten Mal musst du ggf. den Entwickler-Bedingungen zustimmen und deine E-Mail bestätigen.
2. Klicke auf **Create app**.
   - **App name:** z. B. `Lyrics Overlay`
   - **App description:** z. B. `Privates Lyrics-Overlay`
   - **Redirect URIs:** genau `http://127.0.0.1:5543/callback` eintragen und auf **Add** klicken
     (die Adresse steht auch im Programm unter „Spotify-Verbindung“ mit Kopier-Knopf).
   - Bei „Which API/SDKs are you planning to use?“ **Web API** ankreuzen.
   - Bedingungen akzeptieren → **Save**.
3. In der neuen App auf **Settings** gehen und die **Client ID** kopieren.
4. Im Programm: **Spotify-Verbindung** → Client ID einfügen → **Mit Spotify verbinden**.
5. Dein Browser öffnet sich. Melde dich an und klicke auf **Zustimmen**. Danach erscheint „Verbunden“ –
   das Browserfenster kannst du schließen.

Die Anmeldung wird verschlüsselt (Windows-Datenschutz-API) gespeichert und bei jedem Start automatisch
wiederhergestellt. Ein „Client Secret“ wird **nicht** benötigt.

> **Ohne Web API:** Unter „Spotify-Verbindung → Quelle“ kannst du „Nur Windows-Mediensteuerung“ wählen.
> Dann liest das Programm den Song direkt aus der Spotify-Desktop-App – ohne Anmeldung, aber ohne
> Albumcover und mit etwas ungenauerer Position. Im Modus „Automatisch“ springt diese Quelle ein,
> wenn die Web API gerade nicht erreichbar ist.

---

## 3. Bedienung

| Aktion | Wie |
|---|---|
| Overlay verschieben | Mit der linken Maustaste ziehen |
| Größe ändern | An den Rändern bzw. Ecken des Overlays ziehen |
| Menü | Rechtsklick auf das Overlay |
| Einstellungen | Doppelklick aufs Overlay, Tray-Symbol oder **Strg + Alt + S** |
| Overlay ein/aus | **Strg + Alt + L** oder Linksklick aufs Tray-Symbol |
| Modus wechseln | **Strg + Alt + M** |
| Overlay pausieren | **Strg + Alt + H** |
| Durchklicken ein/aus | **Strg + Alt + D** |

Alle Tastenkombinationen lassen sich unter „Tastenkombinationen“ ändern.

**Durchklickbar:** Ist „Durchklicken“ aktiv, gehen Mausklicks an das Programm hinter dem Overlay
(z. B. ein Spiel). Das Overlay reagiert dann nicht mehr auf die Maus – zum Aufheben **Strg + Alt + D**
drücken oder im Tray-Menü „Durchklickbar“ abwählen.

**Spiele:** Das Overlay erscheint über Spielen im Modus „Randloses Fenster“ / „Vollbild (Fenster)“.
Im *exklusiven* Vollbildmodus kann Windows grundsätzlich kein anderes Fenster darüber anzeigen.

### Die drei Modi

- **Minimal** – nur die aktuelle Zeile, klein, Hintergrund standardmäßig transparent. Ideal fürs Gaming.
- **Karaoke** – aktuelle Zeile farbig, gesungene dezent, kommende darunter, sanftes Scrollen.
  Anzahl sichtbarer Zeilen einstellbar.
- **Normal** – viele Zeilen gleichzeitig, aktuelle Zeile optional hervorgehoben.

Jeder Modus speichert sein eigenes Design, seine eigene Position und Größe.

### Design-Editor

Unter **Overlay-Design** stellst du für jeden Modus Schriftart, -größe, -stärke, Farben, Hintergrund
und Transparenz, Zeilenabstand, Ausrichtung, Eckenradius, Schatten, Animationen sowie Fenstergröße und
-position ein. Die Vorschau rechts zeigt Änderungen sofort; bearbeitest du den aktiven Modus, ändert
sich auch das Overlay live.

---

## 4. Songtexte

- Die Texte kommen aus **LRCLIB** (<https://lrclib.net>), einer offenen, kostenlosen Lyrics-Datenbank.
  Synchronisierte Texte werden bevorzugt; gibt es keine, werden normale Texte angezeigt und
  proportional zum Songfortschritt gescrollt.
- Gefundene Texte werden zwischengespeichert (schneller, weniger Anfragen, funktioniert auch offline).
- **Text läuft vor oder nach?** Rechtsklick aufs Overlay → „Synchronisation korrigieren“ oder unter
  „Lyrics-Einstellungen“. Die Korrektur wird pro Song gespeichert; zusätzlich gibt es eine globale Korrektur.
- **Kein Text gefunden?** Rechtsklick → „LRC-/TXT-Datei importieren …“, während der Song läuft.
  Die Datei wird diesem Song dauerhaft zugeordnet. LRC-Dateien mit Zeitstempeln laufen synchron mit,
  TXT-Dateien werden als normaler Text angezeigt.

---

## 5. Autostart

Unter **Autostart** → „Mit Windows starten“. Beim Hochfahren startet das Programm im Hintergrund
(Symbol im Infobereich unten rechts, ggf. unter dem Pfeil `^`) und stellt Spotify-Verbindung, Position,
Größe und Anzeigemodus wieder her. Mit „Beim Autostart nur das Overlay zeigen“ bleibt das
Einstellungsfenster geschlossen.

---

## 6. Probleme lösen

| Problem | Lösung |
|---|---|
| „Nicht eingerichtet“ | Client ID unter „Spotify-Verbindung“ eintragen. |
| Browser meldet „INVALID_CLIENT: Invalid redirect URI“ | Im Spotify-Dashboard muss die Redirect URI **genau** `http://127.0.0.1:5543/callback` lauten (nicht `localhost`). |
| „Spotify verweigert den Zugriff“ (403) | Die App muss mit einem Premium-Konto angelegt sein. Nutzt du ein anderes Spotify-Konto als das, mit dem du die App angelegt hast, trage es im Dashboard unter „User Management“ ein. |
| „Port belegt“ | Unter „Spotify-Verbindung“ einen anderen Port eintragen und die Redirect URI im Dashboard anpassen. |
| „Spotify ist nicht geöffnet“ / „Nichts wird abgespielt“ | Spotify starten und einen Song abspielen – das Overlay reagiert automatisch. |
| „Keine Internetverbindung“ | Das Programm versucht es selbstständig weiter, sobald die Verbindung zurück ist. |
| Tastenkombination funktioniert nicht | Sie ist vermutlich von einem anderen Programm belegt – unter „Tastenkombinationen“ ändern. |
| Overlay nicht mehr zu sehen | Tray-Symbol → „Overlay einblenden“ oder Strg + Alt + L. Liegt es außerhalb des Bildschirms, wird es beim nächsten Einblenden automatisch zentriert. |

Nach einem Absturz startet Windows das Programm automatisch neu. Ein Protokoll liegt unter
`%LOCALAPPDATA%\SpotifyLyricsOverlay\logs\app.log` (im Programm: Allgemein → „Protokoll öffnen“).

### Gespeicherte Daten

- Einstellungen und importierte Songtexte: `%APPDATA%\SpotifyLyricsOverlay`
- Anmeldung (verschlüsselt), Zwischenspeicher, Protokoll: `%LOCALAPPDATA%\SpotifyLyricsOverlay`

### Deinstallation

Windows-Einstellungen → Apps → „Spotify Lyrics Overlay“ → Deinstallieren. Der Autostart-Eintrag wird
dabei entfernt. Die Datenordner oben kannst du bei Bedarf von Hand löschen.
