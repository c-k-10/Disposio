using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Disposio.Models;

namespace Disposio.Services;

/// <summary>
/// „Bericht exportieren“ in L05: die Kennzahlen der Abteilung als einseitiges A4-PDF im Download-Ordner.
/// Nutzt den kleinen PDF-Schreiber aus StatistikPdf (G02), damit beide Berichte gleich aussehen.
/// </summary>
public static class AbteilungskennzahlenPdf
{
    private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>Speichert das PDF unter „Downloads“ und gibt den vollständigen Dateipfad zurück.</summary>
    /// <param name="datenstand">Wann die Zahlen aus der Datenbank geladen wurden (#218). Kann vor erstelltAm liegen.</param>
    public static string InDownloadsSpeichern(Abteilungskennzahlen daten, AbteilungsKennzahl kennzahl, DateTime datenstand,
        DateTime erstelltAm)
    {
        string ordner = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        Directory.CreateDirectory(ordner);

        // Abteilungsnamen können Zeichen enthalten, die in Dateinamen verboten sind (zum Beispiel „/“).
        string bereich = new string(Bereich(daten).Select(zeichen =>
            Path.GetInvalidFileNameChars().Contains(zeichen) ? '_' : zeichen).ToArray()).Trim();
        string name = $"Disposio Kennzahlen {bereich} {Datum(daten.Von)} bis {Datum(daten.Bis)}";

        // Eine vorhandene Datei wird nicht überschrieben: „… (2).pdf“, „… (3).pdf“ usw.
        string pfad = Path.Combine(ordner, name + ".pdf");
        for (int nummer = 2; File.Exists(pfad); nummer++)
            pfad = Path.Combine(ordner, $"{name} ({nummer}).pdf");

        using var datei = new FileStream(pfad, FileMode.CreateNew, FileAccess.Write);
        datei.Write(Erstellen(daten, kennzahl, datenstand, erstelltAm));
        return pfad;
    }

    /// <summary>Das fertige PDF als Bytes.</summary>
    public static byte[] Erstellen(Abteilungskennzahlen daten, AbteilungsKennzahl kennzahl, DateTime datenstand, DateTime erstelltAm)
    {
        const double links = 56, rechts = 539, werteSpalte = 340;
        var seite = new StatistikPdf.PdfSeite();
        string titel = $"Kennzahlen {Bereich(daten)}";

        seite.Text(links, 784, titel, 20, fett: true);
        seite.Text(links, 760, $"{daten.Firmenname} · Zeitraum {Datum(daten.Von)} bis {Datum(daten.Bis)}", 12);
        seite.Text(links, 742, $"Datenstand {datenstand.ToString("dd.MM.yyyy 'um' HH:mm 'Uhr'", Deutsch)} · " +
                               $"erstellt am {erstelltAm.ToString("dd.MM.yyyy 'um' HH:mm 'Uhr'", Deutsch)}", 9, grau: true);
        seite.Linie(links, 728, rechts, 728, dicke: 1);

        // Die vier Kennzahlen wie oben in der Ansicht.
        double y = 704;
        seite.Text(links, y, "Kennzahl", 10, fett: true, grau: true);
        seite.Text(werteSpalte, y, "Wert", 10, fett: true, grau: true);
        y -= 24;
        foreach (var (bezeichnung, wert) in new[]
        {
            ("Abgeschlossene Touren", KennzahlRechnung.Anzahl(daten.AbgeschlosseneTouren)),
            ("Pünktlich im Zeitfenster", KennzahlRechnung.Prozent(daten.Puenktlichkeit)),
            ("Ø Lademeter-Auslastung", KennzahlRechnung.Prozent(daten.Auslastung)),
            ("Verspätete Anlieferungen", daten.VerspaeteteAnlieferungenText)
        })
        {
            seite.Text(links, y, bezeichnung, 11);
            seite.Text(werteSpalte, y, wert, 11);
            seite.Linie(links, y - 8, rechts, y - 8, dicke: 0.4);
            y -= 24;
        }

        // Die gewählte Kennzahl der letzten Werktage.
        y -= 14;
        seite.Text(links, y, $"{KennzahlRechnung.Name(kennzahl)} · letzte Werktage", 13, fett: true);
        y -= 24;
        foreach (KennzahlTag tag in daten.LetzteWerktage(kennzahl))
        {
            seite.Text(links, y, $"{KennzahlRechnung.Wochentag(tag.Tag)} {tag.Tag.ToString("dd.MM.yyyy", Deutsch)}", 11);
            seite.Text(werteSpalte, y, KennzahlRechnung.Wert(kennzahl, tag.Wert), 11);
            seite.Linie(links, y - 8, rechts, y - 8, dicke: 0.4);
            y -= 22;
        }

        // Ergebnis nach Fahrzeugklasse. Mehr als acht Klassen passen neben den Hinweisen nicht auf eine Seite.
        y -= 14;
        seite.Text(links, y, "Ergebnis nach Fahrzeugklasse", 13, fett: true);
        y -= 24;
        const double touren = 250, puenktlich = 340, auslastung = 450;
        seite.Text(links, y, "Fahrzeugklasse", 10, fett: true, grau: true);
        seite.Text(touren, y, "Touren", 10, fett: true, grau: true);
        seite.Text(puenktlich, y, "Pünktlichkeit", 10, fett: true, grau: true);
        seite.Text(auslastung, y, "Ø Auslastung", 10, fett: true, grau: true);
        y -= 22;
        var klassen = daten.NachFahrzeugklasse();
        if (klassen.Count == 0)
            seite.Text(links, y, "Keine abgeschlossenen Touren im Zeitraum.", 11, grau: true);
        foreach (KennzahlKlasse klasse in klassen.Take(8))
        {
            seite.Text(links, y, klasse.Fahrzeugklasse, 11);
            seite.Text(touren, y, KennzahlRechnung.Anzahl(klasse.Touren), 11);
            seite.Text(puenktlich, y, KennzahlRechnung.Prozent(klasse.Puenktlichkeit), 11);
            seite.Text(auslastung, y, KennzahlRechnung.Prozent(klasse.Auslastung), 11);
            seite.Linie(links, y - 8, rechts, y - 8, dicke: 0.4);
            y -= 22;
        }
        if (klassen.Count > 8)
        {
            // Nicht still abschneiden (#219).
            seite.Text(links, y, $"… und {klassen.Count - 8} weitere Fahrzeugklassen (vollständig in der Ansicht L05).", 9, grau: true);
            y -= 18;
        }

        // #219: Was in den Zahlen fehlt, steht auch im Bericht. „–“ heißt immer „kein Wert“, nie 0.
        var hinweise = daten.DatenHinweise();
        if (hinweise.Count > 0)
        {
            y = Math.Min(y - 10, 175);
            seite.Text(links, y, "Hinweise zur Datengrundlage", 10, fett: true);
            foreach (string hinweis in hinweise)
            {
                bool erste = true;
                foreach (string zeile in Umbrechen(hinweis, 105))
                {
                    y -= erste ? 14 : 11;
                    seite.Text(links + (erste ? 0 : 8), y, (erste ? "• " : "") + zeile, 8);
                    erste = false;
                }
            }
        }

        seite.Text(links, 72, "„–“ = kein Wert vorhanden bzw. nicht berechenbar (nicht 0).", 8, grau: true);
        seite.Text(links, 60, "Grundlage: abgeschlossene Touren mit Start im Zeitraum (deutsche Zeit).", 8, grau: true);
        seite.Text(links, 48, "Pünktlich = Zustellung mit Ist-Ankunft bis zum Ende des Zeitfensters. Auslastung = geladene / nutzbare Lademeter.", 8, grau: true);
        seite.Text(links, 36, "Erstellt mit Disposio", 8, grau: true);

        return seite.AlsPdf($"{titel} - {daten.Firmenname}");
    }

    // Einfacher Zeilenumbruch an Leerzeichen; die PDF-Seite kann selbst nicht umbrechen.
    private static IEnumerable<string> Umbrechen(string text, int maxZeichen)
    {
        var zeile = new System.Text.StringBuilder();
        foreach (string wort in text.Split(' '))
        {
            if (zeile.Length > 0 && zeile.Length + 1 + wort.Length > maxZeichen)
            {
                yield return zeile.ToString();
                zeile.Clear();
            }
            if (zeile.Length > 0)
                zeile.Append(' ');
            zeile.Append(wort);
        }
        if (zeile.Length > 0)
            yield return zeile.ToString();
    }

    private static string Bereich(Abteilungskennzahlen daten) =>
        daten.AlleAbteilungen ? "Unternehmen" : $"Abteilung {daten.Abteilung ?? ""}".Trim();

    private static string Datum(DateOnly tag) => tag.ToString("dd.MM.yyyy", Deutsch);
}
