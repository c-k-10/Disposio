-- Einmalige additive Migration: behobene Schäden für die Fahrzeughistorie (US-06, #190).
-- Das Programm führt diese Schemaänderung NICHT beim Start aus. Bitte einmal im Neon SQL Editor ausführen,
-- BEVOR jemand die neue App-Version startet: D15/L03 und F08 schreiben behoben_von_benutzer_id beim Speichern mit.
--
-- behoben_am              → wann der Schaden auf einen erledigten Status gesetzt wurde
-- behoben_von_benutzer_id → wer das war (setzt die App; die Fahrer-App/API schreibt es nicht)
--
-- Der Trigger setzt behoben_am selbst, egal von wo der Status geändert wird (D15, L03, F08 oder künftig die API):
--   Status wird erledigt          → behoben_am = jetzt (behoben_von_benutzer_id wie von der App übergeben)
--   Status bleibt erledigt        → beide Werte bleiben wie bisher (z. B. wenn nur die Notiz geändert wird)
--   Status ist nicht (mehr) erledigt → beide Werte leer (Schaden wieder geöffnet)
-- „Erledigt“ wie überall in der App: Status enthält erledigt, abgeschlossen, geschlossen oder repariert.
-- Schäden, die schon vor dieser Migration erledigt waren, haben kein behoben_am. Die Historie zeigt sie trotzdem,
-- mit dem Hinweis, dass das Datum vor der Einführung nicht erfasst wurde.
BEGIN;

ALTER TABLE public.schadensmeldung
    ADD COLUMN IF NOT EXISTS behoben_am timestamp with time zone,
    ADD COLUMN IF NOT EXISTS behoben_von_benutzer_id bigint REFERENCES public.benutzer (benutzer_id);

COMMENT ON COLUMN public.schadensmeldung.behoben_am IS
    'Wann der Schaden auf einen erledigten Status gesetzt wurde (Trigger). Leer = offen oder vor Migration 022 erledigt.';
COMMENT ON COLUMN public.schadensmeldung.behoben_von_benutzer_id IS
    'Konto, das den Schaden als erledigt gespeichert hat. Leer = unbekannt.';

CREATE OR REPLACE FUNCTION public.schadensmeldung_behoben_setzen()
RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    jetzt_erledigt  boolean := lower(COALESCE(NEW.status, '')) SIMILAR TO '%(erledigt|abgeschlossen|geschlossen|repariert)%';
    vorher_erledigt boolean := TG_OP = 'UPDATE'
                               AND lower(COALESCE(OLD.status, '')) SIMILAR TO '%(erledigt|abgeschlossen|geschlossen|repariert)%';
BEGIN
    IF NOT jetzt_erledigt THEN
        NEW.behoben_am := NULL;
        NEW.behoben_von_benutzer_id := NULL;
    ELSIF vorher_erledigt THEN
        NEW.behoben_am := OLD.behoben_am;
        NEW.behoben_von_benutzer_id := OLD.behoben_von_benutzer_id;
    ELSE
        NEW.behoben_am := now();
    END IF;
    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS schadensmeldung_behoben ON public.schadensmeldung;
CREATE TRIGGER schadensmeldung_behoben
    BEFORE INSERT OR UPDATE ON public.schadensmeldung
    FOR EACH ROW EXECUTE FUNCTION public.schadensmeldung_behoben_setzen();

CREATE INDEX IF NOT EXISTS schadensmeldung_fahrzeug_behoben_idx
    ON public.schadensmeldung (fahrzeug_id, behoben_am DESC);

COMMIT;
