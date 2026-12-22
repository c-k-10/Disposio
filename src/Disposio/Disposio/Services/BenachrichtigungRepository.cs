using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Disposio.Models;

namespace Disposio.Services;

/// <summary>
/// Benachrichtigungen für die Glocke im Rahmen (US-10 #208–#212). Braucht Migration 023_benachrichtigung.sql.
///
/// Ablauf (alle 5 Minuten und beim Anmelden, siehe FirmenAnsicht.Benachrichtigungen.cs):
/// 1. Abgleich: aus den aktuellen Daten der Firma (Dokumente, Wartung, Schäden) entstehen neue Benachrichtigungen;
///    solche, deren Ursache weg ist, werden automatisch erledigt (#211). Jede Ursache und Stufe nur einmal.
/// 2. Laden: nur die offenen Benachrichtigungen, die zur Rolle passen (#212):
///    Fuhrparkmanager alles aus dem Fuhrpark, Abteilungsleiter nur seine Abteilung, Disponent „nicht fahrbereit“,
///    neue Fahrer-Nachrichten und die Sammelmeldung „Sie haben neue Sendungen“. „Gelesen“ gilt pro Person.
/// Wie die anderen Repositories prüft es die Rolle über AuthService und verwendet nur die Firma aus dieser Prüfung.
/// </summary>
public sealed class BenachrichtigungRepository
{
    public const int MaximaleAnzahl = 100;

    private readonly Lazy<NeonSqlClient> _client = new(() => new NeonSqlClient());
    private long? _firma;

    /// <summary>Hinweis für die Glocke, wenn Migration 024 fehlt; sonst null.</summary>
    public string? DispositionHinweis { get; private set; }

    /// <summary>Rollen, die Benachrichtigungen bekommen. Nur dann zeigt der Rahmen die Glocke.</summary>
    public static bool RolleMitBenachrichtigungen(FirmenRolle rolle) =>
        rolle is FirmenRolle.Fuhrparkmanager or FirmenRolle.Abteilungsleiter or FirmenRolle.Disponent;

    // $1 Firma, $2 Vorlauf Dokumente (Tage), $3 Vorlauf Wartung (Tage), $4 Vorlauf Wartung (km).
    // Hier immer die GRÖSSTEN erlaubten Vorlaufzeiten (#209): Welche „bald“-Meldung eine Person sieht, entscheidet
    // erst LadenQuery mit ihrer eigenen Einstellung. Dafür werden faellig_am und rest_km mitgeschrieben.
    // k = alle aktuellen Ursachen. Neue Schäden melden sich nur, wenn sie höchstens 7 Tage alt sind (neu_erlaubt),
    // bleiben aber als Ursache bestehen, bis sie behoben sind. Liefert (erledigt, neu).
    private const string FuhrparkAbgleich = """
        WITH h AS (SELECT (now() AT TIME ZONE 'Europe/Berlin')::date AS heute),
        dok AS (
            SELECT d.fahrzeugdokument_id AS id, d.dokumentart, d.nummer, d.ablaufdatum,
                   f.fahrzeug_id, f.kennzeichen, f.abteilung_id,
                   CASE WHEN d.ablaufdatum < h.heute THEN 'ueberfaellig' ELSE 'bald' END AS stufe
            FROM public.fahrzeugdokument d
            JOIN public.fahrzeug f ON f.fahrzeug_id = d.fahrzeug_id AND f.unternehmen_id = $1::bigint AND f.aktiv
            CROSS JOIN h
            WHERE d.ablaufdatum IS NOT NULL AND d.ablaufdatum <= h.heute + $2::int
        ),
        wart AS (
            SELECT w.wartung_id AS id, w.wartungsart, w.datum,
                   (w.faellig_bei_kilometerstand - f.kilometerstand)::int AS rest_km,
                   f.fahrzeug_id, f.kennzeichen, f.abteilung_id,
                   CASE WHEN w.datum < h.heute
                             OR (w.faellig_bei_kilometerstand IS NOT NULL AND f.kilometerstand >= w.faellig_bei_kilometerstand)
                        THEN 'ueberfaellig' ELSE 'bald' END AS stufe
            FROM public.wartung w
            JOIN public.fahrzeug f ON f.fahrzeug_id = w.fahrzeug_id AND f.unternehmen_id = $1::bigint AND f.aktiv
            CROSS JOIN h
            WHERE w.status = 'Geplant'
              AND (w.datum <= h.heute + $3::int
                   OR (w.faellig_bei_kilometerstand IS NOT NULL AND f.kilometerstand >= w.faellig_bei_kilometerstand - $4::int))
        ),
        sch AS (
            SELECT s.schaden_id AS id, COALESCE(NULLIF(btrim(s.schadensart), ''), 'Schaden') AS schadensart, s.datum,
                   f.fahrzeug_id, f.kennzeichen, f.abteilung_id,
                   COALESCE(s.beschreibung, '') ILIKE '%[fahrbereit: nein]%' AS nicht_fahrbereit
            FROM public.schadensmeldung s
            JOIN public.fahrzeug f ON f.fahrzeug_id = s.fahrzeug_id AND f.unternehmen_id = $1::bigint
            WHERE NOT (lower(COALESCE(s.status, '')) SIMILAR TO '%(erledigt|abgeschlossen|geschlossen|repariert)%')
        ),
        k AS (
            SELECT 'Dokument'::text AS art, dok.stufe,
                   'dokument:' || dok.id || ':' || dok.ablaufdatum || ':' || dok.stufe AS schluessel,
                   CASE WHEN dok.stufe = 'ueberfaellig'
                        THEN dok.dokumentart || ' von ' || dok.kennzeichen || ' ist abgelaufen'
                        ELSE dok.dokumentart || ' von ' || dok.kennzeichen || ' läuft am '
                             || to_char(dok.ablaufdatum, 'DD.MM.YYYY') || ' ab' END AS titel,
                   'Nummer ' || dok.nummer AS text,
                   'F07'::text AS ziel_ansicht, dok.fahrzeug_id::text AS ziel_parameter,
                   false AS kritisch, dok.abteilung_id, true AS neu_erlaubt,
                   dok.ablaufdatum AS faellig_am, NULL::int AS rest_km
            FROM dok
            UNION ALL
            SELECT 'Wartung', wart.stufe,
                   'wartung:' || wart.id || ':' || wart.stufe,
                   CASE WHEN wart.stufe = 'ueberfaellig'
                        THEN wart.wartungsart || ' für ' || wart.kennzeichen || ' ist überfällig'
                        ELSE wart.wartungsart || ' für ' || wart.kennzeichen || ' am '
                             || to_char(wart.datum, 'DD.MM.YYYY') END,
                   'Termin ' || to_char(wart.datum, 'DD.MM.YYYY'),
                   'F04', wart.fahrzeug_id::text, false, wart.abteilung_id, true,
                   wart.datum, wart.rest_km
            FROM wart
            UNION ALL
            SELECT 'Schaden', 'neu',
                   'schaden:' || sch.id || ':neu',
                   'Neuer Schaden an ' || sch.kennzeichen || ': ' || sch.schadensart,
                   'Gemeldet am ' || to_char(sch.datum, 'DD.MM.YYYY'),
                   'F08', sch.kennzeichen, false, sch.abteilung_id,
                   sch.datum >= (SELECT heute FROM h) - 7,
                   NULL::date, NULL::int
            FROM sch
            UNION ALL
            SELECT 'NichtFahrbereit', 'kritisch',
                   'schaden:' || sch.id || ':kritisch',
                   sch.kennzeichen || ' ist nicht fahrbereit',
                   sch.schadensart || ' · gemeldet am ' || to_char(sch.datum, 'DD.MM.YYYY'),
                   'F08', sch.kennzeichen, true, sch.abteilung_id, true,
                   NULL::date, NULL::int
            FROM sch
            WHERE sch.nicht_fahrbereit
        ),
        erledigt AS (
            UPDATE public.benachrichtigung b
            SET erledigt_am = now()
            WHERE b.unternehmen_id = $1::bigint AND b.bereich = 'Fuhrpark' AND b.erledigt_am IS NULL
              AND NOT EXISTS (SELECT 1 FROM k WHERE k.schluessel = b.schluessel)
            RETURNING 1
        ),
        neu AS (
            INSERT INTO public.benachrichtigung AS bn (unternehmen_id, bereich, abteilung_id, art, stufe, schluessel,
                                                       titel, text, ziel_ansicht, ziel_parameter, kritisch,
                                                       faellig_am, rest_km)
            SELECT $1::bigint, 'Fuhrpark', k.abteilung_id, k.art, k.stufe, left(k.schluessel, 150),
                   left(k.titel, 300), left(k.text, 500), k.ziel_ansicht, k.ziel_parameter, k.kritisch,
                   k.faellig_am, k.rest_km
            FROM k
            WHERE k.neu_erlaubt
            ON CONFLICT (unternehmen_id, schluessel) DO UPDATE
                SET erledigt_am = NULL, faellig_am = EXCLUDED.faellig_am, rest_km = EXCLUDED.rest_km
            RETURNING 1
        )
        SELECT (SELECT count(*) FROM erledigt), (SELECT count(*) FROM neu)
        """;

    // Disponent – Nachrichten (#209): eine Meldung je Tour, solange der Fahrer ungelesene Nachrichten hat
    // (nur die letzten 7 Tage). Der Schlüssel enthält die neueste ungelesene Nachricht: Schreibt der Fahrer
    // nach, entsteht eine neue Meldung und die alte wird erledigt. Öffnet ein Disponent den Chat in D09,
    // sind die Nachrichten gelesen und die Meldung verschwindet beim nächsten Abgleich. $1 Firma.
    private const string NachrichtenAbgleich = """
        WITH k AS (
            SELECT 'nachricht:' || t.tour_id || ':' || max(n.nachricht_id) AS schluessel,
                   CASE WHEN count(*) = 1 THEN 'Neue Nachricht von ' || fb.vorname || ' ' || fb.nachname
                        ELSE count(*) || ' neue Nachrichten von ' || fb.vorname || ' ' || fb.nachname END AS titel,
                   'Tour ' || t.tournummer AS text,
                   t.tour_id::text AS ziel_parameter
            FROM public.tour t
            JOIN public.fahrer f ON f.fahrer_id = t.fahrer_id
            JOIN public.benutzer fb ON fb.benutzer_id = f.benutzer_id
            JOIN public.chat c ON c.tour_id = t.tour_id AND c.fahrer_benutzer_id = fb.benutzer_id
            JOIN public.nachricht n ON n.chat_id = c.chat_id
            WHERE t.unternehmen_id = $1::bigint
              AND n.benutzer_id = fb.benutzer_id AND NOT n.gelesen
              AND n.zeitstempel > now() - interval '7 days'
            GROUP BY t.tour_id, t.tournummer, fb.vorname, fb.nachname
        ),
        erledigt AS (
            UPDATE public.benachrichtigung b
            SET erledigt_am = now()
            WHERE b.unternehmen_id = $1::bigint AND b.art = 'Nachricht' AND b.erledigt_am IS NULL
              AND NOT EXISTS (SELECT 1 FROM k WHERE k.schluessel = b.schluessel)
            RETURNING 1
        ),
        neu AS (
            INSERT INTO public.benachrichtigung AS bn (unternehmen_id, bereich, art, stufe, schluessel, titel, text,
                                                       ziel_ansicht, ziel_parameter)
            SELECT $1::bigint, 'Disposition', 'Nachricht', 'neu', left(k.schluessel, 150), left(k.titel, 300),
                   left(k.text, 500), 'D09', k.ziel_parameter
            FROM k
            ON CONFLICT (unternehmen_id, schluessel) DO UPDATE SET titel = EXCLUDED.titel, erledigt_am = NULL
            RETURNING 1
        )
        SELECT (SELECT count(*) FROM erledigt), (SELECT count(*) FROM neu)
        """;

    // Disponent – Sammelmeldung „Sie haben neue Sendungen“ (#209). Keine Meldung je Sendung, weil es Hunderte
    // am Tag sein können. Schritt 1: Unverplante Sendungen, die nach der letzten Sammelmeldung angelegt wurden
    // (Id > größte bis_id), kommen in die neueste Sammelmeldung, solange sie noch niemand gelesen hat; sonst
    // entsteht eine neue („sendungen:<erste Id>“). Nur Sendungen mit angelegt_am (Migration 024), also keine
    // alten. $1 Firma.
    private const string SendungenSammeln = """
        WITH alt AS (
            SELECT b.benachrichtigung_id, split_part(b.schluessel, ':', 2)::bigint AS von, b.bis_id, b.erledigt_am,
                   EXISTS (SELECT 1 FROM public.benachrichtigung_gelesen g
                           WHERE g.benachrichtigung_id = b.benachrichtigung_id) AS gelesen
            FROM public.benachrichtigung b
            WHERE b.unternehmen_id = $1::bigint AND b.art = 'NeueSendungen'
        ),
        letzte AS (SELECT * FROM alt ORDER BY von DESC LIMIT 1),
        grenze AS (SELECT COALESCE(max(bis_id), 0) AS id FROM alt),
        frisch AS (
            SELECT min(a.auftrag_id) AS von, max(a.auftrag_id) AS bis
            FROM public.auftrag a, grenze
            WHERE a.unternehmen_id = $1::bigint AND a.tour_id IS NULL AND a.angelegt_am IS NOT NULL
              AND a.auftrag_id > grenze.id
            HAVING count(*) > 0
        ),
        erweitert AS (
            UPDATE public.benachrichtigung b
            SET bis_id = frisch.bis
            FROM frisch, letzte
            WHERE b.benachrichtigung_id = letzte.benachrichtigung_id
              AND letzte.erledigt_am IS NULL AND NOT letzte.gelesen
            RETURNING 1
        ),
        angelegt AS (
            INSERT INTO public.benachrichtigung (unternehmen_id, bereich, art, stufe, schluessel, titel, text,
                                                 ziel_ansicht, bis_id)
            SELECT $1::bigint, 'Disposition', 'NeueSendungen', 'neu', 'sendungen:' || frisch.von,
                   'Sie haben neue Sendungen', 'Noch nicht verplant', 'D02', frisch.bis
            FROM frisch
            WHERE NOT EXISTS (SELECT 1 FROM erweitert)
            ON CONFLICT (unternehmen_id, schluessel) DO NOTHING
            RETURNING 1
        )
        SELECT (SELECT count(*) FROM erweitert), (SELECT count(*) FROM angelegt)
        """;

    // Schritt 2: Jede offene Sammelmeldung zeigt, wie viele ihrer Sendungen noch unverplant sind. Sind alle
    // verplant, ist sie erledigt. Eigener Befehl, weil er den Stand nach Schritt 1 braucht. $1 Firma.
    private const string SendungenZaehlen = """
        WITH w AS (
            SELECT b.benachrichtigung_id,
                   (SELECT count(*) FROM public.auftrag a
                    WHERE a.unternehmen_id = $1::bigint AND a.tour_id IS NULL
                      AND a.auftrag_id BETWEEN split_part(b.schluessel, ':', 2)::bigint AND b.bis_id) AS anzahl
            FROM public.benachrichtigung b
            WHERE b.unternehmen_id = $1::bigint AND b.art = 'NeueSendungen' AND b.erledigt_am IS NULL
        )
        UPDATE public.benachrichtigung b
        SET erledigt_am = CASE WHEN w.anzahl = 0 THEN now() END,
            titel = CASE WHEN w.anzahl = 0 THEN b.titel
                         WHEN w.anzahl = 1 THEN 'Sie haben 1 neue Sendung'
                         ELSE 'Sie haben ' || w.anzahl || ' neue Sendungen' END
        FROM w
        WHERE b.benachrichtigung_id = w.benachrichtigung_id
        """;

    // $1 Firma, $2 Fuhrpark (alles), $3 Abteilung (nur diese), $4 Disponent, $5 Benutzer,
    // $6–$8 Voreinstellung (Dokument-Tage, Wartung-Tage, Wartung-km), falls die Person nichts eingestellt hat.
    // Ausgeschaltete Arten fehlen (#280), „bald“-Meldungen zu Dokumenten und Wartungen nur innerhalb der eigenen
    // Vorlaufzeit (#209). Als Zeitpunkt gilt,
    // wann sie für diese Person fällig wurde, nicht wann die Firma sie angelegt hat.
    // Ungelesene zuerst, darin kritische, dann die neuesten.
    private const string LadenQuery = """
        WITH v AS (
            SELECT COALESCE(e.dokument_tage, $6::int) AS dt, COALESCE(e.wartung_tage, $7::int) AS wt,
                   COALESCE(e.wartung_km, $8::int) AS wk, (now() AT TIME ZONE 'Europe/Berlin')::date AS heute,
                   COALESCE(e.aus, '{}'::text[]) AS aus
            FROM (SELECT 1) x
            LEFT JOIN public.benachrichtigung_einstellung e ON e.benutzer_id = $5::bigint
        ),
        sicht AS (
            SELECT b.*,
                   LEAST(now(), GREATEST(b.erstellt_am,
                       CASE WHEN b.stufe <> 'bald' OR b.faellig_am IS NULL THEN NULL
                            WHEN b.art = 'Dokument' THEN (b.faellig_am - v.dt)::timestamp AT TIME ZONE 'Europe/Berlin'
                            WHEN b.art = 'Wartung' THEN (b.faellig_am - v.wt)::timestamp AT TIME ZONE 'Europe/Berlin'
                       END)) AS zeit,
                   EXISTS (SELECT 1 FROM public.benachrichtigung_gelesen g
                           WHERE g.benachrichtigung_id = b.benachrichtigung_id AND g.benutzer_id = $5::bigint) AS gelesen
            FROM public.benachrichtigung b
            CROSS JOIN v
            WHERE b.unternehmen_id = $1::bigint AND b.erledigt_am IS NULL
              AND (($2::boolean AND b.bereich = 'Fuhrpark')
                   OR ($3::bigint IS NOT NULL AND b.bereich = 'Fuhrpark' AND b.abteilung_id = $3::bigint)
                   OR ($4::boolean AND (b.art = 'NichtFahrbereit' OR b.bereich = 'Disposition')))
              -- Ausgeschaltete Arten nicht zeigen (#280); „nicht fahrbereit“ ist immer an (#282).
              AND (b.art = 'NichtFahrbereit' OR NOT (b.art = ANY (v.aus)))
              AND (b.stufe <> 'bald' OR b.art NOT IN ('Dokument', 'Wartung')
                   OR (b.faellig_am IS NULL AND b.rest_km IS NULL)
                   OR (b.art = 'Dokument' AND b.faellig_am <= v.heute + v.dt)
                   OR (b.art = 'Wartung' AND (b.faellig_am <= v.heute + v.wt OR b.rest_km <= v.wk)))
        )
        SELECT s.benachrichtigung_id, s.art, s.titel, s.text, s.ziel_ansicht, s.ziel_parameter, s.kritisch,
               to_char(s.zeit AT TIME ZONE 'Europe/Berlin', 'YYYY-MM-DD HH24:MI'), s.gelesen
        FROM sicht s
        ORDER BY s.gelesen, s.kritisch DESC, s.zeit DESC, s.benachrichtigung_id DESC
        LIMIT 100
        """;

    // $1 Firma, $2 Ids als Array-Text („{1,2,3}“), $3 Benutzer. Nur Benachrichtigungen der eigenen Firma.
    private const string GelesenQuery = """
        INSERT INTO public.benachrichtigung_gelesen (benachrichtigung_id, benutzer_id)
        SELECT b.benachrichtigung_id, $3::bigint
        FROM public.benachrichtigung b
        WHERE b.unternehmen_id = $1::bigint AND b.benachrichtigung_id = ANY ($2::bigint[])
        ON CONFLICT DO NOTHING
        """;

    /// <summary>
    /// Gleicht die Benachrichtigungen mit den aktuellen Daten ab und lädt die offenen für die Rollen der Person.
    /// </summary>
    /// <exception cref="BenachrichtigungTabelleFehltException">Migration 023 wurde noch nicht ausgeführt.</exception>
    /// <exception cref="UnauthorizedAccessException">Keine der Rollen ist (noch) erlaubt.</exception>
    public async Task<IReadOnlyList<Benachrichtigung>> AbgleichenUndLadenAsync(IReadOnlyList<FirmenRolle> rollen,
        CancellationToken cancellationToken = default)
    {
        FirmenZugriff? fuhrpark = await ZugriffAsync(rollen, FirmenRolle.Fuhrparkmanager, cancellationToken);
        FirmenZugriff? leitung = await ZugriffAsync(rollen, FirmenRolle.Abteilungsleiter, cancellationToken);
        FirmenZugriff? disposition = await ZugriffAsync(rollen, FirmenRolle.Disponent, cancellationToken);
        FirmenZugriff zugriff = fuhrpark ?? leitung ?? disposition
            ?? throw new UnauthorizedAccessException("Keine Rolle mit Benachrichtigungen.");
        _firma = zugriff.UnternehmenId;
        DispositionHinweis = null;
        string firma = Text(zugriff.UnternehmenId);

        await Ausfuehren(FuhrparkAbgleich, new string?[]
        {
            firma,
            Text(BenachrichtigungEinstellung.MaxDokumentTage),
            Text(BenachrichtigungEinstellung.MaxWartungTage),
            Text(BenachrichtigungEinstellung.MaxWartungKm)
        }, cancellationToken);

        // Disponenten-Ereignisse nur, wenn die Person Disponent ist. Ein Fehler hier (z. B. Migration 024 fehlt)
        // soll die Fuhrpark-Meldungen nicht verhindern.
        if (disposition is not null)
        {
            try
            {
                await Ausfuehren(NachrichtenAbgleich, new string?[] { firma }, cancellationToken);
                await Ausfuehren(SendungenSammeln, new string?[] { firma }, cancellationToken);
                await Ausfuehren(SendungenZaehlen, new string?[] { firma }, cancellationToken);
            }
            catch (BenachrichtigungTabelleFehltException)
            {
                // Spalte fehlt: 024_benachrichtigung_disposition.sql noch nicht ausgeführt.
                DispositionHinweis = "Für die Sendungs-Meldungen bitte Services/024_benachrichtigung_disposition.sql " +
                                     "einmal im Neon SQL Editor ausführen.";
            }
        }

        // Abteilungsleiter: nur seine Abteilung, außer er ist zusätzlich Fuhrparkmanager.
        long? abteilung = fuhrpark is null ? leitung?.AbteilungId : null;
        var rows = await Ausfuehren(LadenQuery, new string?[]
        {
            firma,
            fuhrpark is null ? "false" : "true",
            abteilung is long a ? Text(a) : null,
            disposition is null ? "false" : "true",
            BenutzerId(),
            Text(BenachrichtigungEinstellung.Standard.DokumentTage),
            Text(BenachrichtigungEinstellung.Standard.WartungTage),
            Text(BenachrichtigungEinstellung.Standard.WartungKm)
        }, cancellationToken);

        return rows.Select(r => new Benachrichtigung(
                long.Parse(Required(r, 0), CultureInfo.InvariantCulture),
                Required(r, 1), Required(r, 2), r[3], r[4], r[5], r[6] == "t",
                DateTime.ParseExact(Required(r, 7), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                r[8] == "t"))
            .ToArray();
    }

    /// <summary>Markiert Benachrichtigungen für die angemeldete Person als gelesen (#211).</summary>
    public async Task AlsGelesenMarkierenAsync(IEnumerable<long> ids, CancellationToken cancellationToken = default)
    {
        long[] liste = ids.Distinct().ToArray();
        if (liste.Length == 0 || _firma is not long firma || BenutzerId() is not string benutzer)
            return;
        string array = "{" + string.Join(",", liste.Select(id => Text(id))) + "}";
        await Ausfuehren(GelesenQuery, new string?[] { Text(firma), array, benutzer }, cancellationToken);
    }

    // Zugriff für eine Rolle, wenn die Person sie hat; sonst null. Fehlt nur eine Rolle (z. B. Abteilungsleiter
    // ohne Abteilung), sollen die anderen trotzdem funktionieren.
    private static async Task<FirmenZugriff?> ZugriffAsync(IReadOnlyList<FirmenRolle> rollen, FirmenRolle rolle,
        CancellationToken cancellationToken)
    {
        if (!rollen.Contains(rolle))
            return null;
        try
        {
            return await AuthService.FirmenZugriffPruefenAsync(rolle, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<IReadOnlyList<string?[]>> Ausfuehren(string query, string?[] parameter, CancellationToken cancellationToken)
    {
        try
        {
            return await _client.Value.QueryAsync(query, parameter, cancellationToken);
        }
        catch (NeonSqlException exception) when (exception.Code is "42P01" or "42703")
        {
            // Tabelle (42P01) oder Spalte (42703) fehlt: eine der Migrationen 023–026 wurde noch nicht ausgeführt.
            throw new BenachrichtigungTabelleFehltException(exception);
        }
    }

    private static string? BenutzerId() =>
        BenutzerSitzung.AktuellerBenutzer is { } benutzer ? Text(benutzer.Id) : null;

    private static string Text(long wert) => wert.ToString(CultureInfo.InvariantCulture);

    private static string Required(string?[] row, int index) => row[index]
        ?? throw new InvalidOperationException("In einem Pflichtfeld der Datenbank fehlt ein Wert.");
}

/// <summary>Migration 023 fehlt: Die Glocke zeigt dann einen Hinweis statt einer Fehlermeldung.</summary>
public sealed class BenachrichtigungTabelleFehltException : Exception
{
    public BenachrichtigungTabelleFehltException(Exception innerException)
        : base("Benachrichtigungen sind noch nicht vollständig eingerichtet: Bitte die Migrationen " +
               "Services/023_benachrichtigung.sql bis 026_benachrichtigung_schalter.sql im Neon SQL Editor ausführen.",
               innerException) { }
}
