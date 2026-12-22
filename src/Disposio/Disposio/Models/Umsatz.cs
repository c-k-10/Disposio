using System;
using System.Collections.Generic;

namespace Disposio.Models;

/// <summary>Umsatz eines Liefertags (nur Tage mit Umsatz; die Grafik ergänzt die leeren Tage mit 0).</summary>
public sealed record UmsatzTag(DateOnly Tag, decimal Netto);

/// <summary>Ein Eintrag der Umsatz-Auswertung (ein Kunde oder eine Abteilung).</summary>
public sealed record UmsatzPosten(string Name, int Sendungen, decimal Netto);

/// <summary>
/// Auswertung der Sendungspreise (US-36 #287) für Inhaber/Geschäftsführung (G02) und Abteilungsleiter (L05):
/// nur Summen, keine einzelnen Sendungspreise. Gezählt werden Sendungen mit Lieferdatum im Zeitraum,
/// ohne stornierte und abgelehnte. Sendungen ohne Preis (vor US-36 angelegt oder ohne Berechnung) zählt
/// <see cref="OhnePreis"/> getrennt, damit die Summe nicht stillschweigend zu niedrig wirkt.
/// </summary>
public sealed record UmsatzAuswertung(
    DateOnly Von,
    DateOnly Bis,
    decimal SummeNetto,
    int MitPreis,
    int OhnePreis,
    IReadOnlyList<UmsatzPosten> NachKunde,
    IReadOnlyList<UmsatzPosten> NachAbteilung,
    IReadOnlyList<UmsatzTag> NachTag)
{
    public decimal DurchschnittNetto => MitPreis == 0 ? 0 : SummeNetto / MitPreis;

    /// <summary>
    /// Derselbe Zeitraum davor zum Vergleich (Grafik A): ein ganzer Monat → der Vormonat, sonst gleich viele Tage
    /// direkt davor. Null, wenn er nicht geladen werden konnte.
    /// </summary>
    public UmsatzAuswertung? Vorher { get; init; }

    /// <summary>Zeitraum direkt vor Von–Bis mit gleicher Länge; bei einem ganzen Kalendermonat der Vormonat.</summary>
    public static (DateOnly Von, DateOnly Bis) Vorzeitraum(DateOnly von, DateOnly bis)
    {
        bool ganzerMonat = von.Day == 1 && bis == von.AddMonths(1).AddDays(-1);
        if (ganzerMonat)
            return (von.AddMonths(-1), von.AddDays(-1));
        int tage = bis.DayNumber - von.DayNumber + 1;
        return (von.AddDays(-tage), von.AddDays(-1));
    }
}
