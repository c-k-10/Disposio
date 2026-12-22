-- 026_benachrichtigung_schalter.sql – Benachrichtigungsarten ein- und ausschalten (US-35 #277–#282)
-- Manuell im Neon SQL Editor ausführen, NACH 025. Kann mehrfach ausgeführt werden.
--
-- aus: die Arten, die eine Person ausgeschaltet hat (z. B. {Wartung,Schaden}). Leer = alles an, das ist auch die
-- Voreinstellung für neue Nutzer (#281). „NichtFahrbereit“ ist kritisch und lässt sich nicht abschalten (#282);
-- die App beachtet es beim Laden nicht, selbst wenn es hier stünde.

ALTER TABLE public.benachrichtigung_einstellung ADD COLUMN IF NOT EXISTS aus text[] NOT NULL DEFAULT '{}';
