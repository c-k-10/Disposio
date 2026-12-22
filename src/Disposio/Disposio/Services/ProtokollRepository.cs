using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Disposio.Models;

namespace Disposio.Services;

/// <summary>
/// Liest das Aktionsprotokoll. Nur lesen: Einträge werden hier nie geändert oder gelöscht.
/// Der Kundenadmin sieht nur seine Firma (K05), der Abteilungsleiter nur seine Abteilung (L06),
/// der MegakrasserAdmin alle Firmen (Dashboard).
/// </summary>
public sealed class ProtokollRepository
{
    /// <summary>So viele Einträge lädt ein Klick auf „Mehr laden“.</summary>
    public const int Seitengroesse = 200;

    // Wie in den anderen Repositories erst beim ersten Zugriff verbinden.
    private readonly Lazy<NeonSqlClient> _client = new(() => new NeonSqlClient());

    /// <summary>K05: Einträge der eigenen Firma. Beim Admin-Zugang die Firma, in die der Admin schaut.</summary>
    public async Task<IReadOnlyList<ProtokollEintrag>> FirmaLadenAsync(int bereitsGeladen,
        CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(FirmenRolle.Kundenadmin, cancellationToken);
        return await LadenAsync(zugriff.UnternehmenId, null, mitErgebnis: false, bereitsGeladen, cancellationToken);
    }

    /// <summary>
    /// L06: Einträge, die die eigene Abteilung betreffen: Aktionen mit dieser Abteilung, zu Touren dieser Abteilung
    /// (z. B. Kundeninformationen mit Versandstatus) und Aktionen von Konten dieser Abteilung. Mit Ergebnis
    /// („Versand simuliert“, „Gesendet“ …), damit Entscheidungen und Versandstatus nachvollziehbar sind.
    /// Beim Admin-Zugang die ganze Firma. Ein Abteilungsleiter ohne Abteilung bekommt eine KeineAbteilungException.
    /// </summary>
    public async Task<IReadOnlyList<ProtokollEintrag>> AbteilungLadenAsync(int bereitsGeladen,
        CancellationToken cancellationToken = default)
    {
        FirmenZugriff zugriff = await AuthService.FirmenZugriffPruefenAsync(FirmenRolle.Abteilungsleiter, cancellationToken);
        if (zugriff.Rolle is not null && zugriff.AbteilungId is null)
            throw new KeineAbteilungException();
        return await LadenAsync(zugriff.UnternehmenId, zugriff.AbteilungId, mitErgebnis: true, bereitsGeladen, cancellationToken);
    }

    /// <summary>Dashboard: Einträge aller Firmen, nur für den MegakrasserAdmin.</summary>
    public async Task<IReadOnlyList<ProtokollEintrag>> AlleLadenAsync(int bereitsGeladen,
        CancellationToken cancellationToken = default)
    {
        await AuthService.DashboardZugriffPruefenAsync(cancellationToken);
        return await LadenAsync(null, null, mitErgebnis: false, bereitsGeladen, cancellationToken);
    }

    // firmaId null = alle Firmen (Dashboard). abteilungId gesetzt = nur Einträge dieser Abteilung (L06).
    private async Task<IReadOnlyList<ProtokollEintrag>> LadenAsync(long? firmaId, long? abteilungId, bool mitErgebnis,
        int bereitsGeladen, CancellationToken cancellationToken)
    {
        // Wer: Name des Kontos. Ein Plattformkonto (ohne Firma) wird als Disposio-Admin markiert.
        // Ohne Konto (Entwicklungsansicht) steht dort die Akteur-Art. Dahinter die Rolle, in der die Aktion
        // ausgeführt wurde (Migration 020, #222), z. B. „Max Muster (als Abteilungsleiter)“. Ältere Einträge ohne Rolle
        // zeigen nur den Namen.
        const string query = """
            SELECT p.zeitpunkt,
                   CASE WHEN b.benutzer_id IS NULL THEN p.akteur_art
                        WHEN b.unternehmen_id IS NULL THEN b.vorname || ' ' || b.nachname || ' (Disposio-Admin)'
                        ELSE b.vorname || ' ' || b.nachname
                             || COALESCE(' (als ' || CASE p.rolle WHEN 'Inhaber/Geschäftsführer' THEN 'Inhaber / Geschäftsführer'
                                                                  ELSE p.rolle END || ')', '') END,
                   u.firmenname, p.aktion,
                   COALESCE(p.detail, '')
                       || CASE WHEN $5::boolean AND COALESCE(p.ergebnis, '') NOT IN ('', 'Gespeichert')
                               THEN CASE WHEN COALESCE(p.detail, '') = '' THEN '' ELSE ' · ' END || 'Ergebnis: ' || p.ergebnis
                               ELSE '' END
            FROM public.aktionsprotokoll p
            LEFT JOIN public.benutzer b ON b.benutzer_id = p.benutzer_id
            LEFT JOIN public.unternehmen u ON u.unternehmen_id = p.unternehmen_id
            WHERE ($1::bigint IS NULL OR p.unternehmen_id = $1::bigint)
              AND ($4::bigint IS NULL
                   OR p.abteilung_id = $4::bigint
                   OR b.abteilung_id = $4::bigint
                   OR EXISTS (SELECT 1 FROM public.tour t
                              WHERE t.tour_id = p.tour_id AND t.abteilung_id = $4::bigint))
            ORDER BY p.zeitpunkt DESC
            LIMIT $2::integer OFFSET $3::integer
            """;
        var rows = await _client.Value.QueryAsync(query, new string?[]
        {
            firmaId?.ToString(CultureInfo.InvariantCulture),
            Seitengroesse.ToString(CultureInfo.InvariantCulture),
            bereitsGeladen.ToString(CultureInfo.InvariantCulture),
            abteilungId?.ToString(CultureInfo.InvariantCulture),
            mitErgebnis ? "true" : "false"
        }, cancellationToken);

        return rows.Select(row => new ProtokollEintrag(
            DateTimeOffset.Parse(row[0] ?? "", CultureInfo.InvariantCulture).LocalDateTime,
            row[1] ?? "–",
            row[2],
            row[3] ?? "",
            row[4] ?? "")).ToArray();
    }
}
