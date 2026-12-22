using System;
using System.Collections.Generic;
using System.Linq;

namespace Disposio.Models;

/// <summary>
/// Persönliche Benachrichtigungseinstellungen (US-10 #209, US-35 #277–#282; Migrationen 025 und 026):
/// wie früh die Glocke an Dokumente und Wartungen erinnert und welche Arten ausgeschaltet sind.
/// Ohne gespeicherte Einstellung gelten die Voreinstellungen: alles an, 30 Tage, 14 Tage, 1.000 km (#281).
/// Die Grenzen entsprechen den CHECKs in Neon. Gilt nur für die Glocke; die Ampeln in F01/F04/F07 bleiben fest.
/// </summary>
public sealed record BenachrichtigungEinstellung(int DokumentTage, int WartungTage, int WartungKm,
    IReadOnlyCollection<string> Aus)
{
    public const int MinDokumentTage = 1, MaxDokumentTage = 90;
    public const int MinWartungTage = 1, MaxWartungTage = 60;
    public const int MinWartungKm = 100, MaxWartungKm = 5000;

    /// <summary>Voreinstellung: alles an, 30 Tage, 14 Tage, 1.000 km (wie FahrzeugdokumentWerte und WartungsRegeln).</summary>
    public static BenachrichtigungEinstellung Standard { get; } = new(FahrzeugdokumentWerte.BaldAblaufendTage,
        WartungsRegeln.BaldFaelligTage, WartungsRegeln.BaldFaelligKm, Array.Empty<string>());

    /// <summary>Nicht abschaltbare Arten sind immer an.</summary>
    public bool IstAn(string art) => BenachrichtigungsArt.Finden(art) is not { Abschaltbar: true } || !Aus.Contains(art);

    /// <summary>Prüft die Werte; wirft ArgumentException mit verständlichem Text.</summary>
    public void Pruefen()
    {
        if (DokumentTage is < MinDokumentTage or > MaxDokumentTage)
            throw new ArgumentException($"Dokumente: bitte zwischen {MinDokumentTage} und {MaxDokumentTage} Tagen wählen.");
        if (WartungTage is < MinWartungTage or > MaxWartungTage)
            throw new ArgumentException($"Wartung: bitte zwischen {MinWartungTage} und {MaxWartungTage} Tagen wählen.");
        if (WartungKm is < MinWartungKm or > MaxWartungKm)
            throw new ArgumentException($"Wartung: bitte zwischen {MinWartungKm:N0} und {MaxWartungKm:N0} km wählen.");
        if (Aus.Any(art => BenachrichtigungsArt.Finden(art) is not { Abschaltbar: true }))
            throw new ArgumentException("Diese Benachrichtigung lässt sich nicht ausschalten.");
    }
}

/// <summary>
/// Die Arten der Glocke, für wen sie gelten und ob man sie ausschalten kann (#278, #282).
/// Code = Spalte art in public.benachrichtigung.
/// </summary>
public sealed record BenachrichtigungsArt(string Code, string Name, string Beschreibung, bool Abschaltbar,
    IReadOnlyList<FirmenRolle> Rollen)
{
    private static readonly FirmenRolle[] Fuhrpark = { FirmenRolle.Fuhrparkmanager, FirmenRolle.Abteilungsleiter };

    public static IReadOnlyList<BenachrichtigungsArt> Alle { get; } = new BenachrichtigungsArt[]
    {
        new("NichtFahrbereit", "Fahrzeug nicht fahrbereit", "Kritisch – immer an.", false,
            new[] { FirmenRolle.Fuhrparkmanager, FirmenRolle.Abteilungsleiter, FirmenRolle.Disponent }),
        new("Dokument", "Fahrzeugdokumente", "Dokument läuft bald ab oder ist abgelaufen.", true, Fuhrpark),
        new("Wartung", "Wartung", "Wartung ist bald fällig oder überfällig.", true, Fuhrpark),
        new("Schaden", "Neue Schäden", "Ein Schaden wurde gemeldet.", true, Fuhrpark),
        new("Nachricht", "Nachrichten von Fahrern", "Ein Fahrer hat geschrieben.", true, new[] { FirmenRolle.Disponent }),
        new("NeueSendungen", "Neue Sendungen", "Sammelmeldung, wenn neue Sendungen angelegt wurden.", true,
            new[] { FirmenRolle.Disponent })
    };

    public static BenachrichtigungsArt? Finden(string code) => Alle.FirstOrDefault(a => a.Code == code);

    /// <summary>Arten, die zu mindestens einer der Rollen passen.</summary>
    public static IReadOnlyList<BenachrichtigungsArt> Fuer(IEnumerable<FirmenRolle> rollen)
    {
        var liste = rollen.ToHashSet();
        return Alle.Where(a => a.Rollen.Any(liste.Contains)).ToArray();
    }
}
