using System;
using System.Collections.Generic;

namespace Disposio.Models;

/// <summary>
/// Alles, was L01 „Meine Abteilung“ des Abteilungsleiters anzeigt. Wird in einem Rutsch geladen
/// (AbteilungsuebersichtRepository) und danach nur noch angezeigt. Alle Zahlen gelten nur für die
/// eigene Abteilung; beim Admin-Zugang (AlleAbteilungen) für das ganze Unternehmen.
/// </summary>
/// <param name="Abteilung">Name der Abteilung, null beim Admin-Zugang.</param>
/// <param name="AlleAbteilungen">Admin-Zugang: Es gibt keine eigene Abteilung, gezeigt wird die ganze Firma.</param>
/// <param name="FahrzeugeAktiv">Aktive Fahrzeuge der Abteilung (für die Kapazitätsübersicht).</param>
/// <param name="WartungenUeberfaellig">Geplante Termine, deren Datum schon vorbei ist.</param>
public sealed record Abteilungsuebersicht(
    string? Abteilung,
    bool AlleAbteilungen,
    int TourenHeute,
    int FahrzeugeVerfuegbar,
    int SchaedenOffen,
    int TankbelegeOffen,
    int WartungenDieseWoche,
    int WartungenUeberfaellig,
    int FahrzeugeAktiv,
    decimal NutzlastKg,
    int Stellplaetze,
    decimal Lademeter,
    IReadOnlyList<AbteilungsMeldung> Meldungen);

/// <summary>Eine offene Schadens- oder Tankmeldung zu einem Fahrzeug der Abteilung. Art wie in D15.</summary>
public sealed record AbteilungsMeldung(string Art, long Id, string Kennzeichen, string Titel, string Status, DateOnly Datum);
