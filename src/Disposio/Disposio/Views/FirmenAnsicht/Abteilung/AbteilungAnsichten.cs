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
            "L04" => new L04FahrzeugBearbeiten(kontext),
            "L05" => new L05Kennzahlen(kontext),
            _ => null
        };
    }
}
