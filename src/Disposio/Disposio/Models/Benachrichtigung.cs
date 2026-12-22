using System;
using System.Globalization;

namespace Disposio.Models;

/// <summary>
/// Eine offene Benachrichtigung aus public.benachrichtigung (US-10, Migration 023), wie sie die Glocke zeigt.
/// ZielAnsicht/ZielParameter: wohin ein Klick führt, z. B. F07 mit der Fahrzeug-Id, F08 mit dem Kennzeichen,
/// D09 mit der Tour-Id oder D02 ohne Parameter.
/// </summary>
public sealed record Benachrichtigung(
    long Id,
    string Art,
    string Titel,
    string? Text,
    string? ZielAnsicht,
    string? ZielParameter,
    bool Kritisch,
    DateTime ErstelltAm,
    bool Gelesen)
{
    /// <summary>Startwert für die Zielansicht: F08 erwartet das Kennzeichen, alle anderen eine Id.</summary>
    public object? Parameter => ZielParameter is null ? null
        : ZielAnsicht == "F08" ? ZielParameter
        : long.TryParse(ZielParameter, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) ? id
        : null;

    /// <summary>Zum Beispiel „gerade eben“, „vor 25 Min.“, „vor 3 Std.“, „gestern“, „am 18.12.“.</summary>
    public string Alter(DateTime jetzt)
    {
        TimeSpan alter = jetzt - ErstelltAm;
        if (alter.TotalMinutes < 2)
            return "gerade eben";
        if (alter.TotalHours < 1)
            return $"vor {(int)alter.TotalMinutes} Min.";
        if (ErstelltAm.Date == jetzt.Date)
            return $"vor {(int)alter.TotalHours} Std.";
        if (ErstelltAm.Date == jetzt.Date.AddDays(-1))
            return "gestern";
        return $"am {ErstelltAm.ToString("dd.MM.", CultureInfo.GetCultureInfo("de-DE"))}";
    }

    /// <summary>Kurzname der Art für die Liste.</summary>
    public string ArtText => Art switch
    {
        "Dokument" => "Fahrzeugdokumente",
        "Wartung" => "Wartung",
        "Schaden" => "Schäden",
        "NichtFahrbereit" => "Nicht fahrbereit",
        "Nachricht" => "Nachrichten",
        "NeueSendungen" => "Sendungen",
        _ => Art
    };
}
