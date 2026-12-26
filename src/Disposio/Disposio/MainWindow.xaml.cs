using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Windowing;
using WinRT.Interop;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Disposio.Views;
using Disposio.Services;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.


namespace Disposio
{
    // Womit das Fenster startet. Die beiden Vorschauen gibt es nur im Debug-Build.
    public enum StartAnsicht
    {
        Anmeldung,
        DashboardVorschau,
        FirmenVorschau
    }

    public sealed partial class MainWindow : Window
    {
        // Das offene Fenster, damit die Seiten beim Wechsel Hell/Dunkel auch die Titelleiste umfärben können.
        private static MainWindow? _aktuell;

        // Schließen über das „X“: erst nachfragen. Ist es bestätigt, schließt das zweite Close() ohne erneute Frage.
        private bool _schliessenBestaetigt;
        private bool _frageOffen;

        /// <summary>
        /// Färbt die Windows-Titelleiste (mit Minimieren/Maximieren/Schließen) passend zur App:
        /// hell weiß, dunkel wie die obere Leiste der App. So gibt es im Dark Mode keinen weißen Balken mehr.
        /// </summary>
        public static void TitelleisteFaerben(bool hell) => TitelleisteFaerben(_aktuell, hell);

        /// <summary>Dasselbe für ein anderes Fenster der App, z. B. das Einstellungsfenster.</summary>
        public static void TitelleisteFaerben(Window? fenster, bool hell)
        {
            if (fenster?.AppWindow?.TitleBar is not { } leiste)
                return;
            try
            {
                Windows.UI.Color hintergrund = Farbe(hell ? 0xFFFFFF : 0x1B2129);
                Windows.UI.Color text = Farbe(hell ? 0x1F2933 : 0xE6EAF0);
                Windows.UI.Color leise = Farbe(hell ? 0x6B7280 : 0x9AA3B0);
                Windows.UI.Color hover = Farbe(hell ? 0xF0F1F3 : 0x232A33);
                Windows.UI.Color gedrueckt = Farbe(hell ? 0xE3E6EB : 0x2E3641);

                leiste.BackgroundColor = hintergrund;
                leiste.ForegroundColor = text;
                leiste.InactiveBackgroundColor = hintergrund;
                leiste.InactiveForegroundColor = leise;
                leiste.ButtonBackgroundColor = hintergrund;
                leiste.ButtonForegroundColor = text;
                leiste.ButtonInactiveBackgroundColor = hintergrund;
                leiste.ButtonInactiveForegroundColor = leise;
                leiste.ButtonHoverBackgroundColor = hover;
                leiste.ButtonHoverForegroundColor = text;
                leiste.ButtonPressedBackgroundColor = gedrueckt;
                leiste.ButtonPressedForegroundColor = text;
            }
            catch (Exception)
            {
                // Ältere Windows-Versionen erlauben keine eigenen Farben. Dann bleibt die Standard-Titelleiste.
            }
        }

        private static Windows.UI.Color Farbe(int rgb) => Microsoft.UI.ColorHelper.FromArgb(
            0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

        public MainWindow() : this(StartAnsicht.Anmeldung)
        {
        }

        public MainWindow(StartAnsicht start)
        {
            this.InitializeComponent();
            _aktuell = this;
            TitelleisteFaerben(DarstellungSpeicher.IstHell);
            // Ein Frame ist der Bereich, in dem WinUI zwischen Seiten navigiert.
            // Ein normaler Start beginnt immer beim Login. Nur die ausdrücklichen Debug-
            // Startprofile dürfen eine als solche gekennzeichnete Entwicklungsansicht öffnen.
            var runtimeFrame = new Frame();
            BenutzerSitzung.Abmelden();
            Type startPage = typeof(LoginPage);
#if DEBUG
            if (start == StartAnsicht.DashboardVorschau)
            {
                BenutzerSitzung.EntwicklungsansichtStarten();
                startPage = typeof(DashboardAnsicht);
            }
            else if (start == StartAnsicht.FirmenVorschau)
            {
                BenutzerSitzung.FirmenVorschauStarten();
                startPage = typeof(FirmenAnsicht);
            }
#endif
            runtimeFrame.Navigate(startPage);
            this.Content = runtimeFrame;

            // „X“, Alt+F4 oder Schließen aus der Taskleiste: erst fragen, ob wirklich geschlossen werden soll.
            AppWindow.Closing += Fenster_Closing;

            // Fenster schließen zählt auch als Abmeldung (für D01 „Seit Ihrer letzten Schicht“).
            // Höchstens 3 Sekunden warten, damit das Schließen nie hängt. Task.Run: kein Warten auf dem UI-Thread-Kontext.
            Closed += (_, _) =>
            {
                if (BenutzerSitzung.AktuellerBenutzer is { } benutzer)
                    Task.Run(() => TagesuebersichtRepository.AbmeldungSpeichernAsync(benutzer.Id)).Wait(TimeSpan.FromSeconds(3));
            };
        }

        // Das Schließen wird zuerst abgebrochen und die Frage gezeigt. Bei „Schließen“ wird das Fenster danach
        // wirklich geschlossen (das Einstellungsfenster mit, sonst liefe die App unsichtbar weiter).
        private async void Fenster_Closing(AppWindow sender, AppWindowClosingEventArgs args)
        {
            if (_schliessenBestaetigt)
                return;
            args.Cancel = true;
            if (_frageOffen || Content?.XamlRoot is not { } xamlRoot)
                return;

            _frageOffen = true;
            try
            {
                var frage = SchliessenFrageErstellen(DarstellungSpeicher.IstHell, DarstellungSpeicher.Akzent, xamlRoot);
                if (await frage.ShowAsync() != ContentDialogResult.Primary)
                    return;
            }
            catch (Exception)
            {
                // Es ist gerade schon ein anderer Dialog offen (WinUI erlaubt nur einen). Dann bleibt das Fenster offen.
                return;
            }
            finally
            {
                _frageOffen = false;
            }

            _schliessenBestaetigt = true;
            EinstellungenFenster.Schliessen();
            Close();
        }

        /// <summary>
        /// Die Frage im Stil der App: Karte mit feinem Rand und 4-px-Ecken, Symbol im grauen Kasten,
        /// Hinweis als Statuszeile mit Strich links, „Schließen“ in der Akzentfarbe, „Abbrechen“ als normaler Knopf.
        /// Die Farben werden hier selbst gesetzt (gleiche Werte wie FirmenAnsicht.ApplyAppearance),
        /// weil die gemeinsamen Pinsel auf der Anmeldeseite noch die Startwerte haben.
        /// </summary>
        private static ContentDialog SchliessenFrageErstellen(bool hell, string akzentHex, XamlRoot xamlRoot)
        {
            var flaeche = Pinsel(hell ? 0xFFFFFF : 0x1B2129);
            var rand = Pinsel(hell ? 0xD5D9E0 : 0x2E3641);
            var text = Pinsel(hell ? 0x1F2933 : 0xE6EAF0);
            var leise = Pinsel(hell ? 0x6B7280 : 0x9AA3B0);
            var kasten = Pinsel(hell ? 0xF0F1F3 : 0x232A33);
            var warnung = Pinsel(hell ? 0xC62828 : 0xFF7B7B);

            // Disposio-Blau ist im Dark Mode zu dunkel, dort gilt wie in der App das helle Blau.
            if (!DarstellungSpeicher.IstFarbe(akzentHex))
                akzentHex = "#263749";
            if (!hell && string.Equals(akzentHex, "#263749", StringComparison.OrdinalIgnoreCase))
                akzentHex = "#A9C4E4";
            var akzentFarbe = Farbe(Convert.ToInt32(akzentHex.Substring(1), 16));
            var akzent = new SolidColorBrush(akzentFarbe);
            var akzentText = new SolidColorBrush(AkzentSchrift(akzentFarbe));

            var symbol = new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(4),
                Background = kasten,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new FontIcon
                {
                    Glyph = "\uE7E8", // Ein/Aus-Symbol
                    FontSize = 20,
                    Foreground = akzent,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            var texte = new StackPanel { Spacing = 6 };
            texte.Children.Add(new TextBlock
            {
                Text = "Disposio schließen?",
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = text,
                TextWrapping = TextWrapping.Wrap
            });
            texte.Children.Add(new TextBlock
            {
                Text = "Sind Sie sicher, dass Sie Disposio schließen möchten?",
                FontSize = 15,
                Foreground = leise,
                TextWrapping = TextWrapping.Wrap
            });

            var kopf = new Grid { ColumnSpacing = 16 };
            kopf.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            kopf.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            kopf.Children.Add(symbol);
            Grid.SetColumn(texte, 1);
            kopf.Children.Add(texte);

            // Statuszeile wie in der Fahrer-App, hier mit rotem Strich als Warnung.
            var hinweis = new Border
            {
                Background = kasten,
                BorderBrush = warnung,
                BorderThickness = new Thickness(3, 0, 0, 0),
                Padding = new Thickness(12),
                Child = new TextBlock
                {
                    Text = "Nicht gespeicherte Eingaben gehen verloren.",
                    FontSize = 14,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = text,
                    TextWrapping = TextWrapping.Wrap
                }
            };

            var inhalt = new StackPanel { Spacing = 18, Width = 400, Padding = new Thickness(0, 4, 0, 4) };
            inhalt.Children.Add(kopf);
            inhalt.Children.Add(hinweis);

            var dialog = new ContentDialog
            {
                Content = inhalt,
                PrimaryButtonText = "Schließen",
                CloseButtonText = "Abbrechen",
                // Kein Standardknopf: WinUI würde ihn sonst blau einfärben und unseren Stil überschreiben.
                // Esc bricht trotzdem ab; Enter schließt so auch nicht aus Versehen.
                DefaultButton = ContentDialogButton.None,
                RequestedTheme = hell ? ElementTheme.Light : ElementTheme.Dark,
                Background = kasten,
                BorderBrush = rand,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                PrimaryButtonStyle = KnopfStil(akzent, akzent, akzentText, fett: true),
                CloseButtonStyle = KnopfStil(flaeche, rand, text, fett: false),
                XamlRoot = xamlRoot
            };
            // Oberer Teil wie eine Karte, die Knopfleiste darunter im grauen Ton, Trennlinie in Randfarbe.
            dialog.Resources["ContentDialogTopOverlay"] = flaeche;
            dialog.Resources["ContentDialogSeparatorBorderBrush"] = rand;
            dialog.Resources["ContentDialogForeground"] = text;
            return dialog;
        }

        // Knöpfe auf Basis von DashboardButton (4-px-Ecken, Abdunkeln beim Überfahren), nur mit eigenen Farben.
        private static Style KnopfStil(Brush hintergrund, Brush rahmen, Brush schrift, bool fett)
        {
            var stil = new Style(typeof(Button));
            if (Application.Current.Resources.TryGetValue("DashboardButton", out var basis) && basis is Style basisStil)
                stil.BasedOn = basisStil;
            stil.Setters.Add(new Setter(Control.BackgroundProperty, hintergrund));
            stil.Setters.Add(new Setter(Control.BorderBrushProperty, rahmen));
            stil.Setters.Add(new Setter(Control.ForegroundProperty, schrift));
            stil.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch));
            if (fett)
                stil.Setters.Add(new Setter(Control.FontWeightProperty, Microsoft.UI.Text.FontWeights.SemiBold));
            return stil;
        }

        private static SolidColorBrush Pinsel(int rgb) => new(Farbe(rgb));

        // Schwarz oder Weiß, je nachdem, was auf der Akzentfarbe besser lesbar ist (wie in der FirmenAnsicht).
        private static Windows.UI.Color AkzentSchrift(Windows.UI.Color farbe)
        {
            static double Linear(byte wert)
            {
                double kanal = wert / 255.0;
                return kanal <= 0.04045 ? kanal / 12.92 : Math.Pow((kanal + 0.055) / 1.055, 2.4);
            }

            double helligkeit = 0.2126 * Linear(farbe.R) + 0.7152 * Linear(farbe.G) + 0.0722 * Linear(farbe.B);
            return (helligkeit + 0.05) / 0.05 >= 1.05 / (helligkeit + 0.05)
                ? Microsoft.UI.Colors.Black
                : Microsoft.UI.Colors.White;
        }
    }
}



