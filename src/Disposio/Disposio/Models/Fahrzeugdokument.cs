using System;
using System.Collections.Generic;

namespace Disposio.Models;

/// <summary>
/// Ein Dokument zu einem Fahrzeug (public.fahrzeugdokument, Migration 021) für F07 „Fahrzeugdokumente“.
/// Ablaufdatum null = läuft nicht ab. Adresse null = ohne Datei erfasst (z. B. nur Nummer und Ablaufdatum).
/// </summary>
public sealed record Fahrzeugdokument(
    long Id,
    long FahrzeugId,
    string Art,
    string Nummer,
    DateOnly? Ablaufdatum,
    string? Bemerkung,
    string? Dateiname,
    string? Adresse,
    string? MimeTyp,
    long? Groesse,
    DateTime ErfasstAm,
    string? ErfasstVon)
{
    public bool HatDatei => Adresse is not null;

    /// <summary>Abgelaufen, wenn das Ablaufdatum vor heute liegt (gültig bis einschließlich).</summary>
    public bool IstAbgelaufen(DateOnly heute) => Ablaufdatum is DateOnly datum && datum < heute;

    /// <summary>
    /// #193: Frist des Dokuments. Bald ablaufend = heute bis einschließlich
    /// <see cref="FahrzeugdokumentWerte.BaldAblaufendTage"/> Tage vor dem Ablaufdatum.
    /// </summary>
    public DokumentFrist Frist(DateOnly heute) => Ablaufdatum switch
    {
        null => DokumentFrist.Unbefristet,
        DateOnly datum when datum < heute => DokumentFrist.Abgelaufen,
        DateOnly datum when datum <= heute.AddDays(FahrzeugdokumentWerte.BaldAblaufendTage) => DokumentFrist.LaeuftBaldAb,
        _ => DokumentFrist.Gueltig
    };

    /// <summary>Tage bis zum Ablauf (negativ = seit so vielen Tagen abgelaufen). null = läuft nicht ab.</summary>
    public int? TageBisAblauf(DateOnly heute) => Ablaufdatum is DateOnly datum ? datum.DayNumber - heute.DayNumber : null;
}

/// <summary>#193: Wie dringend ein Dokument erneuert werden muss.</summary>
public enum DokumentFrist
{
    Abgelaufen,
    LaeuftBaldAb,
    Gueltig,
    Unbefristet
}

/// <summary>Die Eingaben aus dem Formular in F07. Ablaufdatum null = läuft nicht ab.</summary>
public sealed record FahrzeugdokumentEingabe(string Art, string Nummer, DateOnly? Ablaufdatum, string? Bemerkung);

/// <summary>Eine gewählte Datei zum Hochladen. Der Typ wird aus dem Inhalt erkannt, nicht aus der Endung.</summary>
public sealed record FahrzeugdokumentDatei(string Name, byte[] Inhalt);

/// <summary>#194: Ein Dokument mit Ablaufdatum in der Gesamtübersicht F10, mit dem Fahrzeug dazu.</summary>
public sealed record FuhrparkFrist(Fahrzeugdokument Dokument, string Kennzeichen, bool FahrzeugAktiv);

/// <summary>Ein Fahrzeug in der Auswahl von F07.</summary>
public sealed record DokumentFahrzeug(long Id, string Kennzeichen, bool Aktiv)
{
    public string Anzeige => Aktiv ? Kennzeichen : $"{Kennzeichen} (inaktiv)";
}

/// <summary>Feste Werte für Fahrzeugdokumente. Sie stehen nur an dieser einen Stelle.</summary>
public static class FahrzeugdokumentWerte
{
    /// <summary>Dokumentarten in der Auswahl. Unbekannte Arten aus der Datenbank bleiben beim Bearbeiten erhalten.</summary>
    public static readonly IReadOnlyList<string> Arten = new[]
    {
        "Zulassungsbescheinigung (Fahrzeugschein)",
        "Versicherungsnachweis",
        "HU-Bericht (TÜV)",
        "SP-Prüfbericht",
        "Tachograph-Prüfung",
        "ATP-Zertifikat (Kühlung)",
        "ADR-Zulassung",
        "Leasing- / Mietvertrag",
        "Sonstiges"
    };

    public const int NummerMaxLaenge = 100;
    public const int BemerkungMaxLaenge = 500;

    /// <summary>#193: Bis so viele Tage vor dem Ablaufdatum gilt ein Dokument als „läuft bald ab“.</summary>
    public const int BaldAblaufendTage = 30;

    /// <summary>Höchstgröße einer Datei, wie bei den Frachtdokumenten.</summary>
    public const long MaxBytes = 10 * 1024 * 1024;
}
