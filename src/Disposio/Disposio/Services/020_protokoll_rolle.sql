-- Einmalige additive Migration: Rolle je Eintrag im Aktionsprotokoll (US-17, #222).
-- Das Programm führt diese Schemaänderung NICHT beim Start aus. Bitte einmal im Neon SQL Editor ausführen,
-- BEVOR jemand die neue App-Version startet: Die App schreibt die Spalte bei jeder Speicherung mit.
--
-- Ein Konto kann mehrere Rollen haben, und der Abteilungsleiter arbeitet auch in den Disponenten-Ansichten (#220).
-- benutzer_id sagt, WER etwas getan hat, rolle sagt, IN WELCHER ROLLE (z. B. „Abteilungsleiter“ in D02).
-- Gespeichert wird public.rolle.bezeichnung zum Zeitpunkt der Aktion, nicht als Fremdschlüssel: Wird eine
-- Rolle später entzogen, bleibt der Protokolleintrag unverändert.
-- Leer bei älteren Einträgen, beim Admin-Zugang, in der Entwicklungsansicht, bei Webseite und Fahrer-App.
BEGIN;

ALTER TABLE public.aktionsprotokoll
    ADD COLUMN IF NOT EXISTS rolle varchar(100);

COMMENT ON COLUMN public.aktionsprotokoll.rolle IS
    'Rolle, in der das Konto die Aktion ausgeführt hat (Bezeichnung aus public.rolle). Leer = ohne Firmenrolle.';

COMMIT;
