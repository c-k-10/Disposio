using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Disposio.Models;

/// <summary>Was das Diagramm in L05 zeigt. Die Reihenfolge ist die Reihenfolge in der Auswahl.</summary>
public enum AbteilungsKennzahl
{
    Puenktlichkeit,
    Auslastung,
    Touren,
    Verspaetungen
}

/// <summary>
/// Eine abgeschlossene Tour der Abteilung mit allem, was L05 daraus berechnet. Kommt so aus der Datenbank
/// (AbteilungskennzahlenRepository); gerechnet wird danach nur noch in <see cref="Abteilungskennzahlen"/>.
/// </summary>
/// <param name="Tag">Starttag der Tour in deutscher Zeit.</param>
/// <param name="Fahrzeugklasse">Zum Beispiel „40 t · Frische“, „Ohne Fahrzeug“, wenn keins zugeordnet war.</param>
/// <param name="ZustellungenGesamt">Alle Zustellstopps der Tour, auch die ohne Ist-Ankunft oder Zeitfenster.</param>
/// <param name="ZustellungenBewertet">Zustellstopps mit Ist-Ankunft und Zeitfenster-Ende.</param>
/// <param name="ZustellungenPuenktlich">Davon angekommen bis spätestens zum Ende des Zeitfensters.</param>
/// <param name="LademeterGeladen">Summe der Sendungen der Tour (Anzahl × Länge × Breite / 2,4).</param>
/// <param name="LademeterFahrzeug">Nutzbare Lademeter des Fahrzeugs; null, wenn unbekannt oder 0.</param>
public sealed record KennzahlTour(
    DateOnly Tag,
    string Fahrzeugklasse,
    int ZustellungenGesamt,
    int ZustellungenBewertet,
    int ZustellungenPuenktlich,
    decimal LademeterGeladen,
    decimal? LademeterFahrzeug)
{
    public int ZustellungenVerspaetet => ZustellungenBewertet - ZustellungenPuenktlich;

    /// <summary>Zustellungen, die mangels Ist-Ankunft oder Zeitfenster nicht bewertet werden können.</summary>
    public int ZustellungenOhneDaten => ZustellungenGesamt - ZustellungenBewertet;

    /// <summary>Anteil 0…1 (über 1, wenn überladen geplant wurde). Null ohne bekannte Fahrzeuglademeter.</summary>
    public decimal? Auslastung => LademeterFahrzeug is > 0 ? LademeterGeladen / LademeterFahrzeug.Value : null;
}

/// <summary>Eine Zeile „Ergebnis nach Fahrzeugklasse“. Prozentwerte 0…100, null = keine Daten.</summary>
public sealed record KennzahlKlasse(string Fahrzeugklasse, int Touren, decimal? Puenktlichkeit, decimal? Auslastung);

/// <summary>Ein Balken im Diagramm. Wert null = an diesem Tag keine Daten.</summary>
public sealed record KennzahlTag(DateOnly Tag, decimal? Wert);

/// <summary>
/// Die Kennzahlen einer Abteilung für den Zeitraum Von–Bis (beide Tage eingeschlossen). Grundlage sind die
/// abgeschlossenen Touren mit Start im Zeitraum. Prozentwerte sind 0…100, null heißt „keine Daten“.
/// Bei AlleAbteilungen (Admin-Zugang) gelten sie für das ganze Unternehmen.
/// </summary>
public sealed record Abteilungskennzahlen(
    string? Abteilung,
    string Firmenname,
    bool AlleAbteilungen,
    DateOnly Von,
    DateOnly Bis,
    IReadOnlyList<KennzahlTour> Touren)
{
    public int AbgeschlosseneTouren => Touren.Count;

    public int VerspaeteteAnlieferungen => Touren.Sum(t => t.ZustellungenVerspaetet);

    public decimal? Puenktlichkeit => KennzahlRechnung.Puenktlichkeit(Touren);

    public decimal? Auslastung => KennzahlRechnung.Auslastung(Touren);

    /// <summary>
    /// #219: Was in den Kennzahlen fehlt oder nicht berechnet werden konnte, als verständliche Sätze. Leer, wenn
    /// alle Daten vollständig sind. Ansicht und PDF zeigen genau diese Hinweise, damit nichts still wegfällt.
    /// </summary>
    public IReadOnlyList<string> DatenHinweise()
    {
        var hinweise = new List<string>();
        if (Touren.Count == 0)
        {
            hinweise.Add("Im Zeitraum gibt es keine abgeschlossenen Touren. Alle Kennzahlen sind deshalb leer („–“), nicht 0.");
            return hinweise;
        }

        int gesamt = Touren.Sum(t => t.ZustellungenGesamt);
        int ohneDaten = Touren.Sum(t => t.ZustellungenOhneDaten);
        if (gesamt == 0)
            hinweise.Add("Die Touren haben keine Zustellstopps. Pünktlichkeit und verspätete Anlieferungen lassen sich nicht berechnen.");
        else if (ohneDaten == gesamt)
            hinweise.Add($"Keine der {KennzahlRechnung.Anzahl(gesamt)} Zustellungen hat eine Ist-Ankunft mit Zeitfenster. " +
                         "Pünktlichkeit ist deshalb „–“, die verspäteten Anlieferungen sind unbekannt.");
        else if (ohneDaten > 0)
            hinweise.Add($"{KennzahlRechnung.Anzahl(ohneDaten)} von {KennzahlRechnung.Anzahl(gesamt)} Zustellungen ohne Ist-Ankunft " +
                         "oder Zeitfenster sind nicht in Pünktlichkeit und verspäteten Anlieferungen enthalten.");

        int ohneLademeter = Touren.Count(t => t.Auslastung is null);
        if (ohneLademeter == Touren.Count)
            hinweise.Add("Keiner Tour ist ein Fahrzeug mit nutzbaren Lademetern zugeordnet. Die Ø Auslastung ist deshalb „–“.");
        else if (ohneLademeter > 0)
            hinweise.Add($"{KennzahlRechnung.Anzahl(ohneLademeter)} von {KennzahlRechnung.Anzahl(Touren.Count)} Touren ohne Fahrzeug " +
                         "oder ohne nutzbare Lademeter sind nicht in der Ø Auslastung enthalten.");

        return hinweise;
    }

    /// <summary>
    /// Verspätete Anlieferungen als Text. „–“, wenn keine Zustellung bewertet werden konnte: Dann ist die Zahl
    /// unbekannt und nicht 0 (#219).
    /// </summary>
    public string VerspaeteteAnlieferungenText => Touren.Sum(t => t.ZustellungenBewertet) == 0
        ? "–"
        : KennzahlRechnung.Anzahl(VerspaeteteAnlieferungen);

    /// <summary>Die letzten fünf Werktage (Mo–Fr) bis „Bis“, aber nicht vor „Von“. Älteste zuerst.</summary>
    public IReadOnlyList<KennzahlTag> LetzteWerktage(AbteilungsKennzahl kennzahl)
    {
        var tage = new List<DateOnly>();
        for (DateOnly tag = Bis; tag >= Von && tage.Count < 5; tag = tag.AddDays(-1))
        {
            if (tag.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                tage.Add(tag);
        }
        tage.Reverse();

        return tage.Select(tag =>
        {
            var touren = Touren.Where(t => t.Tag == tag).ToList();
            decimal? wert = kennzahl switch
            {
                AbteilungsKennzahl.Puenktlichkeit => KennzahlRechnung.Puenktlichkeit(touren),
                AbteilungsKennzahl.Auslastung => KennzahlRechnung.Auslastung(touren),
                AbteilungsKennzahl.Touren => touren.Count,
                // Ohne bewertete Zustellung ist die Zahl unbekannt, nicht 0.
                AbteilungsKennzahl.Verspaetungen => touren.Sum(t => t.ZustellungenBewertet) == 0
                    ? null : touren.Sum(t => t.ZustellungenVerspaetet),
                _ => null
            };
            return new KennzahlTag(tag, wert);
        }).ToArray();
    }

    /// <summary>„Ergebnis nach Fahrzeugklasse“, die Klasse mit den meisten Touren zuerst.</summary>
    public IReadOnlyList<KennzahlKlasse> NachFahrzeugklasse() => Touren
        .GroupBy(t => t.Fahrzeugklasse)
        .Select(g => new KennzahlKlasse(g.Key, g.Count(), KennzahlRechnung.Puenktlichkeit(g), KennzahlRechnung.Auslastung(g)))
        .OrderByDescending(k => k.Touren)
        .ThenBy(k => k.Fahrzeugklasse, StringComparer.CurrentCulture)
        .ToArray();
}

/// <summary>Rechenregeln und Texte von L05 an einer Stelle, damit Ansicht und PDF dasselbe zeigen.</summary>
public static class KennzahlRechnung
{
    private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>Pünktliche Zustellungen / bewertete Zustellungen × 100. Null ohne bewertete Zustellung.</summary>
    public static decimal? Puenktlichkeit(IEnumerable<KennzahlTour> touren)
    {
        int bewertet = 0, puenktlich = 0;
        foreach (KennzahlTour tour in touren)
        {
            bewertet += tour.ZustellungenBewertet;
            puenktlich += tour.ZustellungenPuenktlich;
        }
        return bewertet == 0 ? null : 100m * puenktlich / bewertet;
    }

    /// <summary>Durchschnitt der Lademeter-Auslastung je Tour × 100. Touren ohne Fahrzeuglademeter zählen nicht.</summary>
    public static decimal? Auslastung(IEnumerable<KennzahlTour> touren)
    {
        var werte = touren.Select(t => t.Auslastung).OfType<decimal>().ToList();
        return werte.Count == 0 ? null : 100m * werte.Average();
    }

    public static string Name(AbteilungsKennzahl kennzahl) => kennzahl switch
    {
        AbteilungsKennzahl.Puenktlichkeit => "Pünktlichkeit",
        AbteilungsKennzahl.Auslastung => "Lademeter-Auslastung",
        AbteilungsKennzahl.Touren => "Abgeschlossene Touren",
        AbteilungsKennzahl.Verspaetungen => "Verspätete Anlieferungen",
        _ => kennzahl.ToString()
    };

    /// <summary>Prozentwerte als „91 %“, Anzahlen als „503“, ohne Daten „–“.</summary>
    public static string Wert(AbteilungsKennzahl kennzahl, decimal? wert) => kennzahl switch
    {
        AbteilungsKennzahl.Puenktlichkeit or AbteilungsKennzahl.Auslastung => Prozent(wert),
        _ => wert is decimal zahl ? zahl.ToString("N0", Deutsch) : "–"
    };

    public static string Prozent(decimal? wert) =>
        wert is decimal zahl ? $"{Math.Round(zahl, 0, MidpointRounding.AwayFromZero).ToString("0", Deutsch)} %" : "–";

    public static string Anzahl(int wert) => wert.ToString("N0", Deutsch);

    /// <summary>„Mo“, „Di“ … für die Balken.</summary>
    public static string Wochentag(DateOnly tag) => tag.ToString("ddd", Deutsch).TrimEnd('.');
}
