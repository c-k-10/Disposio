using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Disposio.Models;

/// <summary>
/// Ein Schaden oder Mangel aus public.schadensmeldung für F08 „Schäden &amp; Mängel“ (#187). Die Fahrer-App
/// (Disposio.Api, MeldungEndpoints) schreibt Bauteil, Fahrbereit und Ort vorne in die Beschreibung:
/// „[Bauteil: Reifen/Felge] [Fahrbereit: nein] [Ort: A9 Höhe Allersberg] Text“. <see cref="Zerlegen"/> trennt das.
/// </summary>
public sealed record Schaden(
    long Id,
    DateOnly Datum,
    string Schadensart,
    string BeschreibungRoh,
    string Status,
    string? Notiz,
    decimal Kosten,
    long FahrzeugId,
    string Kennzeichen,
    string FahrzeugStatus,
    bool FahrzeugAktiv,
    string? Abteilung,
    string? Fahrer,
    string? Zustaendig,
    int Fotos,
    string? FotoAdresse,
    string? FotoMimeTyp,
    string? FotoName,
    DateTime? BehobenAm = null,
    string? BehobenVon = null)
{
    private static readonly Regex Vorspann = new(@"^\s*\[(Bauteil|Fahrbereit|Ort):\s*([^\]]*)\]\s*", RegexOptions.Compiled);

    public bool IstOffen => MeldungWerte.IstOffen(Status);

    /// <summary>Bauteil, Fahrbereit (null = unbekannt), Ort und der eigentliche Text der Beschreibung.</summary>
    public (string? Bauteil, bool? Fahrbereit, string? Ort, string Text) Zerlegen()
    {
        string? bauteil = null, ort = null;
        bool? fahrbereit = null;
        string rest = BeschreibungRoh ?? "";
        for (Match m = Vorspann.Match(rest); m.Success; m = Vorspann.Match(rest))
        {
            string wert = m.Groups[2].Value.Trim();
            switch (m.Groups[1].Value)
            {
                case "Bauteil": bauteil = wert.Length == 0 ? null : wert; break;
                case "Ort": ort = wert.Length == 0 ? null : wert; break;
                case "Fahrbereit":
                    fahrbereit = wert.Equals("ja", StringComparison.OrdinalIgnoreCase) ? true
                        : wert.Equals("nein", StringComparison.OrdinalIgnoreCase) ? false
                        : null;
                    break;
            }
            rest = rest[m.Length..];
        }
        return (bauteil, fahrbereit, ort, rest.Trim());
    }

    /// <summary>Wie viele Tage der Schaden schon gemeldet ist (0 = heute).</summary>
    public int TageOffen(DateOnly heute) => Math.Max(0, heute.DayNumber - Datum.DayNumber);
}

/// <summary>Statuswerte, die der Fuhrparkmanager in F08 setzen kann (#188).</summary>
public static class SchadenWerte
{
    /// <summary>
    /// Wie in D15 (MeldungWerte.Status), ohne „Beleg fehlt“ (nur Tankbelege). Diese Werte schreibt D15 schon in
    /// schadensmeldung.status. „Gemeldet“ setzt die Fahrer-App bei neuen Meldungen und bleibt wählbar.
    /// </summary>
    public static readonly IReadOnlyList<string> Status = new[]
    {
        "Gemeldet", MeldungWerte.StatusOffen, "In Prüfung", "Rückfrage an Fahrer", MeldungWerte.StatusErledigt
    };

    public const int NotizMaxLaenge = 2000;
}

/// <summary>
/// F09 Fahrzeughistorie (#190): behobene Schäden eines Fahrzeugs (zuletzt behobene zuerst) und wie viele offen sind.
/// </summary>
public sealed record Fahrzeughistorie(IReadOnlyList<Schaden> Behoben, int Offen, bool Gekuerzt);

/// <summary>Was F08 lädt: die Schäden und ob erledigte der letzten 30 Tage dabei sind.</summary>
public sealed record SchadenListe(IReadOnlyList<Schaden> Schaeden, bool MitErledigten, bool Gekuerzt);
