using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Disposio.Models;

namespace Disposio.Services;

/// <summary>
/// F08 „Schäden &amp; Mängel“ (#187): alle offenen Schäden und Mängel an Fahrzeugen der Firma für den Fuhrparkmanager.
/// Wie überall: erst die Rolle Fuhrparkmanager prüfen, dann nur Fahrzeuge dieser Firma.
/// #188: Der Fuhrparkmanager kann den Status (mit optionaler Notiz) ändern; das steht im Aktionsprotokoll.
/// Offen wie in D01/D15: Status enthält nicht erledigt / abgeschlossen / geschlossen / repariert.
/// </summary>
public sealed class SchadenRepository
{
    private const FirmenRolle Rolle = FirmenRolle.Fuhrparkmanager;

    /// <summary>Höchstzahl je Abfrage. Wird sie erreicht, sagt die Ansicht das ausdrücklich (#219).</summary>
    public const int MaximaleAnzahl = 500;

    private readonly Lazy<NeonSqlClient> _client = new(() => new NeonSqlClient());

    // Gemeinsame Spalten und Verknüpfungen für F08 und die Fahrzeughistorie (F09). Nur $1 (Firma) wird hier benutzt.
    // Foto = neuestes Dokument zur Meldung (Fahrer-App oder Büro), Anzahl aller Dokumente dazu.
    private const string SpaltenUndQuellen = """
        SELECT s.schaden_id, to_char(s.datum, 'YYYY-MM-DD'), COALESCE(s.schadensart, ''), COALESCE(s.beschreibung, ''),
               COALESCE(s.status, ''), s.bearbeitungsnotiz, COALESCE(s.kosten, 0),
               f.fahrzeug_id, f.kennzeichen, COALESCE(f.status, ''), f.aktiv,
               (SELECT a.bezeichnung FROM public.abteilung a WHERE a.abteilung_id = f.abteilung_id),
               NULLIF(btrim(concat_ws(' ', b.vorname, b.nachname)), ''),
               NULLIF(btrim(concat_ws(' ', z.vorname, z.nachname)), ''),
               COALESCE(d.anzahl, 0), d.dateireferenz, d.mime_typ, d.dateiname,
               to_char(s.behoben_am AT TIME ZONE 'Europe/Berlin', 'YYYY-MM-DD HH24:MI'),
               NULLIF(btrim(concat_ws(' ', bv.vorname, bv.nachname)), '')
        FROM public.schadensmeldung s
        JOIN public.fahrzeug f ON f.fahrzeug_id = s.fahrzeug_id AND f.unternehmen_id = $1::bigint
        LEFT JOIN public.fahrer fa ON fa.fahrer_id = s.fahrer_id
        LEFT JOIN public.benutzer b ON b.benutzer_id = fa.benutzer_id AND b.unternehmen_id = $1::bigint
        LEFT JOIN public.benutzer z ON z.benutzer_id = s.bearbeiter_benutzer_id AND z.unternehmen_id = $1::bigint
        LEFT JOIN public.benutzer bv ON bv.benutzer_id = s.behoben_von_benutzer_id AND bv.unternehmen_id = $1::bigint
        LEFT JOIN LATERAL (
            SELECT dk.dateireferenz, dk.mime_typ, dk.dateiname, count(*) OVER () AS anzahl
            FROM public.dokument dk
            WHERE dk.schaden_id = s.schaden_id
            ORDER BY dk.hochgeladen_am DESC, dk.dokument_id DESC
            LIMIT 1
        ) d ON true
        """;

    // „Erledigt“ wie in D01/D15 und im Trigger aus Migration 022.
    private const string Erledigt = "lower(COALESCE(s.status, '')) SIMILAR TO '%(erledigt|abgeschlossen|geschlossen|repariert)%'";

    // F08: $1 Firma, $2 auch erledigte der letzten 30 Tage, $3 Höchstzahl (+1, um Kürzen zu erkennen).
    private const string Query = SpaltenUndQuellen + $"""

        WHERE NOT {Erledigt}
           OR ($2::boolean AND s.datum >= (now() AT TIME ZONE 'Europe/Berlin')::date - 30)
        ORDER BY s.datum DESC, s.schaden_id DESC
        LIMIT $3::integer
        """;

    // F09 (#190): alle behobenen Schäden eines Fahrzeugs, unbefristet. $1 Firma, $2 Fahrzeug, $3 Höchstzahl (+1).
    // Zuletzt behobene zuerst; vor Migration 022 erledigte (ohne behoben_am) am Ende nach Meldedatum.
    private const string HistorieQuery = SpaltenUndQuellen + $"""

        WHERE s.fahrzeug_id = $2::bigint AND {Erledigt}
        ORDER BY s.behoben_am DESC NULLS LAST, s.datum DESC, s.schaden_id DESC
        LIMIT $3::integer
        """;

    // F09: derzeit offene Schäden des Fahrzeugs. $1 Firma, $2 Fahrzeug.
    private const string OffenQuery = $"""
        SELECT count(*) FROM public.schadensmeldung s
        JOIN public.fahrzeug f ON f.fahrzeug_id = s.fahrzeug_id AND f.unternehmen_id = $1::bigint
        WHERE s.fahrzeug_id = $2::bigint AND NOT {Erledigt}
        """;

    // $1 Firma, $2 Schaden, $3 neuer Status, $4 Notiz (leer = keine), $5 bisheriger Status (Schutz gegen gleichzeitiges
    // Ändern), $6 Konto, $7 Rolle. Ein fremder oder inzwischen geänderter Schaden findet „vorher“ nicht: keine Zeile.
    private const string StatusQuery = """
        WITH vorher AS (
            SELECT s.schaden_id, COALESCE(s.status, '') AS status, COALESCE(s.schadensart, 'Schaden') AS art,
                   f.kennzeichen, f.unternehmen_id, f.abteilung_id
            FROM public.schadensmeldung s
            JOIN public.fahrzeug f ON f.fahrzeug_id = s.fahrzeug_id AND f.unternehmen_id = $1::bigint
            WHERE s.schaden_id = $2::bigint AND COALESCE(s.status, '') = $5::text
            FOR UPDATE OF s
        ), geaendert AS (
            UPDATE public.schadensmeldung s
            SET status = $3::text, bearbeitungsnotiz = NULLIF($4::text, ''),
                -- #190: Der Trigger (Migration 022) übernimmt das nur beim Wechsel auf erledigt und setzt behoben_am.
                behoben_von_benutzer_id = $6::bigint
            FROM vorher v
            WHERE s.schaden_id = v.schaden_id
            RETURNING s.schaden_id
        ), protokoll AS (
            INSERT INTO public.aktionsprotokoll (akteur_art, aktion, ergebnis, detail, unternehmen_id, abteilung_id, benutzer_id, rolle)
            SELECT CASE WHEN $6::bigint IS NULL THEN 'Entwicklungsansicht' ELSE 'Benutzer' END,
                   'Schadensstatus geändert', $3::text,
                   v.art || ' · Fahrzeug ' || v.kennzeichen || ' · '
                       || CASE WHEN v.status = '' THEN 'ohne Status' ELSE v.status END || ' → ' || $3::text,
                   v.unternehmen_id, v.abteilung_id, $6::bigint, $7::varchar
            FROM vorher v, geaendert g
        )
        SELECT count(*) FROM geaendert
        """;

    /// <param name="mitErledigten">Auch erledigte Schäden der letzten 30 Tage laden.</param>
    public async Task<SchadenListe> LadenAsync(bool mitErledigten, CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);
        IReadOnlyList<string?[]> rows;
        try
        {
            rows = await _client.Value.QueryAsync(Query, new string?[]
            {
                zugriff.UnternehmenId.ToString(CultureInfo.InvariantCulture),
                mitErledigten ? "true" : "false",
                (MaximaleAnzahl + 1).ToString(CultureInfo.InvariantCulture)
            }, cancellationToken);
        }
        catch (NeonSqlException exception) when (exception.Code == "42703")
        {
            // behoben_am / behoben_von_benutzer_id fehlen: Migration 022 noch nicht ausgeführt.
            throw new SchadenMigrationFehltException(exception);
        }

        var schaeden = rows.Take(MaximaleAnzahl).Select(Lesen).ToArray();
        return new SchadenListe(schaeden, mitErledigten, rows.Count > MaximaleAnzahl);
    }

    /// <summary>
    /// #190: Fahrzeughistorie – alle behobenen Schäden eines Fahrzeugs der Firma und wie viele derzeit offen sind.
    /// Braucht Migration 022 (behoben_am); fehlt sie, kommt eine <see cref="SchadenMigrationFehltException"/>.
    /// </summary>
    public async Task<Fahrzeughistorie> HistorieLadenAsync(long fahrzeugId, CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);
        string firma = zugriff.UnternehmenId.ToString(CultureInfo.InvariantCulture);
        string fahrzeug = fahrzeugId.ToString(CultureInfo.InvariantCulture);
        try
        {
            var historieTask = _client.Value.QueryAsync(HistorieQuery,
                new string?[] { firma, fahrzeug, (MaximaleAnzahl + 1).ToString(CultureInfo.InvariantCulture) }, cancellationToken);
            var offenTask = _client.Value.QueryAsync(OffenQuery, new string?[] { firma, fahrzeug }, cancellationToken);
            await Task.WhenAll(historieTask, offenTask);

            var rows = await historieTask;
            return new Fahrzeughistorie(
                rows.Take(MaximaleAnzahl).Select(Lesen).ToArray(),
                int.Parse(Required((await offenTask)[0], 0), CultureInfo.InvariantCulture),
                rows.Count > MaximaleAnzahl);
        }
        catch (NeonSqlException exception) when (exception.Code == "42703")
        {
            throw new SchadenMigrationFehltException(exception);
        }
    }

    // Eine Zeile aus SpaltenUndQuellen.
    private static Schaden Lesen(string?[] r) => new(
        Id(r, 0),
        DateOnly.ParseExact(Required(r, 1), "yyyy-MM-dd", CultureInfo.InvariantCulture),
        r[2] ?? "", r[3] ?? "", r[4] ?? "", r[5],
        decimal.Parse(Required(r, 6), NumberStyles.Number, CultureInfo.InvariantCulture),
        Id(r, 7), Required(r, 8), r[9] ?? "", r[10] == "t", r[11],
        r[12], r[13],
        int.Parse(Required(r, 14), CultureInfo.InvariantCulture),
        r[15], r[16], r[17],
        r[18] is string behoben ? DateTime.ParseExact(behoben, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : null,
        r[19]);

    /// <summary>
    /// #188: Status eines Schadens ändern, mit optionaler Bearbeitungsnotiz (ersetzt die bisherige; leer = keine).
    /// bisherigerStatus schützt davor, eine Änderung zu überschreiben, die jemand anderes inzwischen gemacht hat.
    /// </summary>
    /// <exception cref="ArgumentException">Ungültige Eingabe oder Schaden inzwischen geändert/nicht gefunden.</exception>
    public async Task StatusAendernAsync(long schadenId, string bisherigerStatus, string neuerStatus, string? notiz,
        CancellationToken cancellationToken = default)
    {
        string status = (neuerStatus ?? "").Trim();
        if (!SchadenWerte.Status.Contains(status))
            throw new ArgumentException("Bitte einen Status auswählen.");
        string text = (notiz ?? "").Trim();
        if (text.Length > SchadenWerte.NotizMaxLaenge)
            throw new ArgumentException($"Die Notiz darf höchstens {SchadenWerte.NotizMaxLaenge} Zeichen haben.");

        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);
        IReadOnlyList<string?[]> rows;
        try
        {
            rows = await _client.Value.QueryAsync(StatusQuery, new string?[]
            {
                zugriff.UnternehmenId.ToString(CultureInfo.InvariantCulture),
                schadenId.ToString(CultureInfo.InvariantCulture),
                status, text, bisherigerStatus ?? "",
                BenutzerSitzung.AktuellerBenutzer is { } benutzer ? benutzer.Id.ToString(CultureInfo.InvariantCulture) : null,
                zugriff.Rolle
            }, cancellationToken);
        }
        catch (NeonSqlException exception) when (exception.Code == "42703")
        {
            // Migration 022 fehlt: Meldung so, dass der Dialog sie anzeigt.
            throw new ArgumentException(new SchadenMigrationFehltException(exception).Message, exception);
        }
        catch (NeonSqlException exception) when (exception.Code == "23514")
        {
            // Eine CHECK-Regel der Datenbank lehnt den Statuswert ab.
            throw new ArgumentException($"Die Datenbank lehnt den Status „{status}“ ab. Bitte einen anderen Status wählen.", exception);
        }
        if (rows.Count != 1 || Required(rows[0], 0) != "1")
            throw new ArgumentException("Der Schaden wurde inzwischen von jemand anderem geändert oder gibt es nicht mehr. " +
                                        "Bitte „Aktualisieren“ und erneut versuchen.");
    }

    private static long Id(string?[] row, int index) => long.Parse(Required(row, index), CultureInfo.InvariantCulture);

    private static string Required(string?[] row, int index) => row[index]
        ?? throw new InvalidOperationException("In einem Pflichtfeld der Datenbank fehlt ein Wert.");
}

/// <summary>Migration 022 (behoben_am) fehlt noch. Die Meldung ist für die Oberfläche gedacht.</summary>
public sealed class SchadenMigrationFehltException : Exception
{
    public SchadenMigrationFehltException(Exception innerException)
        : base("In der Datenbank fehlen noch die Spalten für behobene Schäden. Bitte Services/022_schaden_behoben.sql " +
               "einmal im Neon SQL Editor ausführen und die Ansicht danach neu öffnen.", innerException) { }
}
