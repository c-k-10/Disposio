-- 025_benachrichtigung_einstellung.sql – Vorlaufzeiten der Benachrichtigungen pro Person (US-10 #209)
-- Manuell im Neon SQL Editor ausführen, NACH 023 und 024. Kann mehrfach ausgeführt werden.
--
-- public.benachrichtigung_einstellung: wie früh eine Person an Dokumente und Wartungen erinnert werden möchte.
-- Ohne Zeile gelten die Voreinstellungen der App (30 Tage, 14 Tage, 1.000 km). Einstellen im Fenster
-- „Einstellungen“ → Benachrichtigungen.
--
-- Die Benachrichtigungen selbst entstehen weiter einmal je Firma, und zwar mit der größten erlaubten Vorlaufzeit.
-- Beim Laden zeigt die App jeder Person nur die, die in ihre eigene Vorlaufzeit fallen. Dafür merkt sich
-- public.benachrichtigung das Fälligkeitsdatum und bei Wartungen die restlichen Kilometer.

CREATE TABLE IF NOT EXISTS public.benachrichtigung_einstellung (
    benutzer_id   bigint      PRIMARY KEY REFERENCES public.benutzer (benutzer_id) ON DELETE CASCADE,
    dokument_tage integer     NOT NULL,
    wartung_tage  integer     NOT NULL,
    wartung_km    integer     NOT NULL,
    geaendert_am  timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT benachrichtigung_einstellung_dokument_ck CHECK (dokument_tage BETWEEN 1 AND 90),
    CONSTRAINT benachrichtigung_einstellung_wartung_ck  CHECK (wartung_tage BETWEEN 1 AND 60),
    CONSTRAINT benachrichtigung_einstellung_km_ck       CHECK (wartung_km BETWEEN 100 AND 5000)
);

ALTER TABLE public.benachrichtigung ADD COLUMN IF NOT EXISTS faellig_am date NULL;
ALTER TABLE public.benachrichtigung ADD COLUMN IF NOT EXISTS rest_km integer NULL;
