-- 023_benachrichtigung.sql – Benachrichtigungen in der Desktop-App (US-10 #208–#212)
-- Manuell im Neon SQL Editor ausführen. Kann mehrfach ausgeführt werden.
--
-- public.benachrichtigung: eine Zeile je Ursache und Stufe (z. B. „Dokument 12 läuft bald ab“ und später
-- „Dokument 12 ist abgelaufen“). Der schluessel ist je Firma eindeutig, so entsteht jede Meldung nur einmal.
-- erledigt_am setzt die App automatisch, sobald die Ursache weg ist (Dokument verlängert, Schaden behoben …).
-- bereich: 'Fuhrpark' (Fuhrparkmanager; Abteilungsleiter nur mit seiner abteilung_id) oder 'Disposition'.
--
-- public.benachrichtigung_gelesen: „gelesen“ gilt pro Person.

CREATE TABLE IF NOT EXISTS public.benachrichtigung (
    benachrichtigung_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    unternehmen_id      bigint       NOT NULL REFERENCES public.unternehmen (unternehmen_id) ON DELETE CASCADE,
    bereich             varchar(20)  NOT NULL,
    abteilung_id        bigint       NULL REFERENCES public.abteilung (abteilung_id) ON DELETE SET NULL,
    art                 varchar(30)  NOT NULL,
    stufe               varchar(20)  NOT NULL,
    schluessel          varchar(150) NOT NULL,
    titel               varchar(300) NOT NULL,
    text                varchar(500) NULL,
    ziel_ansicht        varchar(10)  NULL,
    ziel_parameter      varchar(100) NULL,
    kritisch            boolean      NOT NULL DEFAULT false,
    erstellt_am         timestamptz  NOT NULL DEFAULT now(),
    erledigt_am         timestamptz  NULL,
    CONSTRAINT benachrichtigung_bereich_ck CHECK (bereich IN ('Fuhrpark', 'Disposition')),
    CONSTRAINT benachrichtigung_schluessel_uq UNIQUE (unternehmen_id, schluessel)
);

CREATE INDEX IF NOT EXISTS benachrichtigung_offen_ix
    ON public.benachrichtigung (unternehmen_id, bereich)
    WHERE erledigt_am IS NULL;

CREATE TABLE IF NOT EXISTS public.benachrichtigung_gelesen (
    benachrichtigung_id bigint      NOT NULL REFERENCES public.benachrichtigung (benachrichtigung_id) ON DELETE CASCADE,
    benutzer_id         bigint      NOT NULL REFERENCES public.benutzer (benutzer_id) ON DELETE CASCADE,
    gelesen_am          timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (benachrichtigung_id, benutzer_id)
);
