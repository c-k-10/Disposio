using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Threading.Tasks;
using Disposio.Models;
using Disposio.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Disposio.Views
{
    /// <summary>
    /// Eigenes Fenster „Einstellungen“ (US-35). Öffnet sich über das Profilbild oben rechts → „Einstellungen“.
    /// Links die Bereiche, rechts der Inhalt – wie man es aus anderen Programmen kennt. Es gibt immer nur ein
    /// Einstellungsfenster; ein zweiter Klick holt es nach vorne. Beim Abmelden schließt es sich.
    /// Nur in C# gebaut (kein eigenes XAML), Farben und Stile kommen aus Themes/FirmenStil.xaml.
    /// Konto und Darstellung sind vorerst nur Anzeige; Benachrichtigungen: Arten ein/aus und Vorlaufzeiten
    /// (US-35 #278–#282, #209).
    /// </summary>
    public sealed class EinstellungenFenster : Window
    {
        private static EinstellungenFenster? _offen;

        /// <summary>Die eigenen Vorlaufzeiten wurden gespeichert: Die Glocke soll gleich neu laden.</summary>
        public static event Action? BenachrichtigungenGeaendert;

        private readonly BenachrichtigungEinstellungRepository _einstellungen = new();

        private readonly Grid _wurzel = new();
        private readonly NavigationView _navigation;
        private readonly StackPanel _inhalt = new() { Spacing = 14, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly string _name;
        private readonly string _rollen;
        private readonly IReadOnlyList<BenachrichtigungsArt> _arten; // die zu den Rollen passenden Arten (#278)
        private int _anzeigeNummer; // erkennt, ob ein Bereich noch angezeigt wird, wenn das Laden fertig ist

        /// <summary>Öffnet das Fenster oder holt das schon offene nach vorne.</summary>
        public static void Oeffnen(bool hell, string name, string rollen, IReadOnlyList<FirmenRolle> firmenRollen)
        {
            if (_offen is not null)
            {
                _offen.Activate();
                return;
            }
            _offen = new EinstellungenFenster(hell, name, rollen, firmenRollen);
            _offen.Activate();
        }

        /// <summary>Hell/Dunkel geändert: das offene Fenster mitfärben.</summary>
        public static void DarstellungAnwenden(bool hell)
        {
            if (_offen is null)
                return;
            _offen._wurzel.RequestedTheme = hell ? ElementTheme.Light : ElementTheme.Dark;
            MainWindow.TitelleisteFaerben(_offen, hell);
        }

        /// <summary>Beim Abmelden: Einstellungen gehören zur angemeldeten Person.</summary>
        public static void Schliessen() => _offen?.Close();

        private EinstellungenFenster(bool hell, string name, string rollen, IReadOnlyList<FirmenRolle> firmenRollen)
        {
            _name = name;
            _rollen = rollen;
            _arten = BenachrichtigungsArt.Fuer(firmenRollen);
            Title = "Einstellungen – Disposio";
            GroesseUndMitte(1500, 1000);

            _navigation = new NavigationView
            {
                PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
                IsSettingsVisible = false,
                IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
                IsPaneToggleButtonVisible = false,
                OpenPaneLength = 220,
                PaneTitle = "Einstellungen"
            };
            _navigation.MenuItems.Add(Bereich("Konto", "\uE77B"));
            _navigation.MenuItems.Add(Bereich("Benachrichtigungen", "\uEA8F"));
            _navigation.MenuItems.Add(Bereich("Darstellung", "\uE790"));
            _navigation.SelectionChanged += (_, e) =>
            {
                if (e.SelectedItem is NavigationViewItem { Tag: string bereich })
                    BereichAnzeigen(bereich);
            };
            _navigation.Content = new ScrollViewer
            {
                Padding = new Thickness(32, 24, 32, 24),
                Content = _inhalt
            };

            _wurzel.Background = Pinsel("BackgroundBrush");
            _wurzel.Children.Add(_navigation);
            Content = _wurzel;
            _wurzel.RequestedTheme = hell ? ElementTheme.Light : ElementTheme.Dark;
            MainWindow.TitelleisteFaerben(this, hell);

            _navigation.SelectedItem = _navigation.MenuItems[0];
            Closed += (_, _) => _offen = null;
        }

        // Groß und mittig auf dem Bildschirm, auf dem die App gerade ist. breite/hoehe sind wie in XAML gemeint;
        // AppWindow rechnet in echten Bildschirmpunkten, deshalb mit der Windows-Skalierung (z. B. 150 %)
        // malnehmen – sonst wirkt das Fenster auf skalierten Bildschirmen zu klein.
        // Höchstens 90 % der freien Fläche.
        private void GroesseUndMitte(int breite, int hoehe)
        {
            if (AppWindow is not { } fenster)
                return;
            try
            {
                double skalierung = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
                if (skalierung <= 0)
                    skalierung = 1;
                breite = (int)(breite * skalierung);
                hoehe = (int)(hoehe * skalierung);
                DisplayArea bildschirm = DisplayArea.GetFromWindowId(fenster.Id, DisplayAreaFallback.Nearest);
                Windows.Graphics.RectInt32 flaeche = bildschirm.WorkArea;
                breite = Math.Min(breite, (int)(flaeche.Width * 0.9));
                hoehe = Math.Min(hoehe, (int)(flaeche.Height * 0.9));
                fenster.MoveAndResize(new Windows.Graphics.RectInt32(
                    flaeche.X + (flaeche.Width - breite) / 2, flaeche.Y + (flaeche.Height - hoehe) / 2, breite, hoehe));
            }
            catch (Exception)
            {
                fenster.Resize(new Windows.Graphics.SizeInt32(breite, hoehe));
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        private static NavigationViewItem Bereich(string name, string symbol) => new()
        {
            Content = name,
            Tag = name,
            Icon = new FontIcon { Glyph = symbol }
        };

        private void BereichAnzeigen(string bereich)
        {
            _anzeigeNummer++;
            _inhalt.Children.Clear();
            _inhalt.Children.Add(new TextBlock { Text = bereich, Style = Stil("UeberschriftText") });
            switch (bereich)
            {
                case "Konto":
                    _inhalt.Children.Add(Karte(
                        Zeile("Name", _name),
                        Zeile("Rollen", _rollen)));
                    _inhalt.Children.Add(Hinweis("Weitere Kontoeinstellungen folgen."));
                    break;
                case "Benachrichtigungen":
                    _ = BenachrichtigungenAnzeigenAsync();
                    break;
                case "Darstellung":
                    _inhalt.Children.Add(Hinweis("Farbe und Hell/Dunkel stellen Sie oben in der Leiste ein. " +
                                                 "Weitere Einstellungen folgen."));
                    break;
            }
        }

        // US-35 (#278–#282) und #209: welche Arten die Glocke zeigt und wie früh sie erinnert. Gilt nur für diese
        // Person; gespeichert in public.benachrichtigung_einstellung (#279). Ampeln in den Ansichten bleiben fest.
        private async Task BenachrichtigungenAnzeigenAsync()
        {
            int nummer = _anzeigeNummer;
            var laden = new ProgressRing { IsActive = true, HorizontalAlignment = HorizontalAlignment.Left };
            _inhalt.Children.Add(laden);
            BenachrichtigungEinstellung aktuell;
            try
            {
                aktuell = await _einstellungen.LadenAsync();
            }
            catch (Exception fehler)
            {
                if (nummer != _anzeigeNummer)
                    return;
                _inhalt.Children.Remove(laden);
                _inhalt.Children.Add(Fehler(fehler is BenachrichtigungTabelleFehltException
                    ? fehler.Message : "Die Einstellungen konnten nicht geladen werden."));
                return;
            }
            if (nummer != _anzeigeNummer)
                return; // Inzwischen anderer Bereich gewählt.
            _inhalt.Children.Remove(laden);

            if (_arten.Count == 0)
            {
                _inhalt.Children.Add(Hinweis("Für Ihre Rolle gibt es keine Benachrichtigungen."));
                return;
            }

            // 1. Welche Benachrichtigungen (#278, #282)
            _inhalt.Children.Add(new TextBlock { Text = "Was soll die Glocke melden?", Style = Stil("FeldLabel") });
            var schalter = new Dictionary<string, ToggleSwitch>();
            var schalterListe = new StackPanel { Spacing = 4 };
            foreach (BenachrichtigungsArt art in _arten)
            {
                var umschalter = new ToggleSwitch
                {
                    IsOn = aktuell.IstAn(art.Code),
                    IsEnabled = art.Abschaltbar,
                    OnContent = "An",
                    OffContent = "Aus"
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(umschalter, art.Name);
                schalter[art.Code] = umschalter;
                var texte = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                texte.Children.Add(new TextBlock { Text = art.Name, Style = Stil("NormalText") });
                texte.Children.Add(new TextBlock { Text = art.Beschreibung, Style = Stil("HinweisText"), TextWrapping = TextWrapping.Wrap });
                var zeile = new Grid { ColumnSpacing = 16 };
                zeile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                zeile.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(umschalter, 1);
                zeile.Children.Add(texte);
                zeile.Children.Add(umschalter);
                schalterListe.Children.Add(zeile);
            }
            _inhalt.Children.Add(Karte(schalterListe));

            // 2. Vorlaufzeiten (#209) – nur, wenn Dokumente oder Wartung zur Rolle gehören.
            NumberBox? dokument = null, wartungTage = null, wartungKm = null;
            var felder = new List<UIElement>();
            if (schalter.TryGetValue("Dokument", out ToggleSwitch? dokSchalter))
            {
                dokument = Zahlenfeld("Fahrzeugdokumente – Tage vor Ablauf", aktuell.DokumentTage,
                    BenachrichtigungEinstellung.MinDokumentTage, BenachrichtigungEinstellung.MaxDokumentTage, 1);
                Koppeln(dokSchalter, dokument);
                felder.Add(dokument);
            }
            if (schalter.TryGetValue("Wartung", out ToggleSwitch? wartSchalter))
            {
                wartungTage = Zahlenfeld("Wartung – Tage vor dem Termin", aktuell.WartungTage,
                    BenachrichtigungEinstellung.MinWartungTage, BenachrichtigungEinstellung.MaxWartungTage, 1);
                wartungKm = Zahlenfeld("Wartung – Kilometer vor dem fälligen Stand", aktuell.WartungKm,
                    BenachrichtigungEinstellung.MinWartungKm, BenachrichtigungEinstellung.MaxWartungKm, 100);
                Koppeln(wartSchalter, wartungTage);
                Koppeln(wartSchalter, wartungKm);
                felder.Add(wartungTage);
                felder.Add(wartungKm);
            }
            if (felder.Count > 0)
            {
                _inhalt.Children.Add(new TextBlock { Text = "Wie früh erinnern?", Style = Stil("FeldLabel") });
                _inhalt.Children.Add(Karte(felder.ToArray()));
            }

            var status = new TextBlock { Style = Stil("HinweisText"), TextWrapping = TextWrapping.Wrap };
            var speichern = new Button { Content = "Speichern", Style = Stil("PrimaryButton") };
            var standard = new Button { Content = "Voreinstellung", Style = Stil("DashboardButton") };
            standard.Click += (_, _) =>
            {
                foreach (ToggleSwitch umschalter in schalter.Values)
                    umschalter.IsOn = true;
                if (dokument is not null)
                    dokument.Value = BenachrichtigungEinstellung.Standard.DokumentTage;
                if (wartungTage is not null)
                    wartungTage.Value = BenachrichtigungEinstellung.Standard.WartungTage;
                if (wartungKm is not null)
                    wartungKm.Value = BenachrichtigungEinstellung.Standard.WartungKm;
                status.Text = "Voreinstellung eingetragen – noch nicht gespeichert.";
            };
            bool speichert = false;
            speichern.Click += async (_, _) =>
            {
                if (speichert)
                    return;
                if (new[] { dokument, wartungTage, wartungKm }.Any(feld => feld is not null && double.IsNaN(feld.Value)))
                {
                    status.Text = "Bitte alle Zahlenfelder ausfüllen.";
                    return;
                }
                // Felder, die es für diese Rolle nicht gibt, behalten ihren gespeicherten Wert.
                var neu = new BenachrichtigungEinstellung(
                    dokument is null ? aktuell.DokumentTage : (int)dokument.Value,
                    wartungTage is null ? aktuell.WartungTage : (int)wartungTage.Value,
                    wartungKm is null ? aktuell.WartungKm : (int)wartungKm.Value,
                    // Ausgeschaltete Arten anderer Rollen bleiben erhalten, die eigenen kommen aus den Schaltern.
                    aktuell.Aus.Where(code => !schalter.ContainsKey(code))
                        .Concat(schalter.Where(paar => !paar.Value.IsOn).Select(paar => paar.Key))
                        .Where(code => BenachrichtigungsArt.Finden(code) is { Abschaltbar: true })
                        .Distinct().ToArray());
                speichert = true;
                speichern.IsEnabled = false;
                status.Text = "Wird gespeichert …";
                try
                {
                    await _einstellungen.SpeichernAsync(neu);
                    aktuell = neu;
                    status.Text = "Gespeichert. Die Glocke richtet sich ab jetzt danach.";
                    BenachrichtigungenGeaendert?.Invoke();
                }
                catch (Exception fehler) when (fehler is ArgumentException or InvalidOperationException
                                                   or BenachrichtigungTabelleFehltException)
                {
                    status.Text = fehler.Message;
                }
                catch (Exception)
                {
                    status.Text = "Speichern hat nicht geklappt. Bitte Verbindung prüfen und erneut versuchen.";
                }
                finally
                {
                    speichert = false;
                    speichern.IsEnabled = BenachrichtigungEinstellungRepository.Verfuegbar;
                }
            };
            var knoepfe = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            knoepfe.Children.Add(speichern);
            knoepfe.Children.Add(standard);
            if (!BenachrichtigungEinstellungRepository.Verfuegbar)
            {
                speichern.IsEnabled = false;
                status.Text = "In der Vorschau können keine Einstellungen gespeichert werden.";
            }
            _inhalt.Children.Add(knoepfe);
            _inhalt.Children.Add(status);
            if (felder.Count > 0)
                _inhalt.Children.Add(Hinweis("Die Ampeln in den Fuhrpark-Ansichten bleiben bei den festen Werten " +
                                             "(30 Tage, 14 Tage, 1.000 km)."));
        }

        // Ausgeschaltete Art: ihre Vorlaufzeit ist dann ohne Bedeutung und wird gesperrt.
        private static void Koppeln(ToggleSwitch umschalter, NumberBox feld)
        {
            feld.IsEnabled = umschalter.IsOn;
            umschalter.Toggled += (_, _) => feld.IsEnabled = umschalter.IsOn;
        }

        private static NumberBox Zahlenfeld(string titel, int wert, int min, int max, int schritt) => new()
        {
            Header = $"{titel} ({min.ToString("N0", Kultur)}–{max.ToString("N0", Kultur)})",
            Value = wert,
            Minimum = min,
            Maximum = max,
            SmallChange = schritt,
            LargeChange = schritt * 10,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
            NumberFormatter = new Windows.Globalization.NumberFormatting.DecimalFormatter
            {
                FractionDigits = 0,
                IntegerDigits = 1,
                IsGrouped = true,
                NumberRounder = new Windows.Globalization.NumberFormatting.IncrementNumberRounder { Increment = 1 }
            },
            MaxWidth = 320,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        private static readonly CultureInfo Kultur = CultureInfo.GetCultureInfo("de-DE");

        private static TextBlock Fehler(string text) =>
            new() { Text = text, Style = Stil("FehlerText"), TextWrapping = TextWrapping.Wrap };

        private static Border Karte(params UIElement[] zeilen)
        {
            var stapel = new StackPanel { Spacing = 12 };
            foreach (UIElement zeile in zeilen)
                stapel.Children.Add(zeile);
            return new Border { Style = Stil("KarteStyle"), Child = stapel };
        }

        private static StackPanel Zeile(string bezeichnung, string wert)
        {
            var zeile = new StackPanel { Spacing = 2 };
            zeile.Children.Add(new TextBlock { Text = bezeichnung, Style = Stil("FeldLabel") });
            zeile.Children.Add(new TextBlock { Text = wert, Style = Stil("NormalText"), TextWrapping = TextWrapping.Wrap });
            return zeile;
        }

        private static TextBlock Hinweis(string text) =>
            new() { Text = text, Style = Stil("HinweisText"), TextWrapping = TextWrapping.Wrap };

        private static Style Stil(string key) => (Style)Application.Current.Resources[key];

        private static Brush Pinsel(string key) => (Brush)Application.Current.Resources[key];
    }
}
