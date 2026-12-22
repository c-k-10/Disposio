using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Disposio.Models;

namespace Disposio.Services;

/// <summary>
/// Eigene Benachrichtigungseinstellungen: Vorlaufzeiten (#209, Migration 025) und ausgeschaltete Arten
/// (US-35 #278–#282, Migration 026). Gespeichert pro Person in public.benachrichtigung_einstellung (#279). Es geht immer nur um die angemeldete
/// Person: Die Benutzer-Id kommt aus der Sitzung, nie aus der Oberfläche. Eine persönliche Einstellung, daher
/// kein Eintrag im Aktionsprotokoll der Firma.
/// </summary>
public sealed class BenachrichtigungEinstellungRepository
{
    private readonly Lazy<NeonSqlClient> _client = new(() => new NeonSqlClient());

    private const string LadenQuery = """
        SELECT dokument_tage, wartung_tage, wartung_km, array_to_string(aus, ',')
        FROM public.benachrichtigung_einstellung
        WHERE benutzer_id = $1::bigint
        """;

    private const string SpeichernQuery = """
        INSERT INTO public.benachrichtigung_einstellung (benutzer_id, dokument_tage, wartung_tage, wartung_km, aus)
        VALUES ($1::bigint, $2::int, $3::int, $4::int, string_to_array(NULLIF($5, ''), ','))
        ON CONFLICT (benutzer_id) DO UPDATE
            SET dokument_tage = EXCLUDED.dokument_tage, wartung_tage = EXCLUDED.wartung_tage,
                wartung_km = EXCLUDED.wartung_km, aus = COALESCE(EXCLUDED.aus, '{}'), geaendert_am = now()
        """;

    /// <summary>Ob jemand angemeldet ist, für den Einstellungen gespeichert werden können.</summary>
    public static bool Verfuegbar => BenutzerSitzung.AktuellerBenutzer is not null;

    /// <summary>Die eigene Einstellung oder die Voreinstellung (#281).</summary>
    /// <exception cref="BenachrichtigungTabelleFehltException">Migration 025 oder 026 fehlt.</exception>
    public async Task<BenachrichtigungEinstellung> LadenAsync(CancellationToken cancellationToken = default)
    {
        if (BenutzerSitzung.AktuellerBenutzer is not { } benutzer)
            return BenachrichtigungEinstellung.Standard;
        var rows = await Ausfuehren(LadenQuery, new string?[] { Text(benutzer.Id) }, cancellationToken);
        if (rows.Count == 0)
            return BenachrichtigungEinstellung.Standard;
        string?[] r = rows[0];
        string[] aus = string.IsNullOrEmpty(r[3]) ? Array.Empty<string>() : r[3]!.Split(',');
        return new BenachrichtigungEinstellung(Zahl(r[0]), Zahl(r[1]), Zahl(r[2]), aus);
    }

    /// <exception cref="ArgumentException">Werte außerhalb der Grenzen.</exception>
    /// <exception cref="InvalidOperationException">Niemand angemeldet (z. B. Vorschau).</exception>
    public async Task SpeichernAsync(BenachrichtigungEinstellung einstellung, CancellationToken cancellationToken = default)
    {
        einstellung.Pruefen();
        if (BenutzerSitzung.AktuellerBenutzer is not { } benutzer)
            throw new InvalidOperationException("Ohne Anmeldung können keine Einstellungen gespeichert werden.");
        await Ausfuehren(SpeichernQuery, new string?[]
        {
            Text(benutzer.Id), Text(einstellung.DokumentTage), Text(einstellung.WartungTage), Text(einstellung.WartungKm),
            // Nur bekannte Codes (Pruefen), daher ohne Komma oder Sonderzeichen.
            string.Join(",", einstellung.Aus.Distinct())
        }, cancellationToken);
    }

    private async Task<System.Collections.Generic.IReadOnlyList<string?[]>> Ausfuehren(string query, string?[] parameter,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _client.Value.QueryAsync(query, parameter, cancellationToken);
        }
        catch (NeonSqlException exception) when (exception.Code is "42P01" or "42703")
        {
            throw new BenachrichtigungTabelleFehltException(exception);
        }
    }

    private static string Text(long wert) => wert.ToString(CultureInfo.InvariantCulture);

    private static int Zahl(string? wert) => int.Parse(wert ?? "0", CultureInfo.InvariantCulture);
}
