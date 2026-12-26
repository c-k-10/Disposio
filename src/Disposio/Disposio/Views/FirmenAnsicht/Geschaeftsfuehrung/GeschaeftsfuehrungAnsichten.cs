using Microsoft.UI.Xaml;

namespace Disposio.Views
{
    /// <summary>
    /// Ansichten von Inhaber / Geschäftsführer (G01–G03). Eine fertige Ansicht bekommt hier genau eine Zeile.
    /// Alle Ansichten ohne Eintrag zeigen weiter den Platzhalter.
    /// </summary>
    public static class GeschaeftsfuehrungAnsichten
    {
        public static UIElement? Erstellen(FirmenAnsichtKontext kontext) => kontext.Ansicht.Id switch
        {
            "G02" => new G02Statistik(kontext),
            "G03" => new G03Preisliste(kontext, darfAendern: true),
            _ => null
        };
    }
}
