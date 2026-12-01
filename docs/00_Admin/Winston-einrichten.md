# Winston (KI) auf deinem PC einrichten

Dauert etwa 5 Minuten. Jeder im Team macht sich einen **eigenen** Schlüssel. Die Kosten laufen über
Niklas' Guthaben.

## Vorher

- Niklas hat dich in die Claude Console eingeladen. Nimm die Einladung in der E-Mail an.
- Disposio läuft bei dir schon, also ist `DISPOSIO_CONNECTION_STRING` eingerichtet
  (siehe [Team-Verbindung](Team-Verbindung.md)).
- Dein Code-Stand enthält Winston (`main` oder `main-developer-copy` ab 24.11.2026).

## 1. Schlüssel erstellen

1. <https://platform.claude.com/settings/keys> öffnen und anmelden.
2. Auf **Create key** klicken. Fragt das Fenster zuerst nach etwas anderem, **Somewhere else** oder
   **Continue with an API key** wählen.
3. So ausfüllen:
   - Name: `Disposio` und dein Vorname
   - **Scope:** Workspace **Disposio**
   - **Linked account:** du selbst
   - Ablauf (Expiration): Datum nach der Abschlusspräsentation. Das lässt sich später nicht mehr ändern.
4. Den Schlüssel **sofort kopieren**. Er beginnt mit `sk-ant-`.

## 2. Schlüssel in Windows eintragen

1. Windows-Taste drücken, **Umgebungsvariablen** eintippen und
   **Umgebungsvariablen für dieses Konto bearbeiten** öffnen.
2. Oben bei **Benutzervariablen** auf **Neu** klicken.
   - Name der Variablen: `ANTHROPIC_API_KEY`
   - Wert der Variablen: dein Schlüssel, ohne Anführungszeichen
3. Alle Fenster mit **OK** schließen.
4. Disposio und Visual Studio komplett schließen und neu öffnen.

## 3. Testen

1. In Disposio mit einem Konto mit der Rolle **Disponent** anmelden. Andere Rollen sehen Winston nicht.
2. Oben rechts auf **Winston** klicken.
3. Zum Beispiel fragen: „Welche Touren sind heute verspätet?“ Kommt eine Antwort, ist alles fertig.

## Wenn es nicht klappt

| Meldung oder Problem | Lösung |
|---|---|
| „Es fehlt der API-Schlüssel“ | Name der Variable genau prüfen, dann Disposio und Visual Studio neu starten. |
| „Der API-Schlüssel wurde abgelehnt“ | Schlüssel unvollständig kopiert, gelöscht oder abgelaufen. Neuen erstellen und eintragen. |
| „Das Guthaben … reicht nicht“ | Niklas Bescheid geben. |
| „Der API-Schlüssel darf dieses Modell nicht nutzen“ | Niklas Bescheid geben. |
| Kein Winston-Knopf | Du bist nicht als Disponent angemeldet, oder dein Code-Stand ist zu alt. |
| **Create key** fehlt oder ist grau | Niklas muss dich im Workspace „Disposio“ als **Workspace Developer** eintragen. |

## Regeln

- Den Schlüssel **nur** in die Windows-Variable kopieren. Nie in Code, Git, Chat oder Screenshots: Unser
  Repository ist öffentlich, und mit dem Schlüssel kann jeder auf Niklas' Kosten die KI benutzen.
- Nicht weitergeben. Wer Winston braucht, bekommt einen eigenen Schlüssel.
- Aus Versehen veröffentlicht? **Sofort** unter <https://platform.claude.com/settings/keys> löschen
  (drei Punkte, **Delete API key**) und Niklas Bescheid geben.
- Nur Testdaten verwenden. Was Winston für eine Antwort nachschlägt, geht an Anthropic.
