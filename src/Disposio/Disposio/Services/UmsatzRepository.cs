using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Disposio.Models;

namespace Disposio.Services;

/// <summary>
/// Umsatz aus den gespeicherten Sendungspreisen (US-36 #287, Migration 027). Liest nur.
/// G02: ganze Firma (Zugriff wie die Statistik). L05: nur Sendungen auf Touren der eigenen Abteilung
/// (Zugriff Abteilungsleiter, beim Admin-Zugang die ganze Firma). Unverplante Sendungen haben noch keine
/// Abteilung und erscheinen deshalb nur in G02, dort als „Noch nicht verplant“.
/// </summary>
public sealed class UmsatzRepository
{
    private readonly Lazy<NeonSqlClient> _client = new(() => new NeonSqlClient());

    // $1 Firma, $2 Abteilung (NULL = alle), $3 von, $4 bis (beide eingeschlossen, nach Lieferdatum), $5 mit Abteilungen.
    // Zeilen: 'summe' (mit Preis, ohne Preis, Summe), die 5 umsatzstärksten Kunden, die Abteilungen und der Umsatz je Liefertag.
    private const string Query = """
        WITH s AS (
            SELECT a.preis_netto, a.lieferdatum,
                   COALESCE(NULLIF(btrim(k.firmenname), ''), 'Ohne Kunde') AS kunde,
                   COALESCE(ab.bezeichnung, CASE WHEN a.tour_id IS NULL THEN 'Noch nicht verplant' ELSE 'Ohne Abteilung' END) AS abteilung
            FROM public.auftrag a
            LEFT JOIN public.kunde k ON k.kunde_id = a.kunde_id AND k.unternehmen_id = a.unternehmen_id
            LEFT JOIN public.tour t ON t.tour_id = a.tour_id AND t.unternehmen_id = a.unternehmen_id
            LEFT JOIN public.abteilung ab ON ab.abteilung_id = t.abteilung_id AND ab.unternehmen_id = a.unternehmen_id
            WHERE a.unternehmen_id = $1::bigint
              AND a.lieferdatum BETWEEN $3::date AND $4::date
              AND NOT (lower(COALESCE(a.status, '')) SIMILAR TO '%(storniert|abgelehnt)%')
              AND ($2::bigint IS NULL OR t.abteilung_id = $2::bigint)
        )
        SELECT 'summe'::text, NULL::text, count(*) FILTER (WHERE preis_netto IS NOT NULL),
               count(*) FILTER (WHERE preis_netto IS NULL), COALESCE(sum(preis_netto), 0)
        FROM s
        UNION ALL
        (SELECT 'kunde', kunde, count(*), 0, sum(preis_netto)
         FROM s WHERE preis_netto IS NOT NULL GROUP BY kunde ORDER BY 5 DESC, 2 LIMIT 5)
        UNION ALL
        (SELECT 'abteilung', abteilung, count(*), 0, sum(preis_netto)
         FROM s WHERE preis_netto IS NOT NULL AND $5::boolean GROUP BY abteilung ORDER BY 5 DESC, 2)
        UNION ALL
        (SELECT 'tag', to_char(lieferdatum, 'YYYY-MM-DD'), count(*), 0, sum(preis_netto)
         FROM s WHERE preis_netto IS NOT NULL GROUP BY lieferdatum)
        """;

    /// <summary>G02: Umsatz der ganzen Firma, aufgeteilt nach Kunde und Abteilung.</summary>
    /// <exception cref="UmsatzNichtVerfuegbarException">Migration 027 fehlt.</exception>
    public async Task<UmsatzAuswertung> FirmaLadenAsync(DateOnly von, DateOnly bis, CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.StatistikZugriffPruefenAsync(cancellationToken);
        return await MitVorzeitraumAsync(zugriff.UnternehmenId, null, von, bis, mitAbteilungen: true, cancellationToken);
    }

    /// <summary>L05: Umsatz der eigenen Abteilung, aufgeteilt nach Kunde. Null ohne zugeordnete Abteilung.</summary>
    /// <exception cref="UmsatzNichtVerfuegbarException">Migration 027 fehlt.</exception>
    public async Task<UmsatzAuswertung?> AbteilungLadenAsync(DateOnly von, DateOnly bis, CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(FirmenRolle.Abteilungsleiter, cancellationToken);
        bool alle = zugriff.Rolle is null;   // Admin-Zugang: ganze Firma, wie in L05
        if (zugriff.AbteilungId is null && !alle)
            return null;
        return await MitVorzeitraumAsync(zugriff.UnternehmenId, alle ? null : zugriff.AbteilungId, von, bis, mitAbteilungen: alle,
            cancellationToken);
    }

    // Zeitraum und Vorzeitraum (für den Vergleich in Grafik A) gleichzeitig laden.
    private async Task<UmsatzAuswertung> MitVorzeitraumAsync(long firma, long? abteilung, DateOnly von, DateOnly bis,
        bool mitAbteilungen, CancellationToken cancellationToken)
    {
        (DateOnly vorVon, DateOnly vorBis) = UmsatzAuswertung.Vorzeitraum(von, bis);
        Task<UmsatzAuswertung> jetzt = LadenAsync(firma, abteilung, von, bis, mitAbteilungen, cancellationToken);
        Task<UmsatzAuswertung> vorher = LadenAsync(firma, abteilung, vorVon, vorBis, false, cancellationToken);
        UmsatzAuswertung ergebnis = await jetzt;
        try
        {
            return ergebnis with { Vorher = await vorher };
        }
        catch (Exception fehler) when (fehler is not OperationCanceledException and not UnauthorizedAccessException)
        {
            return ergebnis;   // Ohne Vergleich ist die Auswertung trotzdem richtig.
        }
    }

    private async Task<UmsatzAuswertung> LadenAsync(long firma, long? abteilung, DateOnly von, DateOnly bis, bool mitAbteilungen,
        CancellationToken cancellationToken)
    {
        if (bis < von)
            throw new ArgumentException("„Bis“ darf nicht vor „Von“ liegen.");
        IReadOnlyList<string?[]> rows;
        try
        {
            rows = await _client.Value.QueryAsync(Query, new string?[]
            {
                firma.ToString(CultureInfo.InvariantCulture),
                abteilung?.ToString(CultureInfo.InvariantCulture),
                von.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                bis.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                mitAbteilungen ? "true" : "false"
            }, cancellationToken);
        }
        catch (NeonSqlException exception) when (exception.Code == "42703")
        {
            throw new UmsatzNichtVerfuegbarException(exception);
        }

        decimal summe = 0;
        int mitPreis = 0, ohnePreis = 0;
        var kunden = new List<UmsatzPosten>();
        var abteilungen = new List<UmsatzPosten>();
        var tage = new List<UmsatzTag>();
        foreach (string?[] r in rows)
        {
            int anzahl = int.Parse(r[2] ?? "0", CultureInfo.InvariantCulture);
            decimal netto = decimal.Parse(r[4] ?? "0", CultureInfo.InvariantCulture);
            switch (r[0])
            {
                case "summe":
                    mitPreis = anzahl;
                    ohnePreis = int.Parse(r[3] ?? "0", CultureInfo.InvariantCulture);
                    summe = netto;
                    break;
                case "kunde":
                    kunden.Add(new UmsatzPosten(r[1] ?? "", anzahl, netto));
                    break;
                case "abteilung":
                    abteilungen.Add(new UmsatzPosten(r[1] ?? "", anzahl, netto));
                    break;
                case "tag" when r[1] is string tag:
                    tage.Add(new UmsatzTag(DateOnly.ParseExact(tag, "yyyy-MM-dd", CultureInfo.InvariantCulture), netto));
                    break;
            }
        }
        return new UmsatzAuswertung(von, bis, summe, mitPreis, ohnePreis, kunden, abteilungen, tage);
    }
}

/// <summary>Die Preisspalten fehlen (Migration 027). Die Meldung ist für die Oberfläche gedacht.</summary>
public sealed class UmsatzNichtVerfuegbarException : Exception
{
    public UmsatzNichtVerfuegbarException(Exception innerException)
        : base("Der Umsatz ist noch nicht verfügbar: Bitte Services/027_preisliste.sql im Neon SQL Editor ausführen.", innerException) { }
}
