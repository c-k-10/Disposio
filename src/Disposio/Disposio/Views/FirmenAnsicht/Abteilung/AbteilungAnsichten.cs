using Microsoft.UI.Xaml;

namespace Disposio.Views
{
    /// <summary>
    /// Ansichten des Abteilungsleiters (L01–L06). Eine fertige Ansicht bekommt hier genau eine Zeile.
    /// Alle Ansichten ohne Eintrag zeigen weiter den Platzhalter.
    /// </summary>
    public static class AbteilungAnsichten
    {
        public static UIElement? Erstellen(FirmenAnsichtKontext kontext) => kontext.Ansicht.Id switch
        {
            "L01" => new L01Abteilungsuebersicht(kontext),
            "L02" => new L02Fahrzeuge(kontext),
            // L03 ist dieselbe Ansicht wie D15, aber mit Rolle Abteilungsleiter und nur Fahrzeugen der eigenen Abteilung.
            "L03" => new D15Meldungen(kontext),
            "L04" => new L04FahrzeugBearbeiten(kontext),
            "L05" => new L05Kennzahlen(kontext),
            // L06 nutzt die Protokollansicht von K05, begrenzt auf die eigene Abteilung.
            "L06" => new AktionsprotokollAnsicht(alleFirmen: false, key => Application.Current.Resources[key],
                kontext.ZugriffBeenden, nurAbteilung: true),
            _ => null
        };
    }
}
