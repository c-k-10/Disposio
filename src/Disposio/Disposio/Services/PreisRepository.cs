using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Disposio.Models;

namespace Disposio.Services;

/// <summary>
/// Preisliste der Firma laden und die Entfernung einer Sendung bestimmen (US-36 #283–#285, Migration 027).
/// Die eigentliche Rechnung macht <see cref="PreisRechner"/>. Wie überall: erst die Rolle prüfen (hier Disponent),
/// dann nur die Firma aus dieser Prüfung verwenden.
/// </summary>
public sealed class PreisRepository
{
    private readonly Lazy<NeonSqlClient> _client = new(() => new NeonSqlClient());

    // Es gilt die Liste mit dem spätesten gueltig_ab, das nicht in der Zukunft liegt. $1 Firma.
    private const string ListeQuery = """
        SELECT p.preisliste_id, p.mindestpreis, p.volumenfaktor_kg_m3, p.umwegfaktor, p.mwst_satz
        FROM public.preisliste p
        WHERE p.unternehmen_id = $1::bigint AND p.gueltig_ab <= (now() AT TIME ZONE 'Europe/Berlin')::date
        ORDER BY p.gueltig_ab DESC
        LIMIT 1
        """;

    private const string KlassenQuery = """
        SELECT bis_kg, bezeichnung, grundpreis, preis_je_km, maut_je_km
        FROM public.preisliste_gewichtsklasse WHERE preisliste_id = $1::bigint ORDER BY bis_kg
        """;

    private const string ZuschlaegeQuery = """
        SELECT code, bezeichnung, art, wert, mindestbetrag, bedingung
        FROM public.preisliste_zuschlag WHERE preisliste_id = $1::bigint ORDER BY code
        """;

    // ---- G03 „Preisliste“ (US-36 #284): Versionen ansehen (Inhaber, Kundenadmin), neue anlegen (nur Inhaber) ----

    // Alle Versionen der Firma, neueste zuerst. Bis = Tag vor der nächsten Version. $1 Firma.
    private const string VersionenQuery = """
        SELECT p.preisliste_id, p.name, to_char(p.gueltig_ab, 'YYYY-MM-DD'),
               to_char(lead(p.gueltig_ab) OVER (ORDER BY p.gueltig_ab) - 1, 'YYYY-MM-DD'),
               to_char((now() AT TIME ZONE 'Europe/Berlin')::date, 'YYYY-MM-DD')
        FROM public.preisliste p
        WHERE p.unternehmen_id = $1::bigint
        ORDER BY p.gueltig_ab DESC
        """;

    // Kopf einer Version, nur aus der eigenen Firma. $1 Firma, $2 Version.
    private const string KopfQuery = """
        SELECT p.preisliste_id, p.mindestpreis, p.volumenfaktor_kg_m3, p.umwegfaktor, p.mwst_satz
        FROM public.preisliste p
        WHERE p.unternehmen_id = $1::bigint AND p.preisliste_id = $2::bigint
        """;

    // Neue Version anlegen ($2 NULL) oder geplante Version ändern ($2 = Id; nur solange sie noch nicht gilt).
    // Klassen/Zuschläge: Klassen, die es nicht mehr gibt, löschen; alle anderen einfügen oder ändern. Die Schlüssel
    // von Löschen und Einfügen überschneiden sich nie, deshalb geht das in einem Befehl. Mit Aktionsprotokoll.
    // $1 Firma, $2 Version oder NULL, $3 Daten (JSON), $4 Konto, $5 Rolle.
    private const string SpeichernQuery = """
        WITH d AS (
            SELECT * FROM jsonb_to_record($3::jsonb) AS x(name text, gueltig_ab date, mindestpreis numeric,
                volumenfaktor numeric, umwegfaktor numeric, mwst numeric)
        ), heute AS (SELECT (now() AT TIME ZONE 'Europe/Berlin')::date AS tag
        ), neu AS (
            INSERT INTO public.preisliste (unternehmen_id, name, gueltig_ab, mindestpreis, volumenfaktor_kg_m3, umwegfaktor, mwst_satz)
            SELECT $1::bigint, d.name, d.gueltig_ab, d.mindestpreis, d.volumenfaktor, d.umwegfaktor, d.mwst
            FROM d, heute WHERE $2::bigint IS NULL AND d.gueltig_ab > heute.tag
            RETURNING preisliste_id
        ), geaendert AS (
            UPDATE public.preisliste p
            SET name = d.name, gueltig_ab = d.gueltig_ab, mindestpreis = d.mindestpreis, volumenfaktor_kg_m3 = d.volumenfaktor,
                umwegfaktor = d.umwegfaktor, mwst_satz = d.mwst
            FROM d, heute
            WHERE $2::bigint IS NOT NULL AND p.preisliste_id = $2::bigint AND p.unternehmen_id = $1::bigint
              AND p.gueltig_ab > heute.tag AND d.gueltig_ab > heute.tag
            RETURNING p.preisliste_id
        ), ziel AS (
            SELECT preisliste_id FROM neu UNION ALL SELECT preisliste_id FROM geaendert
        ), k AS (
            SELECT * FROM jsonb_to_recordset($3::jsonb -> 'klassen') AS x(bis_kg numeric, bezeichnung text, grundpreis numeric,
                preis_je_km numeric, maut_je_km numeric)
        ), z AS (
            SELECT * FROM jsonb_to_recordset($3::jsonb -> 'zuschlaege') AS x(code text, bezeichnung text, bedingung text, art text,
                wert numeric, mindestbetrag numeric)
        ), k_weg AS (
            DELETE FROM public.preisliste_gewichtsklasse g USING ziel
            WHERE g.preisliste_id = ziel.preisliste_id AND g.bis_kg NOT IN (SELECT bis_kg FROM k)
            RETURNING 1
        ), k_neu AS (
            INSERT INTO public.preisliste_gewichtsklasse (preisliste_id, bis_kg, bezeichnung, grundpreis, preis_je_km, maut_je_km)
            SELECT ziel.preisliste_id, k.bis_kg, k.bezeichnung, k.grundpreis, k.preis_je_km, k.maut_je_km FROM ziel, k
            ON CONFLICT (preisliste_id, bis_kg) DO UPDATE SET bezeichnung = EXCLUDED.bezeichnung, grundpreis = EXCLUDED.grundpreis,
                preis_je_km = EXCLUDED.preis_je_km, maut_je_km = EXCLUDED.maut_je_km
            RETURNING 1
        ), z_neu AS (
            INSERT INTO public.preisliste_zuschlag (preisliste_id, code, bezeichnung, bedingung, art, wert, mindestbetrag)
            SELECT ziel.preisliste_id, z.code, z.bezeichnung, z.bedingung, z.art, z.wert, z.mindestbetrag FROM ziel, z
            ON CONFLICT (preisliste_id, code) DO UPDATE SET wert = EXCLUDED.wert, mindestbetrag = EXCLUDED.mindestbetrag
            RETURNING 1
        ), protokoll AS (
            INSERT INTO public.aktionsprotokoll (akteur_art, aktion, ergebnis, detail, unternehmen_id, abteilung_id, benutzer_id, rolle)
            SELECT 'Benutzer', CASE WHEN $2::bigint IS NULL THEN 'Preisliste angelegt' ELSE 'Preisliste geändert' END, 'Gespeichert',
                   d.name || ', gültig ab ' || to_char(d.gueltig_ab, 'DD.MM.YYYY'), $1::bigint, NULL, $4::bigint, $5::varchar
            FROM d, ziel
            RETURNING 1
        )
        SELECT preisliste_id, (SELECT count(*) FROM k_weg), (SELECT count(*) FROM k_neu), (SELECT count(*) FROM z_neu),
               (SELECT count(*) FROM protokoll)
        FROM ziel
        """;

    // Geplante Version löschen (Klassen und Zuschläge gehen mit, ON DELETE CASCADE). $1 Firma, $2 Version, $3 Konto, $4 Rolle.
    private const string LoeschenQuery = """
        WITH weg AS (
            DELETE FROM public.preisliste p
            WHERE p.preisliste_id = $2::bigint AND p.unternehmen_id = $1::bigint
              AND p.gueltig_ab > (now() AT TIME ZONE 'Europe/Berlin')::date
            RETURNING p.name, p.gueltig_ab
        ), protokoll AS (
            INSERT INTO public.aktionsprotokoll (akteur_art, aktion, ergebnis, detail, unternehmen_id, abteilung_id, benutzer_id, rolle)
            SELECT 'Benutzer', 'Preisliste gelöscht', 'Gelöscht', w.name || ', gültig ab ' || to_char(w.gueltig_ab, 'DD.MM.YYYY'),
                   $1::bigint, NULL, $3::bigint, $4::varchar
            FROM weg w
            RETURNING 1
        )
        SELECT count(*) FROM weg
        """;

    /// <summary>Alle Versionen und das heutige Datum (deutsche Zeit). Inhaber und Kundenadmin, auch bei gesperrter Firma.</summary>
    public async Task<(IReadOnlyList<PreislisteVersion> Versionen, DateOnly Heute)> VersionenLadenAsync(CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.StatistikZugriffPruefenAsync(cancellationToken);
        var rows = await Abfrage(VersionenQuery, new string?[] { Text(zugriff.UnternehmenId) }, cancellationToken);
        DateOnly heute = DateOnly.FromDateTime(DateTime.Now);
        var versionen = new List<PreislisteVersion>();
        foreach (string?[] r in rows)
        {
            heute = Datum(Pflicht(r, 4));
            versionen.Add(new PreislisteVersion(long.Parse(Pflicht(r, 0), CultureInfo.InvariantCulture), Pflicht(r, 1),
                Datum(Pflicht(r, 2)), r[3] is string bis ? Datum(bis) : null));
        }
        return (versionen, heute);
    }

    /// <summary>Werte einer Version der eigenen Firma.</summary>
    public async Task<Preisliste> VersionLadenAsync(long id, CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.StatistikZugriffPruefenAsync(cancellationToken);
        var kopf = await Abfrage(KopfQuery, new string?[] { Text(zugriff.UnternehmenId), Text(id) }, cancellationToken);
        if (kopf.Count == 0)
            throw new ArgumentException("Diese Preisliste gibt es nicht (mehr).");
        return await DetailsAsync(kopf[0], cancellationToken);
    }

    /// <summary>Neue Version anlegen (id null) oder geplante ändern. Nur Inhaber/Geschäftsführer. Gibt die Id zurück.</summary>
    /// <exception cref="ArgumentException">Regel verletzt, Datum schon belegt oder Version gilt schon.</exception>
    public async Task<long> SpeichernAsync(long? id, string name, DateOnly gueltigAb, Preisliste werte,
        CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(FirmenRolle.Inhaber, cancellationToken);
        DateOnly heute = (await VersionenLadenAsync(cancellationToken)).Heute;
        PreislisteRegeln.Pruefen(name, gueltigAb, heute, werte);

        string daten = JsonSerializer.Serialize(new
        {
            name = name.Trim(),
            gueltig_ab = gueltigAb.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            mindestpreis = werte.Mindestpreis,
            volumenfaktor = werte.VolumenfaktorKgJeM3,
            umwegfaktor = werte.Umwegfaktor,
            mwst = werte.MwstSatz,
            klassen = werte.Klassen.OrderBy(k => k.BisKg).Select(k => new
            {
                bis_kg = k.BisKg, bezeichnung = k.Bezeichnung.Trim(), grundpreis = k.Grundpreis,
                preis_je_km = k.PreisJeKm, maut_je_km = k.MautJeKm
            }),
            zuschlaege = werte.Zuschlaege.Values.Select(z => new
            {
                code = z.Code, bezeichnung = z.Bezeichnung, bedingung = z.Bedingung, art = z.Art,
                wert = z.Wert, mindestbetrag = z.Mindestbetrag
            })
        });
        try
        {
            var rows = await _client.Value.QueryAsync(SpeichernQuery, new string?[]
            {
                Text(zugriff.UnternehmenId), id is long v ? Text(v) : null, daten,
                BenutzerSitzung.AktuellerBenutzer is { } b ? Text(b.Id) : null, zugriff.Rolle
            }, cancellationToken);
            if (rows.Count == 0)
                throw new ArgumentException(id is null
                    ? "Die Preisliste wurde nicht gespeichert: „Gültig ab“ muss in der Zukunft liegen."
                    : "Diese Version gilt inzwischen schon und kann nicht mehr geändert werden. Legen Sie eine neue Version an.");
            return long.Parse(Pflicht(rows[0], 0), CultureInfo.InvariantCulture);
        }
        catch (NeonSqlException exception) when (exception.Code == "23505")
        {
            throw new ArgumentException(
                $"Für den {gueltigAb.ToString("dd.MM.yyyy", CultureInfo.GetCultureInfo("de-DE"))} gibt es schon eine Preisliste. Bitte ein anderes Datum wählen.");
        }
    }

    /// <summary>Geplante Version löschen. Nur Inhaber/Geschäftsführer.</summary>
    /// <exception cref="ArgumentException">Version gilt schon oder gibt es nicht.</exception>
    public async Task LoeschenAsync(long id, CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(FirmenRolle.Inhaber, cancellationToken);
        var rows = await _client.Value.QueryAsync(LoeschenQuery, new string?[]
        {
            Text(zugriff.UnternehmenId), Text(id), BenutzerSitzung.AktuellerBenutzer is { } b ? Text(b.Id) : null, zugriff.Rolle
        }, cancellationToken);
        if (rows.Count == 0 || Pflicht(rows[0], 0) == "0")
            throw new ArgumentException("Nur geplante Versionen, die noch nicht gelten, können gelöscht werden.");
    }

    private async Task<IReadOnlyList<string?[]>> Abfrage(string query, string?[] parameter, CancellationToken cancellationToken)
    {
        try
        {
            return await _client.Value.QueryAsync(query, parameter, cancellationToken);
        }
        catch (NeonSqlException exception) when (exception.Code is "42P01" or "42703")
        {
            throw new PreislisteFehltException(
                "Die Preisliste ist noch nicht eingerichtet: Bitte Services/027_preisliste.sql im Neon SQL Editor ausführen.", exception);
        }
    }

    // Klassen und Zuschläge zu einem Kopf (Id, Mindestpreis, Volumenfaktor, Umwegfaktor, MwSt) laden.
    private async Task<Preisliste> DetailsAsync(string?[] k, CancellationToken cancellationToken)
    {
        string id = Pflicht(k, 0);
        var klassen = await Abfrage(KlassenQuery, new string?[] { id }, cancellationToken);
        var zuschlaege = await Abfrage(ZuschlaegeQuery, new string?[] { id }, cancellationToken);
        return new Preisliste(
            long.Parse(id, CultureInfo.InvariantCulture),
            Zahl(k, 1), Zahl(k, 2), Zahl(k, 3), Zahl(k, 4),
            klassen.Select(r => new PreisGewichtsklasse(Zahl(r, 0), Pflicht(r, 1), Zahl(r, 2), Zahl(r, 3), Zahl(r, 4))).ToArray(),
            zuschlaege.Select(r => new PreisZuschlag(Pflicht(r, 0), Pflicht(r, 1), Pflicht(r, 2), Zahl(r, 3),
                    r[4] is string min ? decimal.Parse(min, CultureInfo.InvariantCulture) : null, r[5] ?? ""))
                .ToDictionary(z => z.Code));
    }

    private static DateOnly Datum(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Die gültige Preisliste der Firma.</summary>
    /// <exception cref="PreislisteFehltException">Migration 027 fehlt oder die Firma hat keine gültige Preisliste.</exception>
    public async Task<Preisliste> LadenAsync(CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(FirmenRolle.Disponent, cancellationToken);
        try
        {
            var kopf = await _client.Value.QueryAsync(ListeQuery, new string?[] { Text(zugriff.UnternehmenId) }, cancellationToken);
            if (kopf.Count == 0)
                throw new PreislisteFehltException("Für Ihre Firma ist noch keine gültige Preisliste hinterlegt.");
            return await DetailsAsync(kopf[0], cancellationToken);
        }
        catch (NeonSqlException exception) when (exception.Code is "42P01" or "42703")
        {
            throw new PreislisteFehltException(
                "Die Preisliste ist noch nicht eingerichtet: Bitte Services/027_preisliste.sql im Neon SQL Editor ausführen.", exception);
        }
    }

    private static decimal Zahl(string?[] r, int i) => decimal.Parse(Pflicht(r, i), CultureInfo.InvariantCulture);

    private static string Pflicht(string?[] r, int i) => r[i]
        ?? throw new InvalidOperationException("In einem Pflichtfeld der Preisliste fehlt ein Wert.");

    private static string Text(long wert) => wert.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Keine Preisliste verfügbar. Die Meldung ist für die Oberfläche gedacht.</summary>
public sealed class PreislisteFehltException : Exception
{
    public PreislisteFehltException(string message, Exception? innerException = null) : base(message, innerException) { }
}

/// <summary>
/// Straßen-km zwischen Abhol- und Lieferadresse für den Preis (Z: „Entfernung“ im Sheet). Wie in D02:
/// Adressen über TomTom suchen, dann eine Lkw-Route ohne Verkehr. Klappt nur die Route nicht, gilt die
/// Luftlinie × Umwegfaktor der Preisliste (geschätzt). Werden die Adressen nicht gefunden, gibt es keinen Preis.
/// Ergebnisse werden für die Sitzung gemerkt, damit Zusammenfassung und Speichern nicht doppelt fragen.
/// Der Schlüssel steckt in den Adressen und wird deshalb nie in Meldungen geschrieben.
/// </summary>
public static class Entfernungsrechner
{
    private static readonly HttpClient Http = new()
    {
        BaseAddress = new Uri("https://api.tomtom.com/"),
        Timeout = TimeSpan.FromSeconds(15)
    };

    private static readonly ConcurrentDictionary<string, (decimal Km, bool Geschaetzt)> Speicher = new();

    /// <exception cref="EntfernungException">Kein Schlüssel, Adresse nicht gefunden oder TomTom nicht erreichbar.</exception>
    public static async Task<(decimal Km, bool Geschaetzt)> BerechnenAsync(string von, string nach, decimal umwegfaktor,
        CancellationToken cancellationToken = default)
    {
        string schluesselSpeicher = $"{von.Trim().ToLowerInvariant()}|{nach.Trim().ToLowerInvariant()}|{umwegfaktor}";
        if (Speicher.TryGetValue(schluesselSpeicher, out var gemerkt))
            return gemerkt;

        string key = TomTomKonfiguration.SchluesselLesen()
            ?? throw new EntfernungException("Kein TomTom-Schlüssel hinterlegt – die Entfernung kann nicht berechnet werden.");

        (double Lat, double Lon) a = await SuchenAsync(von, key, "Abholadresse", cancellationToken);
        (double Lat, double Lon) b = await SuchenAsync(nach, key, "Lieferadresse", cancellationToken);

        (decimal Km, bool Geschaetzt) ergebnis;
        try
        {
            string weg = string.Create(CultureInfo.InvariantCulture, $"{a.Lat},{a.Lon}:{b.Lat},{b.Lon}");
            using JsonDocument route = await HolenAsync(
                $"routing/1/calculateRoute/{weg}/json?key={Uri.EscapeDataString(key)}&travelMode=truck&traffic=false", cancellationToken);
            double meter = route.RootElement.GetProperty("routes")[0].GetProperty("summary").GetProperty("lengthInMeters").GetDouble();
            ergebnis = (Math.Round((decimal)meter / 1000m, 1), false);
        }
        catch (Exception fehler) when (fehler is HttpRequestException or TaskCanceledException or KeyNotFoundException
                                           or InvalidOperationException or IndexOutOfRangeException or JsonException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw;
            ergebnis = (Math.Round((decimal)Luftlinie(a, b) * umwegfaktor, 1), true);
        }

        Speicher[schluesselSpeicher] = ergebnis;
        return ergebnis;
    }

    private static async Task<(double, double)> SuchenAsync(string adresse, string key, string feld, CancellationToken cancellationToken)
    {
        try
        {
            using JsonDocument json = await HolenAsync(
                $"search/2/geocode/{Uri.EscapeDataString(adresse.Trim())}.json?key={Uri.EscapeDataString(key)}&limit=1&language=de-DE",
                cancellationToken);
            JsonElement ergebnisse = json.RootElement.GetProperty("results");
            if (ergebnisse.GetArrayLength() == 0)
                throw new EntfernungException($"Die {feld} wurde auf der Karte nicht gefunden. Bitte Straße, PLZ und Ort prüfen.");
            JsonElement p = ergebnisse[0].GetProperty("position");
            return (p.GetProperty("lat").GetDouble(), p.GetProperty("lon").GetDouble());
        }
        catch (Exception fehler) when (fehler is HttpRequestException or TaskCanceledException or KeyNotFoundException
                                           or InvalidOperationException or JsonException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw;
            throw new EntfernungException("TomTom ist gerade nicht erreichbar – die Entfernung kann nicht berechnet werden.");
        }
    }

    private static async Task<JsonDocument> HolenAsync(string adresse, CancellationToken cancellationToken)
    {
        using HttpResponseMessage antwort = await Http.GetAsync(adresse, cancellationToken).ConfigureAwait(false);
        antwort.EnsureSuccessStatusCode();
        await using var inhalt = await antwort.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(inhalt, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    // Luftlinie in km (Haversine).
    private static double Luftlinie((double Lat, double Lon) a, (double Lat, double Lon) b)
    {
        const double Erdradius = 6371.0;
        double dLat = (b.Lat - a.Lat) * Math.PI / 180, dLon = (b.Lon - a.Lon) * Math.PI / 180;
        double h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                   + Math.Cos(a.Lat * Math.PI / 180) * Math.Cos(b.Lat * Math.PI / 180) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * Erdradius * Math.Asin(Math.Sqrt(h));
    }
}

/// <summary>Die Entfernung konnte nicht bestimmt werden. Die Meldung ist für die Oberfläche gedacht.</summary>
public sealed class EntfernungException : Exception
{
    public EntfernungException(string message) : base(message) { }
}
