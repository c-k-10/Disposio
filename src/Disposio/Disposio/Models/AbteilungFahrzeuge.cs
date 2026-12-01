using System;
using System.Collections.Generic;

namespace Disposio.Models;

/// <summary>
/// Ein Fahrzeug der Abteilung für L02 „Fahrzeuge der Abteilung“, mit dem Stand an einem bestimmten Tag.
/// </summary>
/// <param name="Status">Gespeicherter Status (fahrzeug.status), z. B. „Verfügbar“ oder „Wartung“.</param>
/// <param name="TourenAmTag">Tournummern, auf denen das Fahrzeug an diesem Tag eingeplant ist. Leer = keine.</param>
/// <param name="WartungAmTag">An diesem Tag ist eine Wartung geplant.</param>
public sealed record AbteilungFahrzeug(
    long Id,
    string Kennzeichen,
    string Fahrzeugtyp,
    string Aufbau,
    decimal NutzlastKg,
    decimal NutzbareLademeter,
    int EpStellplaetze,
    string Status,
    bool Aktiv,
    IReadOnlyList<string> TourenAmTag,
    bool WartungAmTag)
{
    /// <summary>
    /// Status am gewählten Tag: inaktiv geht vor, dann der gespeicherte Status „Gesperrt“ bzw. „Wartung“,
    /// dann eine Tour („Im Einsatz“), dann eine geplante Wartung, sonst der gespeicherte Status.
    /// </summary>
    public string StatusAmTag =>
        !Aktiv ? AbteilungFahrzeugWerte.Inaktiv
        : Status is "Gesperrt" or "Wartung" ? Status
        : TourenAmTag.Count > 0 ? AbteilungFahrzeugWerte.ImEinsatz
        : WartungAmTag ? AbteilungFahrzeugWerte.WartungGeplant
        : Status;

    /// <summary>Lademeter oder Stellplätze sind 0: Die Kapazität ist unvollständig erfasst (#219).</summary>
    public bool KapazitaetUnvollstaendig => NutzbareLademeter <= 0 || EpStellplaetze <= 0 || NutzlastKg <= 0;
}

/// <summary>Ergebnis für L02. Abteilung null nur beim Admin-Zugang (AlleAbteilungen) oder wenn sie nicht gefunden wurde.</summary>
public sealed record AbteilungFahrzeugListe(string? Abteilung, bool AlleAbteilungen, IReadOnlyList<AbteilungFahrzeug> Fahrzeuge);

/// <summary>
/// Was der Abteilungsleiter in L04 ändern darf: Verfügbarkeit (Status) und Kapazitäten. Kennzeichen, Klasse,
/// Aufbau und Abteilung pflegt der Fuhrparkmanager (F02). SolltemperaturC nur bei gekühltem Aufbau.
/// </summary>
public sealed record AbteilungFahrzeugAenderung(
    string Status,
    decimal NutzlastKg,
    decimal NutzbareLaengeM,
    decimal InnenbreiteM,
    decimal InnenhoeheM,
    decimal NutzbareLademeter,
    int EpStellplaetze,
    decimal? SolltemperaturC);

/// <summary>Anzeige-Status in L02 zusätzlich zu FahrzeugWerte.StatusImFormular.</summary>
public static class AbteilungFahrzeugWerte
{
    public const string ImEinsatz = "Im Einsatz";
    public const string WartungGeplant = "Wartung geplant";
    public const string Inaktiv = "Inaktiv";

    /// <summary>Auswahl im Statusfilter von L02, „Alle“ zuerst.</summary>
    public static readonly IReadOnlyList<string> Filter = new[]
    {
        "Alle", "Verfügbar", ImEinsatz, WartungGeplant, "Wartung", "Gesperrt", Inaktiv
    };
}
