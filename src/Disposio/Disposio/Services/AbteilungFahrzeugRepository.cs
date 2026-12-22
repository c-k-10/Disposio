using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Disposio.Models;

namespace Disposio.Services;

/// <summary>
/// Fahrzeuge der eigenen Abteilung für L02 (Liste) und L04 (Bearbeiten) des Abteilungsleiters.
/// Zuerst wird die Rolle Abteilungsleiter geprüft; danach gelten nur Firma und Abteilung aus dieser Prüfung,
/// nie eine Id aus der Oberfläche. Ein Fahrzeug einer anderen Abteilung wird weder gefunden noch geändert.
/// Anlegen gibt es hier bewusst nicht: Neue Fahrzeuge legt der Fuhrparkmanager an (F02).
/// </summary>
public sealed class AbteilungFahrzeugRepository
{
    private const FirmenRolle Rolle = FirmenRolle.Abteilungsleiter;

    private readonly Lazy<NeonSqlClient> _client = new(() => new NeonSqlClient());

    // Gleiche Spalten wie im FahrzeugRepository, damit L04 dasselbe Fahrzeug-Modell nutzt wie F02.
    private const string Spalten = """
        f.fahrzeug_id, f.kennzeichen, f.fahrzeugtyp, f.hersteller, f.modell, f.baujahr, f.kilometerstand,
        f.status, f.tuev_datum, f.aufbau, f.nutzlast_kg, f.nutzbare_laenge_m, f.innenbreite_m, f.innenhoehe_m,
        f.nutzbare_lademeter, f.ep_stellplaetze, f.solltemperatur_c, f.abteilung_id,
        (SELECT a.bezeichnung FROM public.abteilung a WHERE a.abteilung_id = f.abteilung_id), f.aktiv
        """;

    // $1 Firma, $2 Abteilung (NULL = ganze Firma, nur beim Admin-Zugang), $3 Tag.
    // Touren am Tag: Start bis Ende (deutsche Zeit) überdeckt den Tag, nicht storniert. Getrennt mit |.
    private const string ListeQuery = """
        SELECT f.fahrzeug_id, f.kennzeichen, f.fahrzeugtyp, f.aufbau, f.nutzlast_kg, f.nutzbare_lademeter,
               f.ep_stellplaetze, f.status, f.aktiv,
               (SELECT string_agg(t.tournummer, '|' ORDER BY t.startzeit) FROM public.tour t
                WHERE t.fahrzeug_id = f.fahrzeug_id AND t.unternehmen_id = $1::bigint
                  AND (t.startzeit AT TIME ZONE 'Europe/Berlin')::date <= $3::date
                  AND (COALESCE(t.endzeit, t.startzeit) AT TIME ZONE 'Europe/Berlin')::date >= $3::date
                  AND lower(COALESCE(t.status, '')) NOT LIKE '%storniert%'),
               EXISTS (SELECT 1 FROM public.wartung w
                       WHERE w.fahrzeug_id = f.fahrzeug_id AND w.status = 'Geplant' AND w.datum = $3::date)
        FROM public.fahrzeug f
        WHERE f.unternehmen_id = $1::bigint AND ($2::bigint IS NULL OR f.abteilung_id = $2::bigint)
        ORDER BY NOT f.aktiv, f.kennzeichen, f.fahrzeug_id
        """;

    /// <summary>
    /// Alle Fahrzeuge der Abteilung mit ihrem Stand am Tag. Null, wenn dem Konto keine Abteilung zugeordnet ist.
    /// </summary>
    public async Task<AbteilungFahrzeugListe?> ListeLadenAsync(DateOnly tag, CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);
        if (Zugriffsbereich(zugriff) is not { } bereich)
            return null;
        var (firma, abteilung, alle) = bereich;

        var namenTask = _client.Value.QueryAsync(
            "SELECT (SELECT a.bezeichnung FROM public.abteilung a WHERE a.abteilung_id = $2::bigint AND a.unternehmen_id = $1::bigint)",
            new string?[] { firma, abteilung }, cancellationToken);
        var listeTask = _client.Value.QueryAsync(ListeQuery,
            new string?[] { firma, abteilung, tag.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }, cancellationToken);
        await Task.WhenAll(namenTask, listeTask);

        var fahrzeuge = (await listeTask).Select(row => new AbteilungFahrzeug(
                long.Parse(Required(row, 0), CultureInfo.InvariantCulture),
                Required(row, 1), Required(row, 2), Required(row, 3),
                Kommazahl(row, 4), Kommazahl(row, 5),
                int.Parse(Required(row, 6), CultureInfo.InvariantCulture),
                Required(row, 7),
                Required(row, 8) == "t",
                row[9] is string touren ? touren.Split('|', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>(),
                Required(row, 10) == "t"))
            .ToArray();

        return new AbteilungFahrzeugListe((await namenTask)[0][0], alle, fahrzeuge);
    }

    /// <summary>Ein Fahrzeug der eigenen Abteilung für L04. Null, wenn es nicht (mehr) zur Abteilung gehört.</summary>
    public async Task<Fahrzeug?> LadenAsync(long fahrzeugId, CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);
        if (Zugriffsbereich(zugriff) is not { } bereich)
            return null;
        var (firma, abteilung, _) = bereich;

        var rows = await _client.Value.QueryAsync($"""
            SELECT {Spalten} FROM public.fahrzeug f
            WHERE f.fahrzeug_id = $1::bigint AND f.unternehmen_id = $2::bigint
              AND ($3::bigint IS NULL OR f.abteilung_id = $3::bigint)
            """, new string?[] { Text(fahrzeugId), firma, abteilung }, cancellationToken);
        return rows.Count == 1 ? ReadFahrzeug(rows[0]) : null;
    }

    /// <summary>
    /// L04: Status und Kapazitäten eines Fahrzeugs der eigenen Abteilung ändern, mit Eintrag im Aktionsprotokoll
    /// (inkl. Rolle, #222). Kennzeichen, Klasse, Aufbau und Abteilung bleiben unverändert.
    /// </summary>
    /// <exception cref="ArgumentException">Ungültige Eingaben, oder das Fahrzeug gehört nicht (mehr) zur Abteilung.</exception>
    public async Task<string> AendernAsync(long fahrzeugId, AbteilungFahrzeugAenderung aenderung, bool gekuehlt,
        CancellationToken cancellationToken = default)
    {
        AbteilungFahrzeugAenderung e = Pruefen(aenderung, gekuehlt);
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);
        if (Zugriffsbereich(zugriff) is not { } bereich)
            throw new ArgumentException("Ihrem Konto ist keine Abteilung zugeordnet. Bitte wenden Sie sich an Ihren Kundenadmin.");
        var (firma, abteilung, _) = bereich;

        // „vorher“ sieht den alten Status, damit das Protokoll einen Statuswechsel nennt.
        // Die Solltemperatur folgt dem gespeicherten Aufbau, nicht der Oberfläche.
        const string query = """
            WITH vorher AS (
                SELECT fahrzeug_id, status FROM public.fahrzeug
                WHERE fahrzeug_id = $1::bigint AND unternehmen_id = $2::bigint
                  AND ($3::bigint IS NULL OR abteilung_id = $3::bigint)
            ), geaendert AS (
                UPDATE public.fahrzeug f
                SET status = $4, nutzlast_kg = $5::numeric, nutzbare_laenge_m = $6::numeric, innenbreite_m = $7::numeric,
                    innenhoehe_m = $8::numeric, nutzbare_lademeter = $9::numeric, ep_stellplaetze = $10::integer,
                    solltemperatur_c = CASE WHEN f.aufbau = 'Frische' THEN $11::numeric ELSE NULL END
                FROM vorher v
                WHERE f.fahrzeug_id = v.fahrzeug_id
                RETURNING f.fahrzeug_id, f.kennzeichen, f.status, f.unternehmen_id, f.abteilung_id
            ), protokoll AS (
                INSERT INTO public.aktionsprotokoll (akteur_art, aktion, ergebnis, detail, unternehmen_id, abteilung_id, benutzer_id, rolle)
                SELECT CASE WHEN $12::bigint IS NULL THEN 'Entwicklungsansicht' ELSE 'Benutzer' END,
                       'Fahrzeug geändert', 'Gespeichert',
                       'Kennzeichen ' || g.kennzeichen || ' · Kapazität/Verfügbarkeit'
                           || CASE WHEN v.status IS DISTINCT FROM g.status THEN ' · Status ' || v.status || ' → ' || g.status ELSE '' END,
                       g.unternehmen_id, g.abteilung_id, $12::bigint, $13::varchar
                FROM geaendert g JOIN vorher v ON v.fahrzeug_id = g.fahrzeug_id
            )
            SELECT kennzeichen FROM geaendert
            """;
        var rows = await _client.Value.QueryAsync(query, new string?[]
        {
            Text(fahrzeugId), firma, abteilung,
            e.Status, Text(e.NutzlastKg), Text(e.NutzbareLaengeM), Text(e.InnenbreiteM), Text(e.InnenhoeheM),
            Text(e.NutzbareLademeter), e.EpStellplaetze.ToString(CultureInfo.InvariantCulture),
            e.SolltemperaturC is decimal temperatur ? Text(temperatur) : null,
            BenutzerSitzung.AktuellerBenutzer is { } benutzer ? Text(benutzer.Id) : null,
            zugriff.Rolle
        }, cancellationToken);
        if (rows.Count != 1)
            throw new ArgumentException("Das Fahrzeug gehört nicht mehr zu Ihrer Abteilung oder wurde gelöscht. Bitte laden Sie die Liste neu.");
        return Required(rows[0], 0);
    }

    // Firma und Abteilung aus der Rechteprüfung. Rolle null = Admin-Zugang: ganze Firma.
    // Ein echtes Konto ohne Abteilung bekommt null zurück und sieht keine Fahrzeuge.
    private static (string Firma, string? Abteilung, bool Alle)? Zugriffsbereich(FirmenZugriff zugriff)
    {
        bool alle = zugriff.Rolle is null;
        if (zugriff.AbteilungId is null && !alle)
            return null;
        return (Text(zugriff.UnternehmenId), zugriff.AbteilungId is long id ? Text(id) : null, alle);
    }

    // Dieselben Grenzen wie FahrzeugRepository.Pruefen (F02), damit beide Formulare gleich prüfen.
    private static AbteilungFahrzeugAenderung Pruefen(AbteilungFahrzeugAenderung e, bool gekuehlt)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!FahrzeugWerte.StatusImFormular.Contains(e.Status))
            throw new ArgumentException("Bitte einen Status auswählen.");
        if (e.EpStellplaetze is < 0 or > 100)
            throw new ArgumentException("Die Euro-Palettenstellplätze müssen zwischen 0 und 100 liegen.");
        Bereich(e.NutzlastKg, 0, 60_000, "Nutzlast (kg)");
        Bereich(e.NutzbareLaengeM, 0, 20, "Nutzbare Ladelänge (m)");
        Bereich(e.InnenbreiteM, 0, 3, "Innenbreite (m)");
        Bereich(e.InnenhoeheM, 0, 4, "Innenhöhe (m)");
        Bereich(e.NutzbareLademeter, 0, 20, "Nutzbare Lademeter");
        if (gekuehlt && e.SolltemperaturC is null)
            throw new ArgumentException("Bei einem gekühlten Aufbau ist die Solltemperatur Pflicht.");
        if (e.SolltemperaturC is decimal temperatur && (temperatur < -30 || temperatur > 30))
            throw new ArgumentException("Die Solltemperatur muss zwischen -30 und 30 °C liegen.");
        return gekuehlt ? e : e with { SolltemperaturC = null };
    }

    private static void Bereich(decimal wert, decimal minimum, decimal maximum, string feld)
    {
        if (wert < minimum || wert > maximum)
            throw new ArgumentException($"{feld} muss zwischen {minimum.ToString(CultureInfo.CurrentCulture)} und {maximum.ToString(CultureInfo.CurrentCulture)} liegen.");
    }

    // Wie FahrzeugRepository.ReadFahrzeug: Neon liefert Text, Zahlen mit Punkt, Wahrheitswerte als „t“/„f“.
    private static Fahrzeug ReadFahrzeug(string?[] row) => new(
        long.Parse(Required(row, 0), CultureInfo.InvariantCulture),
        Required(row, 1), Required(row, 2), Required(row, 3), Required(row, 4),
        int.Parse(Required(row, 5), CultureInfo.InvariantCulture),
        int.Parse(Required(row, 6), CultureInfo.InvariantCulture),
        Required(row, 7),
        DateOnly.Parse(Required(row, 8), CultureInfo.InvariantCulture),
        Required(row, 9),
        Kommazahl(row, 10), Kommazahl(row, 11), Kommazahl(row, 12), Kommazahl(row, 13), Kommazahl(row, 14),
        int.Parse(Required(row, 15), CultureInfo.InvariantCulture),
        row[16] is string temperatur ? decimal.Parse(temperatur, CultureInfo.InvariantCulture) : null,
        row[17] is string abteilungId ? long.Parse(abteilungId, CultureInfo.InvariantCulture) : null,
        row[18],
        Required(row, 19) == "t");

    private static decimal Kommazahl(string?[] row, int index) =>
        decimal.Parse(Required(row, index), NumberStyles.Number, CultureInfo.InvariantCulture);

    private static string Text(long wert) => wert.ToString(CultureInfo.InvariantCulture);

    private static string Text(decimal wert) => wert.ToString(CultureInfo.InvariantCulture);

    private static string Required(string?[] row, int index) => row[index]
        ?? throw new InvalidOperationException("In einem Pflichtfeld der Datenbank fehlt ein Wert.");
}
