using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Disposio.Models;

/// <summary>
/// Preisliste einer Firma (US-36 #283, Migration 027). Die Werte stehen in public.preisliste,
/// public.preisliste_gewichtsklasse und public.preisliste_zuschlag. Entwurf der Beträge: Claude Sheet „Disposio Preisliste“.
/// </summary>
public sealed record Preisliste(
    long Id,
    decimal Mindestpreis,
    decimal VolumenfaktorKgJeM3,
    decimal Umwegfaktor,
    decimal MwstSatz,
    IReadOnlyList<PreisGewichtsklasse> Klassen,
    IReadOnlyDictionary<string, PreisZuschlag> Zuschlaege);

/// <summary>Grundfracht einer Gewichtsklasse: Grundpreis + km × Preis je km, dazu Maut je km.</summary>
public sealed record PreisGewichtsklasse(decimal BisKg, string Bezeichnung, decimal Grundpreis, decimal PreisJeKm, decimal MautJeKm);

/// <summary>Ein Zuschlag (Z01–Z17). Art wie in der Datenbank: prozent_grundfracht, prozent_zwischensumme, pauschal, je_packstueck, prozent_warenwert.</summary>
public sealed record PreisZuschlag(string Code, string Bezeichnung, string Art, decimal Wert, decimal? Mindestbetrag, string Bedingung = "")
{
    /// <summary>Prozent-Zuschläge werden als Anteil gespeichert (0,08 = 8 %) und in G03 in Prozent angezeigt.</summary>
    public bool IstProzent => Art is "prozent_grundfracht" or "prozent_zwischensumme" or "prozent_warenwert";
}

/// <summary>Eine Version der Preisliste (US-36 #284): Name und ab wann sie gilt. Bis = Tag vor der nächsten Version.</summary>
public sealed record PreislisteVersion(long Id, string Name, DateOnly GueltigAb, DateOnly? GueltigBis)
{
    public bool IstGeplant(DateOnly heute) => GueltigAb > heute;
    public bool IstAktuell(DateOnly heute) => GueltigAb <= heute && (GueltigBis is null || GueltigBis >= heute);

    public string Anzeige(DateOnly heute)
    {
        var de = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        string ab = GueltigAb.ToString("dd.MM.yyyy", de);
        if (IstGeplant(heute))
            return $"ab {ab} · {Name} (geplant)";
        if (IstAktuell(heute))
            return $"seit {ab} · {Name} (gilt jetzt)";
        return $"{ab}–{GueltigBis?.ToString("dd.MM.yyyy", de)} · {Name} (früher)";
    }
}

/// <summary>Regeln für eine Preisliste, gleich wie die CHECKs in Migration 027 (und ein paar mehr). Meldungen für die Oberfläche.</summary>
public static class PreislisteRegeln
{
    /// <exception cref="ArgumentException">Erste Regelverletzung, verständlich formuliert.</exception>
    public static void Pruefen(string name, DateOnly gueltigAb, DateOnly heute, Preisliste p)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Bitte einen Namen für die Preisliste eingeben.");
        if (name.Trim().Length > 100)
            throw new ArgumentException("Der Name darf höchstens 100 Zeichen lang sein.");
        if (gueltigAb <= heute)
            throw new ArgumentException("Eine neue Version muss frühestens morgen gelten – frühere Preise bleiben so nachvollziehbar.");
        if (gueltigAb > heute.AddYears(5))
            throw new ArgumentException("„Gültig ab“ liegt mehr als fünf Jahre in der Zukunft.");
        if (p.Mindestpreis < 0)
            throw new ArgumentException("Der Mindestpreis darf nicht negativ sein.");
        if (p.VolumenfaktorKgJeM3 <= 0)
            throw new ArgumentException("Der Volumenfaktor muss größer als 0 sein.");
        if (p.Umwegfaktor < 1)
            throw new ArgumentException("Der Umwegfaktor muss mindestens 1 sein.");
        if (p.MwstSatz is < 0 or > 1)
            throw new ArgumentException("Die Mehrwertsteuer muss zwischen 0 und 100 % liegen.");
        if (p.Klassen.Count == 0)
            throw new ArgumentException("Es braucht mindestens eine Gewichtsklasse.");
        if (p.Klassen.Count > 30)
            throw new ArgumentException("Bitte höchstens 30 Gewichtsklassen.");
        if (p.Klassen.Select(k => k.BisKg).Distinct().Count() != p.Klassen.Count)
            throw new ArgumentException("Jede Gewichtsklasse braucht ein eigenes „bis kg“.");
        foreach (PreisGewichtsklasse k in p.Klassen)
        {
            if (k.BisKg <= 0)
                throw new ArgumentException("„bis kg“ muss größer als 0 sein.");
            if (string.IsNullOrWhiteSpace(k.Bezeichnung))
                throw new ArgumentException($"Die Gewichtsklasse bis {k.BisKg:N0} kg braucht eine Bezeichnung.");
            if (k.Grundpreis < 0 || k.PreisJeKm < 0 || k.MautJeKm < 0)
                throw new ArgumentException($"Die Preise der Gewichtsklasse „{k.Bezeichnung}“ dürfen nicht negativ sein.");
        }
        foreach (PreisZuschlag z in p.Zuschlaege.Values)
        {
            if (z.IstProzent && z.Wert is < -1 or > 5)
                throw new ArgumentException($"{z.Code} {z.Bezeichnung}: Bitte einen Wert zwischen −100 % und 500 %.");
            if (!z.IstProzent && z.Wert < 0)
                throw new ArgumentException($"{z.Code} {z.Bezeichnung}: Der Betrag darf nicht negativ sein.");
            if (z.Mindestbetrag is < 0)
                throw new ArgumentException($"{z.Code} {z.Bezeichnung}: Der Mindestbetrag darf nicht negativ sein.");
        }
    }
}

/// <summary>Eine Zeile des Rechenwegs (Grundfracht, ein Zuschlag, Maut).</summary>
public sealed record PreisPosten(string Code, string Bezeichnung, decimal Betrag);

/// <summary>Ergebnis der Preisberechnung, so wie es in der Sendung gespeichert wird.</summary>
public sealed record PreisErgebnis(
    long PreislisteId,
    decimal EntfernungKm,
    bool EntfernungGeschaetzt,
    decimal FrachtGewichtKg,
    string Gewichtsklasse,
    IReadOnlyList<PreisPosten> Posten,
    decimal SummeVorMindestpreis,
    decimal Netto,
    decimal Mwst,
    decimal Brutto)
{
    public bool MindestpreisAngewendet => Netto > SummeVorMindestpreis;

    /// <summary>Rechenweg als JSON für public.auftrag.preis_aufschluesselung (#311: bleibt so, auch wenn sich die Liste ändert).</summary>
    public string AufschluesselungJson() => JsonSerializer.Serialize(new
    {
        preisliste_id = PreislisteId,
        entfernung_km = EntfernungKm,
        entfernung_geschaetzt = EntfernungGeschaetzt,
        fracht_gewicht_kg = FrachtGewichtKg,
        gewichtsklasse = Gewichtsklasse,
        posten = Posten.Select(p => new { code = p.Code, bezeichnung = p.Bezeichnung, betrag = p.Betrag }),
        summe_vor_mindestpreis = SummeVorMindestpreis,
        netto = Netto,
        mwst = Mwst,
        brutto = Brutto
    });
}

/// <summary>
/// Rechnet den Preis einer Sendung aus der Preisliste, Schritt für Schritt wie im Blatt „Rechner“ des Sheets:
/// frachtpflichtiges Gewicht → Gewichtsklasse → Grundfracht → Zuschläge Z01–Z17 → Mindestpreis → MwSt.
/// Ohne Datenbank und ohne Oberfläche, damit Desktop-App und später das Webportal gleich rechnen.
/// </summary>
public static class PreisRechner
{
    private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

    /// <exception cref="ArgumentException">Kein Preis möglich (z. B. schwerer als die größte Klasse → Einzelangebot).</exception>
    public static PreisErgebnis Berechnen(Preisliste liste, SendungEntwurf s, decimal entfernungKm, bool entfernungGeschaetzt)
    {
        if (liste.Klassen.Count == 0)
            throw new ArgumentException("Die Preisliste hat keine Gewichtsklassen.");
        if (entfernungKm < 0)
            throw new ArgumentException("Die Entfernung ist ungültig.");

        decimal volumen = s.Anzahl * s.LaengeM * s.BreiteM * s.HoeheM;
        decimal frachtGewicht = Math.Max(s.GewichtKg, volumen * liste.VolumenfaktorKgJeM3);
        PreisGewichtsklasse klasse = liste.Klassen.OrderBy(k => k.BisKg).FirstOrDefault(k => frachtGewicht <= k.BisKg)
            ?? throw new ArgumentException(
                $"Mit {frachtGewicht.ToString("N0", Deutsch)} kg ist die Sendung schwerer als die größte Gewichtsklasse – bitte ein Einzelangebot machen.");

        var posten = new List<PreisPosten>();
        decimal grundfracht = Runden(klasse.Grundpreis + entfernungKm * klasse.PreisJeKm);
        posten.Add(new("GF", $"Grundfracht ({klasse.Bezeichnung}, {entfernungKm.ToString("N0", Deutsch)} km)", grundfracht));

        // Prozentuale Zuschläge auf die Grundfracht (Z01–Z07).
        string prioritaetCode = s.Prioritaet switch { "Niedrig" => "Z01", "Hoch" => "Z02", "Express" => "Z03", _ => "" };
        ProzentAufGrundfracht(prioritaetCode, prioritaetCode.Length > 0);
        ProzentAufGrundfracht("Z04", s.Gutart == SendungWerte.GutartFrische);
        ProzentAufGrundfracht("Z05", s.Gefahrgut);
        ProzentAufGrundfracht("Z06", !s.Stapelbar);
        ProzentAufGrundfracht("Z07", s.LaengeM > 2.40m || s.BreiteM > 1.20m || s.HoeheM > 2.00m);

        // Z08 Kraftstoff auf Grundfracht + Z01–Z07.
        if (liste.Zuschlaege.TryGetValue("Z08", out PreisZuschlag? kraftstoff))
            Hinzu(kraftstoff, posten.Sum(p => p.Betrag) * kraftstoff.Wert);

        // Z09 Maut je km der Klasse.
        if (klasse.MautJeKm > 0)
            posten.Add(new("Z09", "Maut", Runden(entfernungKm * klasse.MautJeKm)));

        // Pauschalen und Beträge je Packstück / Warenwert.
        Pauschal("Z10", s.AvisierungErforderlich);
        Pauschal(s.LadeEntladeequipment switch { "Hebebühne" => "Z11", "Mitnahmestapler" => "Z12", "Hubwagen" => "Z13", _ => "" },
            s.LadeEntladeequipment is "Hebebühne" or "Mitnahmestapler" or "Hubwagen");
        Pauschal("Z14", s.Zollrelevanz);
        if (s.Ladehilfsmitteltausch && s.Verpackungstyp is SendungWerte.Europalette or "Gitterbox"
            && liste.Zuschlaege.TryGetValue("Z15", out PreisZuschlag? tausch))
            Hinzu(tausch, s.Anzahl * tausch.Wert);
        Pauschal("Z16", IstWochenendeOderFeiertag(s.Lieferdatum));
        if (s.Versicherung && liste.Zuschlaege.TryGetValue("Z17", out PreisZuschlag? versicherung))
            Hinzu(versicherung, s.Warenwert * versicherung.Wert);

        decimal summe = posten.Sum(p => p.Betrag);
        decimal netto = Runden(Math.Max(summe, liste.Mindestpreis));
        decimal mwst = Runden(netto * liste.MwstSatz);
        return new PreisErgebnis(liste.Id, entfernungKm, entfernungGeschaetzt, Runden(frachtGewicht), klasse.Bezeichnung,
            posten, summe, netto, mwst, netto + mwst);

        void ProzentAufGrundfracht(string code, bool greift)
        {
            if (greift && liste.Zuschlaege.TryGetValue(code, out PreisZuschlag? z))
                Hinzu(z, grundfracht * z.Wert);
        }

        void Pauschal(string code, bool greift)
        {
            if (greift && liste.Zuschlaege.TryGetValue(code, out PreisZuschlag? z))
                Hinzu(z, z.Wert);
        }

        void Hinzu(PreisZuschlag z, decimal betrag)
        {
            if (z.Mindestbetrag is decimal minimum && betrag < minimum)
                betrag = minimum;
            betrag = Runden(betrag);
            if (betrag != 0)
                posten.Add(new(z.Code, z.Bezeichnung, betrag));
        }
    }

    private static decimal Runden(decimal betrag) => Math.Round(betrag, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Z16: Samstag, Sonntag oder gesetzlicher Feiertag in Bayern (ohne Mariä Himmelfahrt und Augsburger Friedensfest,
    /// die nur regional gelten).
    /// </summary>
    public static bool IstWochenendeOderFeiertag(DateOnly tag)
    {
        if (tag.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            return true;
        DateOnly ostern = Ostersonntag(tag.Year);
        DateOnly[] feiertage =
        {
            new(tag.Year, 1, 1), new(tag.Year, 1, 6), ostern.AddDays(-2), ostern.AddDays(1), new(tag.Year, 5, 1),
            ostern.AddDays(39), ostern.AddDays(50), ostern.AddDays(60), new(tag.Year, 10, 3), new(tag.Year, 11, 1),
            new(tag.Year, 12, 25), new(tag.Year, 12, 26)
        };
        return feiertage.Contains(tag);
    }

    // Gaußsche Osterformel (Anonymer Gregorianischer Algorithmus).
    private static DateOnly Ostersonntag(int jahr)
    {
        int a = jahr % 19, b = jahr / 100, c = jahr % 100, d = b / 4, e = b % 4, f = (b + 8) / 25, g = (b - f + 1) / 3;
        int h = (19 * a + b - d - g + 15) % 30, i = c / 4, k = c % 4, l = (32 + 2 * e + 2 * i - h - k) % 7;
        int m = (a + 11 * h + 22 * l) / 451;
        int monat = (h + l - 7 * m + 114) / 31, tagImMonat = (h + l - 7 * m + 114) % 31 + 1;
        return new DateOnly(jahr, monat, tagImMonat);
    }
}
