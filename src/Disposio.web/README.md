# Disposio.web

Öffentliche Webseite von Disposio – reines HTML, CSS und JavaScript, ohne Build-Schritt.

```
Disposio.web/
├── index.html        Startseite mit App-Download
├── anmelden.html     Formular „Sendung anmelden“ für Kunden der Speditionen
├── css/style.css     Farben wie in der Desktop-App (Themes/FirmenStil.xaml)
├── js/config.js      Download-Link und Adresse der Neon Function
├── js/anmelden.js    Prüfung und Versand des Formulars
└── assets/logo.png
```

## Lokal ansehen

`index.html` per Doppelklick im Browser öffnen – oder in VS Code mit der Erweiterung „Live Server“.

Formular mit Speditions-Link testen: `anmelden.html?firma=demo-spedition`

## So kommt eine Sendung in die App

```
anmelden.html  →  neon-function/functions/sendung.ts  →  Tabellen kunde + auftrag  →  D02 in der App
```

- Beim Öffnen lädt das Formular die Speditionen (GET auf die Funktion) und zeigt sie im Auswahlfeld.
  Gesperrte Firmen (`status = 'Inaktiv'`) erscheinen nicht.
- Ein Link mit `?firma=<anmelde_code>` wählt die Spedition schon vor (Codes: `SELECT firmenname, anmelde_code FROM public.unternehmen;`).
- Web-Sendungen bekommen den Status **Angefragt** und erscheinen in D02 am **Abholtag**.
- Gibt es in der Firma schon einen Kunden mit derselben E-Mail, wird er verwendet, sonst wird ein neuer Kunde angelegt
  (Adresse = Abholadresse, kann in der App korrigiert werden).

## Einrichten

1. `009_web_anmeldung.sql` einmal im Neon SQL Editor ausführen (ist schon erledigt).
2. Funktion veröffentlichen, im Ordner `neon-function`:
   `neon functions deploy sendung --src functions/sendung.ts`
3. Adresse prüfen mit `neon functions get sendung` und in `js/config.js` bei `sendungApiUrl` eintragen.

Solange `sendungApiUrl` leer ist, läuft das Formular im **Demo-Modus**: Es wird nichts gesendet,
die Daten erscheinen in der Browser-Konsole (F12).

In diesen Ordner gehören **keine Geheimnisse** (Passwörter, Datenbank-Zugangsdaten) – jeder Besucher kann alles lesen.

## Gestaltung und Prüfung

Die Website verwendet die Farben und 4-px-Radien aus `Themes/FirmenStil.xaml`
(Anthrazit `#12161C`, Flächen `#1B2129`, Eisblau `#A9C4E4`).
Die Kundenanmeldung kombiniert einen großzügigen Einstieg mit sechs direkt
anspringbaren Formularabschnitten. Auf kleinen Displays steht die Navigation
über dem Formular; auf großen bleibt sie seitlich sichtbar.

Keine neuen Bibliotheken oder externen Schriftarten. Die Formularfelder,
Validierungsregeln, JSON-Nutzdaten und API-Konfiguration bleiben unverändert.
Tastaturfokus, Sprunglinks und reduzierte Bewegung werden berücksichtigt.

Geprüft am 17.11.2026 in Chrome: beide Seiten bei 320, 390, 768, 1024 und
1440 Pixel Breite, Formular-Vorauswahl, Pflichtfeldfehler und Fehlerfokus,
Kühlgut, Zeitfenster, simuliertes Absenden mit Auftragsnummer und Reset,
Server-/Netzwerkfehler und leere Speditionsliste. API-Anfragen wurden im Test
abgefangen; es wurden keine echten Sendungen angelegt. Desktop- und
Mobilansicht zusätzlich visuell geprüft. Safari/Firefox und der echte
Serverversand wurden nicht geprüft.

## Online mit Team-Passwort

Adresse: <https://disposio.netlify.app> (Netlify-Projekt `disposio`, Konto von Niklas).
Vor der ganzen Seite fragt `netlify/edge-functions/passwort.js` nach dem Team-Passwort. Der Benutzername ist egal.

Das Passwort steht nur bei Netlify, **nie im Repository**: Manage → Keys and secrets → Add a key →
`WEBSITE_PW`, mindestens 12 Zeichen. Fehlt es, bleibt die Seite zu.

Hochladen, auch nach jeder Änderung am Passwort, im Ordner `src/Disposio.web`:

```powershell
npx netlify-cli deploy --prod --no-build --dir . --site 0ffa57cc-12a2-4139-92dd-474543d6f103
```

Nicht geschützt sind die Download-Seite (nötig für Updates) und die Neon Function `sendung`.
Bitte nur erfundene Daten eintragen: Die Seite hat noch kein Impressum und keine Datenschutzerklärung.
