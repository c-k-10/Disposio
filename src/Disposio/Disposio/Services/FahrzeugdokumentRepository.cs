using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Disposio.Models;

namespace Disposio.Services;

/// <summary>
/// F07 „Fahrzeugdokumente“ (#191): Dokumente je Fahrzeug mit Nummer/Bezeichnung, Ablaufdatum und optional einer
/// Datei. Wie überall: erst die Rolle Fuhrparkmanager prüfen, dann nur Fahrzeuge dieser Firma.
/// Jede Änderung ist ein Befehl mit Eintrag im Aktionsprotokoll (inkl. Rolle, #222).
/// Dateien liegen wie die Frachtdokumente bei Cloudinary (Ordner disposio/&lt;Firma&gt;/fahrzeugdokument).
/// Braucht Migration 021_fahrzeugdokument.sql.
/// #194: FristenLadenAsync liefert die Termine aller Fahrzeuge für die Gesamtübersicht F10.
/// #195: VerlaengernAsync setzt nach einer Verlängerung das neue Ablaufdatum (optional neuer Nachweis).
/// </summary>
public sealed class FahrzeugdokumentRepository
{
    private const FirmenRolle Rolle = FirmenRolle.Fuhrparkmanager;

    private readonly Lazy<NeonSqlClient> _client = new(() => new NeonSqlClient());

    // $1 Firma.
    private const string FahrzeugeQuery = """
        SELECT f.fahrzeug_id, f.kennzeichen, f.aktiv FROM public.fahrzeug f
        WHERE f.unternehmen_id = $1::bigint
        ORDER BY NOT f.aktiv, f.kennzeichen, f.fahrzeug_id
        """;

    // $1 Firma, $2 Fahrzeug. Zuerst nach Ablaufdatum (bald ablaufende oben), Dokumente ohne Ablauf zuletzt.
    private const string LadenQuery = """
        SELECT d.fahrzeugdokument_id, d.fahrzeug_id, d.dokumentart, d.nummer, to_char(d.ablaufdatum, 'YYYY-MM-DD'),
               d.bemerkung, d.dateiname, d.dateireferenz, d.mime_typ, d.dateigroesse_bytes,
               to_char(d.erfasst_am AT TIME ZONE 'Europe/Berlin', 'YYYY-MM-DD HH24:MI'),
               NULLIF(btrim(concat_ws(' ', b.vorname, b.nachname)), '')
        FROM public.fahrzeugdokument d
        JOIN public.fahrzeug f ON f.fahrzeug_id = d.fahrzeug_id AND f.unternehmen_id = $1::bigint
        LEFT JOIN public.benutzer b ON b.benutzer_id = d.erfasst_von_benutzer_id
        WHERE d.fahrzeug_id = $2::bigint
        ORDER BY d.ablaufdatum NULLS LAST, d.dokumentart, d.fahrzeugdokument_id
        """;

    // #194 F10: $1 Firma. Alle Dokumente mit Ablaufdatum über den ganzen Fuhrpark, nach Datum sortiert.
    // Die ersten 12 Spalten wie in LadenQuery, dazu Kennzeichen und ob das Fahrzeug aktiv ist.
    private const string FristenQuery = """
        SELECT d.fahrzeugdokument_id, d.fahrzeug_id, d.dokumentart, d.nummer, to_char(d.ablaufdatum, 'YYYY-MM-DD'),
               d.bemerkung, d.dateiname, d.dateireferenz, d.mime_typ, d.dateigroesse_bytes,
               to_char(d.erfasst_am AT TIME ZONE 'Europe/Berlin', 'YYYY-MM-DD HH24:MI'),
               NULLIF(btrim(concat_ws(' ', b.vorname, b.nachname)), ''),
               f.kennzeichen, f.aktiv
        FROM public.fahrzeugdokument d
        JOIN public.fahrzeug f ON f.fahrzeug_id = d.fahrzeug_id AND f.unternehmen_id = $1::bigint
        LEFT JOIN public.benutzer b ON b.benutzer_id = d.erfasst_von_benutzer_id
        WHERE d.ablaufdatum IS NOT NULL
        ORDER BY d.ablaufdatum, f.kennzeichen, d.dokumentart, d.fahrzeugdokument_id
        """;

    // $1 Firma, $2 Fahrzeug, $3 Art, $4 Nummer, $5 Ablaufdatum, $6 Bemerkung, $7 Dateiname, $8 Adresse,
    // $9 MIME-Typ, $10 Bytes, $11 Konto, $12 Rolle. Ein fremdes Fahrzeug findet „f“ nicht: dann keine Zeile.
    private const string AnlegenQuery = """
        WITH f AS (
            SELECT fahrzeug_id, kennzeichen, unternehmen_id, abteilung_id FROM public.fahrzeug
            WHERE fahrzeug_id = $2::bigint AND unternehmen_id = $1::bigint
        ), neu AS (
            INSERT INTO public.fahrzeugdokument (fahrzeug_id, dokumentart, nummer, ablaufdatum, bemerkung,
                                                 dateiname, dateireferenz, mime_typ, dateigroesse_bytes, erfasst_von_benutzer_id)
            SELECT f.fahrzeug_id, $3::text, $4::text, $5::date, NULLIF($6::text, ''),
                   $7::text, $8::text, $9::text, $10::bigint, $11::bigint
            FROM f
            RETURNING fahrzeugdokument_id
        ), protokoll AS (
            INSERT INTO public.aktionsprotokoll (akteur_art, aktion, ergebnis, detail, unternehmen_id, abteilung_id, benutzer_id, rolle)
            SELECT CASE WHEN $11::bigint IS NULL THEN 'Entwicklungsansicht' ELSE 'Benutzer' END,
                   'Fahrzeugdokument erfasst', 'Gespeichert',
                   $3::text || ' „' || $4::text || '“ · Fahrzeug ' || f.kennzeichen
                       || COALESCE(' · gültig bis ' || to_char($5::date, 'DD.MM.YYYY'), ' · läuft nicht ab')
                       || CASE WHEN $8::text IS NULL THEN ' · ohne Datei' ELSE '' END,
                   f.unternehmen_id, f.abteilung_id, $11::bigint, $12::varchar
            FROM f, neu
        )
        SELECT fahrzeugdokument_id FROM neu
        """;

    // $1 Firma, $2 Dokument, $3 Art, $4 Nummer, $5 Ablaufdatum, $6 Bemerkung, $7 Dateiname, $8 Adresse, $9 MIME-Typ,
    // $10 Bytes, $11 Konto, $12 Rolle, $13 Datei: 'behalten', 'ersetzen' oder 'entfernen'.
    // Liefert die bisherige Dateiadresse, damit eine ersetzte oder entfernte Datei danach bei Cloudinary gelöscht wird.
    private const string AendernQuery = """
        WITH alt AS (
            SELECT d.fahrzeugdokument_id, d.dateireferenz AS alte_datei, f.kennzeichen, f.unternehmen_id, f.abteilung_id
            FROM public.fahrzeugdokument d
            JOIN public.fahrzeug f ON f.fahrzeug_id = d.fahrzeug_id
            WHERE d.fahrzeugdokument_id = $2::bigint AND f.unternehmen_id = $1::bigint
            FOR UPDATE OF d
        ), geaendert AS (
            UPDATE public.fahrzeugdokument d
            SET dokumentart = $3::text, nummer = $4::text, ablaufdatum = $5::date, bemerkung = NULLIF($6::text, ''),
                dateiname          = CASE $13::text WHEN 'behalten' THEN d.dateiname          ELSE $7::text END,
                dateireferenz      = CASE $13::text WHEN 'behalten' THEN d.dateireferenz      ELSE $8::text END,
                mime_typ           = CASE $13::text WHEN 'behalten' THEN d.mime_typ           ELSE $9::text END,
                dateigroesse_bytes = CASE $13::text WHEN 'behalten' THEN d.dateigroesse_bytes ELSE $10::bigint END,
                geaendert_am = now(), geaendert_von_benutzer_id = $11::bigint
            FROM alt
            WHERE d.fahrzeugdokument_id = alt.fahrzeugdokument_id
            RETURNING d.fahrzeugdokument_id
        ), protokoll AS (
            INSERT INTO public.aktionsprotokoll (akteur_art, aktion, ergebnis, detail, unternehmen_id, abteilung_id, benutzer_id, rolle)
            SELECT CASE WHEN $11::bigint IS NULL THEN 'Entwicklungsansicht' ELSE 'Benutzer' END,
                   'Fahrzeugdokument geändert', 'Gespeichert',
                   $3::text || ' „' || $4::text || '“ · Fahrzeug ' || alt.kennzeichen
                       || COALESCE(' · gültig bis ' || to_char($5::date, 'DD.MM.YYYY'), ' · läuft nicht ab')
                       || CASE $13::text WHEN 'ersetzen' THEN ' · Datei ersetzt' WHEN 'entfernen' THEN ' · Datei entfernt' ELSE '' END,
                   alt.unternehmen_id, alt.abteilung_id, $11::bigint, $12::varchar
            FROM alt, geaendert
        )
        SELECT alt.alte_datei FROM alt, geaendert
        """;

    // #195: $1 Firma, $2 Dokument, $3 bisheriges Ablaufdatum, $4 neues Ablaufdatum, $5 Dateiname, $6 Adresse,
    // $7 MIME-Typ, $8 Bytes, $9 Konto, $10 Rolle. Ohne neue Datei ($6 leer) bleibt die bisherige.
    // Schutz gegen gleichzeitiges Ändern: nur wenn das Ablaufdatum noch das angezeigte ist, sonst keine Zeile.
    // Liefert die bisherige Dateiadresse, damit eine ersetzte Datei danach bei Cloudinary gelöscht wird.
    private const string VerlaengernQuery = """
        WITH alt AS (
            SELECT d.fahrzeugdokument_id, d.dateireferenz AS alte_datei, d.dokumentart, d.nummer, d.ablaufdatum,
                   f.kennzeichen, f.unternehmen_id, f.abteilung_id
            FROM public.fahrzeugdokument d
            JOIN public.fahrzeug f ON f.fahrzeug_id = d.fahrzeug_id
            WHERE d.fahrzeugdokument_id = $2::bigint AND f.unternehmen_id = $1::bigint AND d.ablaufdatum = $3::date
            FOR UPDATE OF d
        ), geaendert AS (
            UPDATE public.fahrzeugdokument d
            SET ablaufdatum        = $4::date,
                dateiname          = CASE WHEN $6::text IS NULL THEN d.dateiname          ELSE $5::text END,
                dateireferenz      = CASE WHEN $6::text IS NULL THEN d.dateireferenz      ELSE $6::text END,
                mime_typ           = CASE WHEN $6::text IS NULL THEN d.mime_typ           ELSE $7::text END,
                dateigroesse_bytes = CASE WHEN $6::text IS NULL THEN d.dateigroesse_bytes ELSE $8::bigint END,
                geaendert_am = now(), geaendert_von_benutzer_id = $9::bigint
            FROM alt
            WHERE d.fahrzeugdokument_id = alt.fahrzeugdokument_id
            RETURNING d.fahrzeugdokument_id
        ), protokoll AS (
            INSERT INTO public.aktionsprotokoll (akteur_art, aktion, ergebnis, detail, unternehmen_id, abteilung_id, benutzer_id, rolle)
            SELECT CASE WHEN $9::bigint IS NULL THEN 'Entwicklungsansicht' ELSE 'Benutzer' END,
                   'Fahrzeugdokument verlängert', 'Gespeichert',
                   alt.dokumentart || ' „' || alt.nummer || '“ · Fahrzeug ' || alt.kennzeichen
                       || ' · gültig bis ' || to_char(alt.ablaufdatum, 'DD.MM.YYYY') || ' → ' || to_char($4::date, 'DD.MM.YYYY')
                       || CASE WHEN $6::text IS NULL THEN '' ELSE ' · neuer Nachweis' END,
                   alt.unternehmen_id, alt.abteilung_id, $9::bigint, $10::varchar
            FROM alt, geaendert
        )
        SELECT alt.alte_datei FROM alt, geaendert
        """;

    // $1 Firma, $2 Dokument, $3 Konto, $4 Rolle. Liefert die Dateiadresse (oder leer), damit sie gelöscht wird.
    private const string EntfernenQuery = """
        WITH weg AS (
            DELETE FROM public.fahrzeugdokument d
            USING public.fahrzeug f
            WHERE d.fahrzeugdokument_id = $2::bigint AND f.fahrzeug_id = d.fahrzeug_id AND f.unternehmen_id = $1::bigint
            RETURNING d.dateireferenz, d.dokumentart, d.nummer, f.kennzeichen, f.unternehmen_id, f.abteilung_id
        ), protokoll AS (
            INSERT INTO public.aktionsprotokoll (akteur_art, aktion, ergebnis, detail, unternehmen_id, abteilung_id, benutzer_id, rolle)
            SELECT CASE WHEN $3::bigint IS NULL THEN 'Entwicklungsansicht' ELSE 'Benutzer' END,
                   'Fahrzeugdokument entfernt', 'Gespeichert',
                   w.dokumentart || ' „' || w.nummer || '“ · Fahrzeug ' || w.kennzeichen,
                   w.unternehmen_id, w.abteilung_id, $3::bigint, $4::varchar
            FROM weg w
        )
        SELECT 1, dateireferenz FROM weg
        """;

    public async Task<IReadOnlyList<DokumentFahrzeug>> FahrzeugeLadenAsync(CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);
        var rows = await _client.Value.QueryAsync(FahrzeugeQuery, new string?[] { Text(zugriff.UnternehmenId) }, cancellationToken);
        return rows.Select(r => new DokumentFahrzeug(Id(r, 0), Required(r, 1), r[2] == "t")).ToArray();
    }

    /// <exception cref="FahrzeugdokumentTabelleFehltException">Migration 021 wurde noch nicht ausgeführt.</exception>
    public async Task<IReadOnlyList<Fahrzeugdokument>> LadenAsync(long fahrzeugId, CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);
        var rows = await Ausfuehren(LadenQuery, new string?[] { Text(zugriff.UnternehmenId), Text(fahrzeugId) }, cancellationToken);
        return rows.Select(Dokument).ToArray();
    }

    /// <summary>
    /// #194 F10: Alle Dokumente mit Ablaufdatum über den ganzen Fuhrpark der Firma, nach Ablaufdatum sortiert
    /// (abgelaufene zuerst). Dokumente ohne Ablaufdatum haben keinen Termin und fehlen deshalb.
    /// </summary>
    /// <exception cref="FahrzeugdokumentTabelleFehltException">Migration 021 wurde noch nicht ausgeführt.</exception>
    public async Task<IReadOnlyList<FuhrparkFrist>> FristenLadenAsync(CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);
        var rows = await Ausfuehren(FristenQuery, new string?[] { Text(zugriff.UnternehmenId) }, cancellationToken);
        return rows.Select(r => new FuhrparkFrist(Dokument(r), Required(r, 12), r[13] == "t")).ToArray();
    }

    // Die ersten 12 Spalten von LadenQuery bzw. FristenQuery.
    private static Fahrzeugdokument Dokument(string?[] r) => new(
        Id(r, 0), Id(r, 1), Required(r, 2), Required(r, 3),
        r[4] is string ablauf ? DateOnly.ParseExact(ablauf, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
        r[5], r[6], r[7], r[8],
        r[9] is string groesse ? long.Parse(groesse, CultureInfo.InvariantCulture) : null,
        DateTime.ParseExact(Required(r, 10), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        r[11]);

    /// <summary>Neues Dokument zum Fahrzeug, optional mit Datei. Die Datei wird zuerst hochgeladen.</summary>
    /// <exception cref="ArgumentException">Ungültige Eingaben oder Fahrzeug nicht (mehr) in der Firma.</exception>
    public async Task AnlegenAsync(long fahrzeugId, FahrzeugdokumentEingabe eingabe, FahrzeugdokumentDatei? datei,
        CancellationToken cancellationToken = default)
    {
        FahrzeugdokumentEingabe e = Pruefen(eingabe);
        string? mime = datei is null ? null : DateiPruefen(datei);
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);

        string? adresse = datei is null ? null : await HochladenAsync(zugriff, datei, mime!, cancellationToken);
        try
        {
            var rows = await Ausfuehren(AnlegenQuery, new string?[]
            {
                Text(zugriff.UnternehmenId), Text(fahrzeugId), e.Art, e.Nummer, Datum(e.Ablaufdatum), e.Bemerkung ?? "",
                datei is null ? null : Dateiname(datei.Name), adresse, mime,
                datei?.Inhalt.LongLength.ToString(CultureInfo.InvariantCulture),
                Konto(), zugriff.Rolle
            }, cancellationToken);
            if (rows.Count != 1)
                throw new ArgumentException("Das Fahrzeug gibt es in Ihrem Unternehmen nicht mehr. Bitte laden Sie die Ansicht neu.");
        }
        catch
        {
            // Nichts gespeichert: die eben hochgeladene Datei wieder entfernen.
            if (adresse is not null)
                await CloudinarySpeicher.LoeschenAsync(adresse, CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// Ändert Art, Nummer, Ablaufdatum und Bemerkung. Datei: neueDatei ersetzt die bisherige, dateiEntfernen entfernt
    /// sie, sonst bleibt sie. Die alte Datei wird erst nach dem erfolgreichen Speichern bei Cloudinary gelöscht.
    /// </summary>
    /// <exception cref="ArgumentException">Ungültige Eingaben oder Dokument nicht (mehr) vorhanden.</exception>
    public async Task AendernAsync(long dokumentId, FahrzeugdokumentEingabe eingabe, FahrzeugdokumentDatei? neueDatei,
        bool dateiEntfernen, CancellationToken cancellationToken = default)
    {
        FahrzeugdokumentEingabe e = Pruefen(eingabe);
        string? mime = neueDatei is null ? null : DateiPruefen(neueDatei);
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);

        string modus = neueDatei is not null ? "ersetzen" : dateiEntfernen ? "entfernen" : "behalten";
        string? adresse = neueDatei is null ? null : await HochladenAsync(zugriff, neueDatei, mime!, cancellationToken);
        IReadOnlyList<string?[]> rows;
        try
        {
            rows = await Ausfuehren(AendernQuery, new string?[]
            {
                Text(zugriff.UnternehmenId), Text(dokumentId), e.Art, e.Nummer, Datum(e.Ablaufdatum), e.Bemerkung ?? "",
                neueDatei is null ? null : Dateiname(neueDatei.Name), adresse, mime,
                neueDatei?.Inhalt.LongLength.ToString(CultureInfo.InvariantCulture),
                Konto(), zugriff.Rolle, modus
            }, cancellationToken);
            if (rows.Count != 1)
                throw new ArgumentException("Das Dokument gibt es nicht mehr. Bitte laden Sie die Ansicht neu.");
        }
        catch
        {
            if (adresse is not null)
                await CloudinarySpeicher.LoeschenAsync(adresse, CancellationToken.None);
            throw;
        }

        // Gespeichert: eine ersetzte oder entfernte Datei wird nicht mehr gebraucht.
        if (modus != "behalten" && rows[0][0] is string alteDatei)
            await CloudinarySpeicher.LoeschenAsync(alteDatei, CancellationToken.None);
    }

    /// <summary>
    /// #195: Verlängert ein Dokument: neues Ablaufdatum, optional ein neuer Nachweis, der die bisherige Datei ersetzt.
    /// bisher ist das Ablaufdatum, das der Nutzer gesehen hat. Hat es inzwischen jemand geändert, wird nichts gespeichert.
    /// </summary>
    /// <exception cref="ArgumentException">Ungültiges Datum, Datei ungültig oder Dokument inzwischen geändert/entfernt.</exception>
    public async Task VerlaengernAsync(long dokumentId, DateOnly bisher, DateOnly neu, FahrzeugdokumentDatei? neueDatei,
        CancellationToken cancellationToken = default)
    {
        VerlaengerungPruefen(bisher, neu, DateOnly.FromDateTime(DateTime.Today));
        string? mime = neueDatei is null ? null : DateiPruefen(neueDatei);
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);

        string? adresse = neueDatei is null ? null : await HochladenAsync(zugriff, neueDatei, mime!, cancellationToken);
        IReadOnlyList<string?[]> rows;
        try
        {
            rows = await Ausfuehren(VerlaengernQuery, new string?[]
            {
                Text(zugriff.UnternehmenId), Text(dokumentId), Datum(bisher), Datum(neu),
                neueDatei is null ? null : Dateiname(neueDatei.Name), adresse, mime,
                neueDatei?.Inhalt.LongLength.ToString(CultureInfo.InvariantCulture),
                Konto(), zugriff.Rolle
            }, cancellationToken);
            if (rows.Count != 1)
                throw new ArgumentException("Das Dokument wurde inzwischen geändert oder entfernt. Bitte laden Sie die Ansicht neu.");
        }
        catch
        {
            if (adresse is not null)
                await CloudinarySpeicher.LoeschenAsync(adresse, CancellationToken.None);
            throw;
        }

        // Gespeichert: der ersetzte Nachweis wird nicht mehr gebraucht.
        if (adresse is not null && rows[0][0] is string alteDatei)
            await CloudinarySpeicher.LoeschenAsync(alteDatei, CancellationToken.None);
    }

    /// <summary>#195: Das neue Ablaufdatum muss nach dem bisherigen und frühestens heute liegen (bis 2100).</summary>
    public static void VerlaengerungPruefen(DateOnly bisher, DateOnly neu, DateOnly heute)
    {
        if (neu <= bisher)
            throw new ArgumentException("Das neue Ablaufdatum muss nach dem bisherigen liegen.");
        if (neu < heute)
            throw new ArgumentException("Das neue Ablaufdatum darf nicht in der Vergangenheit liegen.");
        if (neu.Year > 2100)
            throw new ArgumentException("Bitte ein gültiges Ablaufdatum wählen (spätestens 2100).");
    }

    /// <exception cref="ArgumentException">Das Dokument gibt es nicht (mehr).</exception>
    public async Task EntfernenAsync(long dokumentId, CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(Rolle, cancellationToken);
        var rows = await Ausfuehren(EntfernenQuery,
            new string?[] { Text(zugriff.UnternehmenId), Text(dokumentId), Konto(), zugriff.Rolle }, cancellationToken);
        if (rows.Count != 1)
            throw new ArgumentException("Das Dokument gibt es nicht mehr. Bitte laden Sie die Ansicht neu.");
        if (rows[0][1] is string datei)
            await CloudinarySpeicher.LoeschenAsync(datei, CancellationToken.None);
    }

    /// <summary>Prüft die Eingaben unabhängig von der Oberfläche. Die Meldungen sind für die Anzeige gedacht.</summary>
    public static FahrzeugdokumentEingabe Pruefen(FahrzeugdokumentEingabe eingabe)
    {
        ArgumentNullException.ThrowIfNull(eingabe);
        string art = (eingabe.Art ?? "").Trim();
        if (art.Length is 0 or > 60)
            throw new ArgumentException("Bitte eine Dokumentart wählen.");
        string nummer = (eingabe.Nummer ?? "").Trim();
        if (nummer.Length == 0)
            throw new ArgumentException("Bitte eine Nummer oder Bezeichnung eingeben.");
        if (nummer.Length > FahrzeugdokumentWerte.NummerMaxLaenge)
            throw new ArgumentException($"Die Nummer/Bezeichnung darf höchstens {FahrzeugdokumentWerte.NummerMaxLaenge} Zeichen haben.");
        string bemerkung = (eingabe.Bemerkung ?? "").Trim();
        if (bemerkung.Length > FahrzeugdokumentWerte.BemerkungMaxLaenge)
            throw new ArgumentException($"Die Bemerkung darf höchstens {FahrzeugdokumentWerte.BemerkungMaxLaenge} Zeichen haben.");
        if (eingabe.Ablaufdatum is DateOnly datum && (datum.Year < 1990 || datum.Year > 2100))
            throw new ArgumentException("Bitte ein gültiges Ablaufdatum wählen (zwischen 1990 und 2100).");
        return new FahrzeugdokumentEingabe(art, nummer, eingabe.Ablaufdatum, bemerkung.Length == 0 ? null : bemerkung);
    }

    /// <summary>Prüft Größe und Typ der Datei und gibt den MIME-Typ zurück. Nur PDF, JPG und PNG.</summary>
    public static string DateiPruefen(FahrzeugdokumentDatei datei)
    {
        if (datei.Inhalt.Length == 0)
            throw new ArgumentException("Die Datei ist leer.");
        if (datei.Inhalt.Length > FahrzeugdokumentWerte.MaxBytes)
            throw new ArgumentException("Die Datei ist größer als 10 MB.");
        return datei.Inhalt switch
        {
            [0x25, 0x50, 0x44, 0x46, ..] => "application/pdf",
            [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
            [0x89, 0x50, 0x4E, 0x47, ..] => "image/png",
            _ => throw new ArgumentException("Nur PDF-, JPG- oder PNG-Dateien sind erlaubt.")
        };
    }

    private static async Task<string> HochladenAsync(FirmenZugriff zugriff, FahrzeugdokumentDatei datei, string mime,
        CancellationToken cancellationToken) =>
        await CloudinarySpeicher.HochladenAsync(datei.Inhalt, mime,
            $"disposio/{Text(zugriff.UnternehmenId)}/fahrzeugdokument", Guid.NewGuid().ToString("N"), cancellationToken);

    // Fehlt die Tabelle (42P01 = Tabelle unbekannt), wurde Migration 021 noch nicht ausgeführt.
    private async Task<IReadOnlyList<string?[]>> Ausfuehren(string query, string?[] parameter, CancellationToken cancellationToken)
    {
        try
        {
            return await _client.Value.QueryAsync(query, parameter, cancellationToken);
        }
        catch (NeonSqlException exception) when (exception.Code == "42P01")
        {
            throw new FahrzeugdokumentTabelleFehltException(exception);
        }
    }

    private static string Dateiname(string name)
    {
        string bereinigt = System.IO.Path.GetFileName(name).Trim();
        return bereinigt.Length <= 255 ? bereinigt : bereinigt[..255];
    }

    private static string? Datum(DateOnly? tag) => tag?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Konto() => BenutzerSitzung.AktuellerBenutzer is { } benutzer ? Text(benutzer.Id) : null;

    private static long Id(string?[] row, int index) => long.Parse(Required(row, index), CultureInfo.InvariantCulture);

    private static string Text(long wert) => wert.ToString(CultureInfo.InvariantCulture);

    private static string Required(string?[] row, int index) => row[index]
        ?? throw new InvalidOperationException("In einem Pflichtfeld der Datenbank fehlt ein Wert.");
}

/// <summary>Die Tabelle für Fahrzeugdokumente fehlt noch. Die Meldung ist für die Oberfläche gedacht.</summary>
public sealed class FahrzeugdokumentTabelleFehltException : Exception
{
    public FahrzeugdokumentTabelleFehltException(Exception innerException)
        : base("In der Datenbank fehlt noch die Tabelle für Fahrzeugdokumente. Bitte Services/021_fahrzeugdokument.sql " +
               "einmal im Neon SQL Editor ausführen und die Ansicht danach neu öffnen.", innerException) { }
}
