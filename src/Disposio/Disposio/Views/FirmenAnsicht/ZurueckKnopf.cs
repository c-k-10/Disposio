using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Disposio.Views
{
    /// <summary>
    /// Einheitlicher Zurück-Knopf für Unteransichten. Er sitzt einmal im Rahmen (FirmenAnsicht) rechts neben der
    /// Überschrift und ist nur bei Unteransichten sichtbar. Er führt dorthin zurück, wo man herkam
    /// (FirmenAnsichtKontext.Zurueck), ohne bekannte Herkunft zur Oberansicht aus dem Katalog.
    /// Eine Ansicht kann „Zurück“ zeitweise sperren: <c>kontext.ZurueckErlaubt = () =&gt; !_speichert;</c>
    /// In Formularen verwirft „Zurück“ wie „Abbrechen“ die ungespeicherten Eingaben.
    /// </summary>
    public sealed class ZurueckKnopf : Button
    {
        private FirmenAnsichtKontext? _kontext;

        public ZurueckKnopf()
        {
            if (Application.Current.Resources.TryGetValue("DashboardButton", out object stil) && stil is Style s)
                Style = s;
            HorizontalAlignment = HorizontalAlignment.Left;
            Padding = new Thickness(12, 4, 12, 4);
            MinHeight = 34;
            FontSize = 13;
            Content = "← Zurück";
            Visibility = Visibility.Collapsed;
            Click += (_, _) =>
            {
                if (_kontext is not null && (_kontext.ZurueckErlaubt?.Invoke() ?? true))
                    _kontext.Zurueck();
            };
        }

        /// <summary>Verbindet den Knopf mit der gerade geöffneten Ansicht (macht der Rahmen bei jedem Öffnen).</summary>
        public void Verbinden(FirmenAnsichtKontext kontext)
        {
            _kontext = kontext;
            string ziel = kontext.ZurueckZiel;
            Content = $"← Zurück zu {ziel}";
            AutomationProperties.SetName(this, $"Zurück zu {ziel}");
            Visibility = kontext.HatZurueck ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
