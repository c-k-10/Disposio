using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Disposio.Models;

namespace Disposio.Services;

/// <summary>
/// Daten für L01 „Meine Abteilung“. Liest nur. Wie in den anderen Repositories wird zuerst die Rolle
/// (hier Abteilungsleiter) geprüft und danach nur Firma und Abteilung aus dieser Prüfung verwendet,
/// nie eine Id aus der Oberfläche. Touren zählen über tour.abteilung_id, Fahrzeuge und Meldungen
/// über fahrzeug.abteilung_id. „Heute“ und „diese Woche“ gelten in deutscher Zeit (Europe/Berlin).
/// </summary>
public sealed class AbteilungsuebersichtRepository
{
    private const FirmenRolle Rolle = FirmenRolle.Abteilungsleiter;

    /// <summary>So viele offene Meldungen zeigt die Karte „Aktuelle Meldungen“.</summary>
    public const int MeldungenAnzahl = 5;

    private readonly Lazy<NeonSqlClient> _client = new(() => new NeonSqlClient());

    // $1 Firma, $2 Abteilung. $2 ist nur beim Admin-Zugang NULL, dann zählt die ganze Firma.
    // Offen wie in D01/D15: Status enthält nicht erledigt / abgeschlossen / geschlossen / repariert.
    // Genau eine Zeile.
    private const string KennzahlenQuery = """
        WITH h AS (
            SELECT (now() AT TIME ZONE 'Europe/Berlin')::date AS tag,
                   date_trunc('week', (now() AT TIME ZONE 'Europe/Berlin'))::date AS wochenbeginn
        ), fz AS (
            SELECT f.fahrzeug_id, f.status, f.aktiv, f.nutzlast_kg, f.ep_stellplaetze, f.nutzbare_lademeter
            FROM public.fahrzeug f
            WHERE f.unternehmen_id = $1::bigint AND ($2::bigint IS NULL OR f.abteilung_id = $2::bigint)
        )
        SELECT (SELECT a.bezeichnung FROM public.abteilung a
                WHERE a.abteilung_id = $2::bigint AND a.unternehmen_id = $1::bigint),
               (SELECT count(*) FROM public.tour t
                WHERE t.unternehmen_id = $1::bigint AND ($2::bigint IS NULL OR t.abteilung_id = $2::bigint)
                  AND (t.startzeit AT TIME ZONE 'Europe/Berlin')::date = h.tag
                  AND lower(COALESCE(t.status, '')) NOT LIKE '%storniert%'),
               (SELECT count(*) FROM fz WHERE fz.aktiv AND fz.status = 'Verfügbar'),
               (SELECT count(*) FROM public.schadensmeldung s JOIN fz ON fz.fahrzeug_id = s.fahrzeug_id
                WHERE lower(COALESCE(s.status, '')) NOT SIMILAR TO '%(erledigt|abgeschlossen|geschlossen|repariert)%'),
               (SELECT count(*) FROM public.tankvorgang tv JOIN fz ON fz.fahrzeug_id = tv.fahrzeug_id
                WHERE lower(COALESCE(tv.bearbeitungsstatus, '')) NOT SIMILAR TO '%(erledigt|abgeschlossen|geschlossen|repariert)%'),
               (SELECT count(*) FROM public.wartung w JOIN fz ON fz.fahrzeug_id = w.fahrzeug_id
                WHERE fz.aktiv AND w.status = 'Geplant'
                  AND w.datum >= h.wochenbeginn AND w.datum < h.wochenbeginn + 7),
               (SELECT count(*) FROM public.wartung w JOIN fz ON fz.fahrzeug_id = w.fahrzeug_id
                WHERE fz.aktiv AND w.status = 'Geplant' AND w.datum < h.tag),
               (SELECT count(*) FROM fz WHERE fz.aktiv),
               (SELECT COALESCE(sum(fz.nutzlast_kg), 0) FROM fz WHERE fz.aktiv),
               (SELECT COALESCE(sum(fz.ep_stellplaetze), 0) FROM fz WHERE fz.aktiv),
               (SELECT COALESCE(sum(fz.nutzbare_lademeter), 0) FROM fz WHERE fz.aktiv)
        FROM h
        """;

    // Die neuesten offenen Meldungen zu Fahrzeugen der Abteilung. Spalten wie in D15 (MeldungRepository).
    // $1 Firma, $2 Abteilung (NULL = ganze Firma), $3 Anzahl.
    private const string MeldungenQuery = """
        SELECT x.art, x.id, f.kennzeichen, x.titel, COALESCE(x.status, ''), to_char(x.datum::date, 'YYYY-MM-DD')
        FROM (
            SELECT 'Schaden' AS art, s.schaden_id AS id, s.schadensart AS titel, s.status, s.datum, s.fahrzeug_id
            FROM public.schadensmeldung s
            UNION ALL
            SELECT 'Tankvorgang', t.tankvorgang_id, t.kraftstoff, t.bearbeitungsstatus, t.datum, t.fahrzeug_id
            FROM public.tankvorgang t
        ) x
        JOIN public.fahrzeug f ON f.fahrzeug_id = x.fahrzeug_id AND f.unternehmen_id = $1::bigint
             AND ($2::bigint IS NULL OR f.abteilung_id = $2::bigint)
        WHERE lower(COALESCE(x.status, '')) NOT SIMILAR TO '%(erledigt|abgeschlossen|geschlossen|repariert)%'
        ORDER BY x.datum DESC, x.art, x.id DESC
        LIMIT $3::integer
        """;

    /// <summary>
    /// Lädt die Abteilungsübersicht. Null, wenn dem Konto des Abteilungsleiters keine Abteilung zugeordnet ist:
    /// Dann gibt es nichts anzuzeigen, und die Ansicht bittet um eine Zuordnung durch den Kundenadmin.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Rolle entzogen, Konto deaktiviert, Firma gesperrt oder abgemeldet.</exception>
    public async Task<Abteilungsuebersicht?> LadenAsync(CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);

        // Rolle gesetzt = echtes Firmenkonto. Ohne Abteilung darf es nicht auf die ganze Firma ausweichen.
        // Rolle null = Admin-Zugang: Er hat keine Abteilung und sieht die Zahlen aller Abteilungen.
        bool alleAbteilungen = zugriff.Rolle is null;
        if (zugriff.AbteilungId is null && !alleAbteilungen)
            return null;

        string firma = Text(zugriff.UnternehmenId);
        string? abteilung = zugriff.AbteilungId is long id ? Text(id) : null;

        // Beide Abfragen sind unabhängig und laufen gleichzeitig.
        var kennzahlenTask = _client.Value.QueryAsync(KennzahlenQuery, new string?[] { firma, abteilung }, cancellationToken);
        var meldungenTask = _client.Value.QueryAsync(MeldungenQuery,
            new string?[] { firma, abteilung, MeldungenAnzahl.ToString(CultureInfo.InvariantCulture) }, cancellationToken);
        await Task.WhenAll(kennzahlenTask, meldungenTask);

        string?[] k = (await kennzahlenTask)[0];
        var meldungen = (await meldungenTask)
            .Select(row => new AbteilungsMeldung(
                Required(row, 0),
                long.Parse(Required(row, 1), CultureInfo.InvariantCulture),
                Required(row, 2),
                row[3] ?? "",
                row[4] ?? "",
                DateOnly.ParseExact(Required(row, 5), "yyyy-MM-dd", CultureInfo.InvariantCulture)))
            .ToArray();

        return new Abteilungsuebersicht(
            k[0],
            alleAbteilungen,
            Zahl(k, 1), Zahl(k, 2), Zahl(k, 3), Zahl(k, 4), Zahl(k, 5), Zahl(k, 6), Zahl(k, 7),
            Dezimal(k, 8), Zahl(k, 9), Dezimal(k, 10),
            meldungen);
    }

    private static int Zahl(string?[] row, int index) => int.Parse(Required(row, index), CultureInfo.InvariantCulture);

    private static decimal Dezimal(string?[] row, int index) =>
        decimal.Parse(Required(row, index), NumberStyles.Number, CultureInfo.InvariantCulture);

    private static string Text(long wert) => wert.ToString(CultureInfo.InvariantCulture);

    private static string Required(string?[] row, int index) => row[index]
        ?? throw new InvalidOperationException("In einem Pflichtfeld der Datenbank fehlt ein Wert.");
}
