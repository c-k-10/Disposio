-- 027_preisliste.sql – Preisliste und Sendungspreis (US-36 #283: #284, #285, #311)
-- Manuell im Neon SQL Editor ausführen. Kann mehrfach ausgeführt werden (legt nichts doppelt an).
--
-- public.preisliste                 → eine Preisliste je Firma und Gültigkeitsbeginn (Kopf: Mindestpreis, MwSt, …)
-- public.preisliste_gewichtsklasse  → Grundfracht je Gewichtsklasse (Grundpreis, Preis je km, Maut je km)
-- public.preisliste_zuschlag        → Zuschläge Z01–Z17 (Code, Art, Wert, Mindestbetrag)
-- public.auftrag (neue Spalten)     → berechneter Preis wird in der Sendung gespeichert und bleibt unverändert,
--                                     auch wenn sich die Preisliste später ändert (#311)
--
-- Am Ende bekommt jede vorhandene Firma die Beispiel-Preisliste aus dem Claude Sheet „Disposio Preisliste“.
BEGIN;

-- ---------------------------------------------------------------- Preisliste (Kopf)
CREATE TABLE IF NOT EXISTS public.preisliste (
    preisliste_id        bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    unternehmen_id       bigint        NOT NULL REFERENCES public.unternehmen (unternehmen_id) ON DELETE CASCADE,
    name                 varchar(100)  NOT NULL DEFAULT 'Standard',
    gueltig_ab           date          NOT NULL,
    mindestpreis         numeric(10,2) NOT NULL,
    volumenfaktor_kg_m3  numeric(8,2)  NOT NULL,          -- Volumengewicht = m³ × Faktor
    umwegfaktor          numeric(4,2)  NOT NULL,          -- Luftlinie → Straßen-km, nur ohne Route
    mwst_satz            numeric(5,4)  NOT NULL,          -- 0.19 = 19 %
    erstellt_am          timestamptz   NOT NULL DEFAULT now(),
    CONSTRAINT preisliste_firma_ab_uq UNIQUE (unternehmen_id, gueltig_ab),
    CONSTRAINT preisliste_werte_ck CHECK (mindestpreis >= 0 AND volumenfaktor_kg_m3 > 0
                                          AND umwegfaktor >= 1 AND mwst_satz BETWEEN 0 AND 1)
);
COMMENT ON TABLE public.preisliste IS
    'Preisliste je Firma (US-36). Es gilt die mit dem spätesten gueltig_ab, das nicht in der Zukunft liegt.';

-- ---------------------------------------------------------------- Gewichtsklassen (Grundfracht)
CREATE TABLE IF NOT EXISTS public.preisliste_gewichtsklasse (
    preisliste_id  bigint        NOT NULL REFERENCES public.preisliste (preisliste_id) ON DELETE CASCADE,
    bis_kg         numeric(10,2) NOT NULL,
    bezeichnung    varchar(60)   NOT NULL,
    grundpreis     numeric(10,2) NOT NULL,
    preis_je_km    numeric(8,4)  NOT NULL,
    maut_je_km     numeric(8,4)  NOT NULL DEFAULT 0,
    PRIMARY KEY (preisliste_id, bis_kg),
    CONSTRAINT preisliste_gewichtsklasse_ck CHECK (bis_kg > 0 AND grundpreis >= 0 AND preis_je_km >= 0 AND maut_je_km >= 0)
);

-- ---------------------------------------------------------------- Zuschläge
-- art:
--   prozent_grundfracht    Wert × Grundfracht (Z01–Z07)
--   prozent_zwischensumme  Wert × (Grundfracht + Z01–Z07)  (Z08 Kraftstoff)
--   pauschal               fester Betrag in €
--   je_packstueck          Wert × anzahl
--   prozent_warenwert      Wert × warenwert (Z17 Versicherung)
-- mindestbetrag: kleinster Betrag in €, wenn der Zuschlag greift (z. B. Gefahrgut 35 €).
-- Wann ein Zuschlag greift, steht im Code (je Code fest an ein Feld der Sendung gebunden).
CREATE TABLE IF NOT EXISTS public.preisliste_zuschlag (
    preisliste_id  bigint        NOT NULL REFERENCES public.preisliste (preisliste_id) ON DELETE CASCADE,
    code           varchar(5)    NOT NULL,
    bezeichnung    varchar(100)  NOT NULL,
    bedingung      varchar(300)  NOT NULL,
    art            varchar(30)   NOT NULL,
    wert           numeric(10,4) NOT NULL,
    mindestbetrag  numeric(10,2) NULL,
    PRIMARY KEY (preisliste_id, code),
    CONSTRAINT preisliste_zuschlag_art_ck CHECK (art IN ('prozent_grundfracht', 'prozent_zwischensumme', 'pauschal',
                                                          'je_packstueck', 'prozent_warenwert'))
);

-- ---------------------------------------------------------------- Preis in der Sendung
ALTER TABLE public.auftrag
    ADD COLUMN IF NOT EXISTS preisliste_id          bigint NULL REFERENCES public.preisliste (preisliste_id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS entfernung_km          numeric(10,1) NULL,
    ADD COLUMN IF NOT EXISTS preis_netto            numeric(12,2) NULL,
    ADD COLUMN IF NOT EXISTS preis_mwst             numeric(12,2) NULL,
    ADD COLUMN IF NOT EXISTS preis_brutto           numeric(12,2) NULL,
    ADD COLUMN IF NOT EXISTS preis_aufschluesselung jsonb NULL,
    ADD COLUMN IF NOT EXISTS preis_berechnet_am     timestamptz NULL;

COMMENT ON COLUMN public.auftrag.preis_aufschluesselung IS
    'Rechenweg zum Zeitpunkt der Berechnung (Grundfracht, Zuschläge je Code). Ändert sich die Preisliste, bleibt er gleich (#311).';
COMMENT ON COLUMN public.auftrag.entfernung_km IS
    'Straßen-km der Route (TomTom), sonst Luftlinie × umwegfaktor der Preisliste.';

-- ---------------------------------------------------------------- Beispiel-Preisliste für jede Firma
INSERT INTO public.preisliste (unternehmen_id, name, gueltig_ab, mindestpreis, volumenfaktor_kg_m3, umwegfaktor, mwst_satz)
SELECT u.unternehmen_id, 'Standard', DATE '2026-12-01', 49.00, 250, 1.25, 0.19
FROM public.unternehmen u
ON CONFLICT (unternehmen_id, gueltig_ab) DO NOTHING;

INSERT INTO public.preisliste_gewichtsklasse (preisliste_id, bis_kg, bezeichnung, grundpreis, preis_je_km, maut_je_km)
SELECT p.preisliste_id, k.bis_kg, k.bezeichnung, k.grundpreis, k.preis_je_km, k.maut_je_km
FROM public.preisliste p
CROSS JOIN (VALUES
    (  100, 'bis 100 kg',           29.00, 0.22, 0.00),
    (  300, '101–300 kg',           39.00, 0.30, 0.00),
    (  500, '301–500 kg',           49.00, 0.38, 0.00),
    ( 1000, '501–1.000 kg',         65.00, 0.52, 0.00),
    ( 2500, '1.001–2.500 kg',       89.00, 0.78, 0.12),
    ( 5000, '2.501–5.000 kg',      125.00, 1.05, 0.15),
    (12000, '5.001–12.000 kg',     175.00, 1.35, 0.19),
    (24000, '12.001–24.000 kg',    240.00, 1.75, 0.23)
) AS k(bis_kg, bezeichnung, grundpreis, preis_je_km, maut_je_km)
WHERE p.name = 'Standard' AND p.gueltig_ab = DATE '2026-12-01'
ON CONFLICT (preisliste_id, bis_kg) DO NOTHING;

INSERT INTO public.preisliste_zuschlag (preisliste_id, code, bezeichnung, bedingung, art, wert, mindestbetrag)
SELECT p.preisliste_id, z.code, z.bezeichnung, z.bedingung, z.art, z.wert, z.mindestbetrag
FROM public.preisliste p
CROSS JOIN (VALUES
    ('Z01', 'Priorität „Niedrig“',            'prioritaet = Niedrig',                         'prozent_grundfracht',  -0.05,   NULL::numeric),
    ('Z02', 'Priorität „Hoch“',               'prioritaet = Hoch',                            'prozent_grundfracht',   0.15,   NULL),
    ('Z03', 'Priorität „Express“',            'prioritaet = Express',                         'prozent_grundfracht',   0.40,   NULL),
    ('Z04', 'Temperaturgeführt',              'gutart = Frische',                             'prozent_grundfracht',   0.25,   NULL),
    ('Z05', 'Gefahrgut (ADR)',                'gefahrgut = ja',                               'prozent_grundfracht',   0.20,  35.00),
    ('Z06', 'Nicht stapelbar',                'stapelbar = nein',                             'prozent_grundfracht',   0.15,   NULL),
    ('Z07', 'Übermaß',                        'Packstück länger 2,40 m, breiter 1,20 m oder höher 2,00 m', 'prozent_grundfracht', 0.20, NULL),
    ('Z08', 'Kraftstoffzuschlag',             'immer',                                        'prozent_zwischensumme', 0.08,   NULL),
    ('Z10', 'Avisierung',                     'avisierung_erforderlich = ja',                 'pauschal',             12.00,   NULL),
    ('Z11', 'Hebebühne',                      'lade_entladeequipment = Hebebühne',            'pauschal',             35.00,   NULL),
    ('Z12', 'Mitnahmestapler',                'lade_entladeequipment = Mitnahmestapler',      'pauschal',             65.00,   NULL),
    ('Z13', 'Hubwagen',                       'lade_entladeequipment = Hubwagen',             'pauschal',             15.00,   NULL),
    ('Z14', 'Zollabwicklung',                 'zollrelevanz = ja',                            'pauschal',             45.00,   NULL),
    ('Z15', 'Ladehilfsmitteltausch',          'ladehilfsmitteltausch = ja und Europalette/Gitterbox', 'je_packstueck', 4.50,  NULL),
    ('Z16', 'Zustellung Wochenende/Feiertag', 'lieferdatum Samstag, Sonntag oder Feiertag',   'pauschal',             75.00,   NULL),
    ('Z17', 'Warentransportversicherung',     'versicherung = ja',                            'prozent_warenwert',     0.003, 10.00)
) AS z(code, bezeichnung, bedingung, art, wert, mindestbetrag)
WHERE p.name = 'Standard' AND p.gueltig_ab = DATE '2026-12-01'
ON CONFLICT (preisliste_id, code) DO NOTHING;
-- Z09 Maut steht nicht hier: der Satz je km gehört zur Gewichtsklasse (maut_je_km).

COMMIT;

-- Prüfen: je Firma 1 Preisliste, 8 Gewichtsklassen, 16 Zuschläge
-- SELECT p.unternehmen_id, p.preisliste_id,
--        (SELECT count(*) FROM public.preisliste_gewichtsklasse g WHERE g.preisliste_id = p.preisliste_id) AS klassen,
--        (SELECT count(*) FROM public.preisliste_zuschlag z WHERE z.preisliste_id = p.preisliste_id) AS zuschlaege
-- FROM public.preisliste p ORDER BY p.unternehmen_id;
