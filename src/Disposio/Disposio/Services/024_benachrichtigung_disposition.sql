-- 024_benachrichtigung_disposition.sql – Benachrichtigungen für Disponenten (US-10 #208–#212)
-- Manuell im Neon SQL Editor ausführen, NACH 023. Kann mehrfach ausgeführt werden.
--
-- 1. public.auftrag.angelegt_am: wann eine Sendung angelegt wurde. Vorhandene Sendungen bleiben leer (NULL),
--    damit nach dem Einspielen nicht alle alten Sendungen auf einmal als „neu“ gemeldet werden.
--    Neue Sendungen bekommen den Zeitpunkt automatisch, egal ob aus D03, der API oder einem Demo-Skript.
-- 2. public.benachrichtigung.bis_id: für die Sammelmeldung „Sie haben neue Sendungen“. Eine Sammelmeldung umfasst
--    die Sendungen von der Id im schluessel („sendungen:<von>“) bis bis_id. Sie zählt weiter, bis ein Disponent
--    sie gelesen hat; danach beginnt für weitere Sendungen eine neue Sammelmeldung.

ALTER TABLE public.auftrag ADD COLUMN IF NOT EXISTS angelegt_am timestamptz NULL;
ALTER TABLE public.auftrag ALTER COLUMN angelegt_am SET DEFAULT now();

ALTER TABLE public.benachrichtigung ADD COLUMN IF NOT EXISTS bis_id bigint NULL;
