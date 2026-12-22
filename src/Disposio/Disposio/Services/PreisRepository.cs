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
        SELECT code, bezeichnung, art, wert, mindestbetrag
        FROM public.preisliste_zuschlag WHERE preisliste_id = $1::bigint ORDER BY code
        """;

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
            string?[] k = kopf[0];
            string id = Pflicht(k, 0);

            var klassen = await _client.Value.QueryAsync(KlassenQuery, new string?[] { id }, cancellationToken);
            var zuschlaege = await _client.Value.QueryAsync(ZuschlaegeQuery, new string?[] { id }, cancellationToken);
            return new Preisliste(
                long.Parse(id, CultureInfo.InvariantCulture),
                Zahl(k, 1), Zahl(k, 2), Zahl(k, 3), Zahl(k, 4),
                klassen.Select(r => new PreisGewichtsklasse(Zahl(r, 0), Pflicht(r, 1), Zahl(r, 2), Zahl(r, 3), Zahl(r, 4))).ToArray(),
                zuschlaege.Select(r => new PreisZuschlag(Pflicht(r, 0), Pflicht(r, 1), Pflicht(r, 2), Zahl(r, 3),
                        r[4] is string min ? decimal.Parse(min, CultureInfo.InvariantCulture) : null))
                    .ToDictionary(z => z.Code));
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
