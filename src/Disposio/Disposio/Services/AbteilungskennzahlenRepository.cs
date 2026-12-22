using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Disposio.Models;

namespace Disposio.Services;

/// <summary>
/// Daten für L05 „Kennzahlen der Abteilung“. Liest nur. Zuerst wird die Rolle Abteilungsleiter geprüft;
/// danach gelten nur Firma und Abteilung aus dieser Prüfung, nie eine Id aus der Oberfläche.
/// Geladen werden die abgeschlossenen Touren der Abteilung mit Start im Zeitraum (deutsche Zeit),
/// je Tour mit Zustellungen und Lademetern. Alle Kennzahlen rechnet danach <see cref="Abteilungskennzahlen"/>.
/// </summary>
public sealed class AbteilungskennzahlenRepository
{
    private const FirmenRolle Rolle = FirmenRolle.Abteilungsleiter;

    /// <summary>Längster auswertbarer Zeitraum. Ein Jahr bleibt so auch bei vielen Touren schnell.</summary>
    public const int MaximaleTage = 366;

    // Schutz gegen unerwartet große Antworten. Wird er erreicht, ist der Zeitraum zu groß.
    private const int MaximaleTouren = 20000;

    private readonly Lazy<NeonSqlClient> _client = new(() => new NeonSqlClient());

    // $1 Firma, $2 Abteilung. Genau eine Zeile.
    private const string NamenQuery = """
        SELECT (SELECT u.firmenname FROM public.unternehmen u WHERE u.unternehmen_id = $1::bigint),
               (SELECT a.bezeichnung FROM public.abteilung a
                WHERE a.abteilung_id = $2::bigint AND a.unternehmen_id = $1::bigint)
        """;

    // $1 Firma, $2 Abteilung (NULL = ganze Firma, nur beim Admin-Zugang), $3 von, $4 bis (beide eingeschlossen),
    // $5 Höchstzahl. Abgeschlossen wie in D04: Status enthält „abgeschlossen“ oder „beendet“.
    // Zustellung = Stopp der Art Zustellung oder Kombiniert. Gezählt werden alle Zustellungen; bewertet wird nur, was
    // Ist-Ankunft und Fensterende hat. Die Differenz zeigt L05 als Hinweis an (#219).
    // Lademeter wie in D05/D06: Anzahl × Länge × Breite / 2,4.
    private const string TourenQuery = """
        WITH t AS (
            SELECT t.tour_id, (t.startzeit AT TIME ZONE 'Europe/Berlin')::date AS tag,
                   COALESCE(NULLIF(btrim(concat_ws(' · ', f.fahrzeugtyp, f.aufbau)), ''), 'Ohne Fahrzeug') AS klasse,
                   f.nutzbare_lademeter
            FROM public.tour t
            LEFT JOIN public.fahrzeug f ON f.fahrzeug_id = t.fahrzeug_id AND f.unternehmen_id = t.unternehmen_id
            WHERE t.unternehmen_id = $1::bigint AND ($2::bigint IS NULL OR t.abteilung_id = $2::bigint)
              AND (t.startzeit AT TIME ZONE 'Europe/Berlin')::date BETWEEN $3::date AND $4::date
              AND lower(COALESCE(t.status, '')) SIMILAR TO '%(abgeschlossen|beendet)%'
        )
        SELECT to_char(t.tag, 'YYYY-MM-DD'), t.klasse,
               (SELECT count(*) FROM public.tourstopp s
                WHERE s.tour_id = t.tour_id AND s.art IN ('Zustellung', 'Kombiniert')),
               (SELECT count(*) FROM public.tourstopp s
                WHERE s.tour_id = t.tour_id AND s.art IN ('Zustellung', 'Kombiniert')
                  AND s.ist_ankunft IS NOT NULL AND s.zeitfenster_bis IS NOT NULL),
               (SELECT count(*) FROM public.tourstopp s
                WHERE s.tour_id = t.tour_id AND s.art IN ('Zustellung', 'Kombiniert')
                  AND s.ist_ankunft IS NOT NULL AND s.zeitfenster_bis IS NOT NULL
                  AND s.ist_ankunft <= s.zeitfenster_bis),
               (SELECT COALESCE(sum(a.anzahl * a.laenge_m * a.breite_m / 2.4), 0) FROM public.auftrag a
                WHERE a.tour_id = t.tour_id AND a.unternehmen_id = $1::bigint),
               NULLIF(t.nutzbare_lademeter, 0)
        FROM t
        ORDER BY t.tag, t.tour_id
        LIMIT $5::integer
        """;

    /// <summary>
    /// Lädt die Kennzahlen für Von–Bis. Null, wenn dem Konto des Abteilungsleiters keine Abteilung zugeordnet ist.
    /// </summary>
    /// <exception cref="ArgumentException">Zeitraum ungültig oder zu groß. Die Meldung ist für die Oberfläche gedacht.</exception>
    /// <exception cref="UnauthorizedAccessException">Rolle entzogen, Konto deaktiviert, Firma gesperrt oder abgemeldet.</exception>
    public async Task<Abteilungskennzahlen?> LadenAsync(DateOnly von, DateOnly bis, CancellationToken cancellationToken = default)
    {
        // Noch einmal unabhängig von der Oberfläche prüfen.
        if (bis < von)
            throw new ArgumentException("„Bis“ darf nicht vor „Von“ liegen.");
        if (bis.DayNumber - von.DayNumber + 1 > MaximaleTage)
            throw new ArgumentException($"Bitte höchstens {MaximaleTage} Tage auswerten.");

        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);

        // Rolle gesetzt = echtes Firmenkonto: ohne Abteilung keine Daten, kein Ausweichen auf die ganze Firma.
        // Rolle null = Admin-Zugang: keine eigene Abteilung, er sieht das ganze Unternehmen.
        bool alleAbteilungen = zugriff.Rolle is null;
        if (zugriff.AbteilungId is null && !alleAbteilungen)
            return null;

        string firma = Text(zugriff.UnternehmenId);
        string? abteilung = zugriff.AbteilungId is long id ? Text(id) : null;

        var namenTask = _client.Value.QueryAsync(NamenQuery, new string?[] { firma, abteilung }, cancellationToken);
        var tourenTask = _client.Value.QueryAsync(TourenQuery, new string?[]
        {
            firma, abteilung, Datum(von), Datum(bis), (MaximaleTouren + 1).ToString(CultureInfo.InvariantCulture)
        }, cancellationToken);
        await Task.WhenAll(namenTask, tourenTask);

        var rows = await tourenTask;
        if (rows.Count > MaximaleTouren)
            throw new ArgumentException("Im gewählten Zeitraum sind zu viele Touren. Bitte einen kürzeren Zeitraum wählen.");

        var touren = rows.Select(row => new KennzahlTour(
                DateOnly.ParseExact(Required(row, 0), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                Required(row, 1),
                Ganzzahl(row, 2),
                Ganzzahl(row, 3),
                Ganzzahl(row, 4),
                Kommazahl(Required(row, 5)),
                row[6] is string lademeter ? Kommazahl(lademeter) : null))
            .ToArray();

        string?[] namen = (await namenTask)[0];
        return new Abteilungskennzahlen(namen[1], namen[0] ?? "", alleAbteilungen, von, bis, touren);
    }

    private static string Datum(DateOnly tag) => tag.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static int Ganzzahl(string?[] row, int index) => int.Parse(Required(row, index), CultureInfo.InvariantCulture);

    // Neon liefert Zahlen als Text mit Punkt als Dezimaltrenner.
    private static decimal Kommazahl(string wert) => decimal.Parse(wert, NumberStyles.Number, CultureInfo.InvariantCulture);

    private static string Text(long wert) => wert.ToString(CultureInfo.InvariantCulture);

    private static string Required(string?[] row, int index) => row[index]
        ?? throw new InvalidOperationException("In einem Pflichtfeld der Datenbank fehlt ein Wert.");
}
