using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Disposio.Models;
using Disposio.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Disposio.Views
{
    // Glocke in der oberen Leiste (US-10 #208–#212): rote Zahl = ungelesene Benachrichtigungen, Glocke rot bei
    // einer kritischen. Klick öffnet die Liste; ein Eintrag führt zur passenden Ansicht und gilt dann als gelesen.
    // Beim Anmelden und danach alle 5 Minuten: Abgleich und Laden (BenachrichtigungRepository).
    // Nicht in der Vorschau, beim Admin-Zugang und bei gesperrter Firma.
    public sealed partial class FirmenAnsicht
    {
        private static readonly TimeSpan BenachrichtigungTakt = TimeSpan.FromMinutes(5);

        private readonly BenachrichtigungRepository _benachrichtigungen = new();
        private DispatcherTimer? _benachrichtigungTimer;
        private IReadOnlyList<Benachrichtigung> _benachrichtigungListe = Array.Empty<Benachrichtigung>();
        private bool _benachrichtigungLaedt;
        private DateTime _benachrichtigungStand = DateTime.MinValue;

        // Beim Öffnen der Liste neu abgleichen, wenn der letzte Abgleich älter ist. So verschwindet z. B. eine
        // Nachricht, die in D09 schon gelesen wurde, ohne auf den 5-Minuten-Takt zu warten.
        private static readonly TimeSpan GlockeFrischGenug = TimeSpan.FromSeconds(15);

        private void BenachrichtigungenEinrichten()
        {
            BenachrichtigungenBeenden();
            bool sichtbar = !BenutzerSitzung.IstFirmenVorschau && BenutzerSitzung.Firmenzugang is null && !_nurStatistik
                && _rollen.Any(BenachrichtigungRepository.RolleMitBenachrichtigungen);
            GlockeButton.Visibility = sichtbar ? Visibility.Visible : Visibility.Collapsed;
            if (!sichtbar)
                return;

            _benachrichtigungTimer = new DispatcherTimer { Interval = BenachrichtigungTakt };
            _benachrichtigungTimer.Tick += async (_, _) => await BenachrichtigungenAktualisierenAsync();
            _benachrichtigungTimer.Start();
            EinstellungenFenster.BenachrichtigungenGeaendert += EinstellungenGeaendert;
            _ = BenachrichtigungenAktualisierenAsync();
        }

        private void BenachrichtigungenBeenden()
        {
            EinstellungenFenster.BenachrichtigungenGeaendert -= EinstellungenGeaendert;
            _benachrichtigungTimer?.Stop();
            _benachrichtigungTimer = null;
        }

        // Eigene Vorlaufzeiten gespeichert (#209): sofort neu laden statt auf den Takt zu warten.
        private void EinstellungenGeaendert() => _ = BenachrichtigungenAktualisierenAsync();

        // Liste sofort mit dem bekannten Stand füllen und, wenn nötig, im Hintergrund neu abgleichen.
        private void GlockeFlyout_Opening(object sender, object e)
        {
            GlockeListeAufbauen();
            if (DateTime.Now - _benachrichtigungStand > GlockeFrischGenug)
                _ = BenachrichtigungenAktualisierenAsync();
        }

        private async Task BenachrichtigungenAktualisierenAsync()
        {
            if (_benachrichtigungLaedt)
                return;
            _benachrichtigungLaedt = true;
            try
            {
                _benachrichtigungListe = await _benachrichtigungen.AbgleichenUndLadenAsync(_rollen);
                _benachrichtigungStand = DateTime.Now;
                GlockeHinweis.Text = _benachrichtigungen.DispositionHinweis ?? "";
            }
            catch (BenachrichtigungTabelleFehltException fehler)
            {
                _benachrichtigungListe = Array.Empty<Benachrichtigung>();
                GlockeHinweis.Text = fehler.Message;
            }
            catch (UnauthorizedAccessException)
            {
                // Rolle entzogen: Die Ansichten beenden die Sitzung selbst; die Glocke bleibt einfach leer.
                _benachrichtigungListe = Array.Empty<Benachrichtigung>();
                GlockeHinweis.Text = "";
            }
            catch (Exception)
            {
                // Verbindung weg o. Ä.: alten Stand behalten und es im nächsten Takt erneut versuchen.
                GlockeHinweis.Text = "Benachrichtigungen konnten gerade nicht aktualisiert werden.";
            }
            finally
            {
                _benachrichtigungLaedt = false;
            }
            GlockeAnzeigen();
        }

        // Zähler und Farbe der Glocke.
        private void GlockeAnzeigen()
        {
            int ungelesen = _benachrichtigungListe.Count(b => !b.Gelesen);
            bool kritisch = _benachrichtigungListe.Any(b => b.Kritisch && !b.Gelesen);
            GlockeZahlText.Text = ungelesen > 99 ? "99+" : ungelesen.ToString(System.Globalization.CultureInfo.CurrentCulture);
            GlockeZahl.Visibility = ungelesen > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (kritisch)
                GlockeSymbol.Foreground = WartungsAmpelFarben.Pinsel(WartungsAmpel.Ueberfaellig);
            else
                GlockeSymbol.ClearValue(IconElement.ForegroundProperty);
            string text = ungelesen == 0 ? "Benachrichtigungen, keine ungelesenen"
                : ungelesen == 1 ? "Benachrichtigungen, 1 ungelesene" : $"Benachrichtigungen, {ungelesen} ungelesene";
            AutomationProperties.SetName(GlockeButton, text);
            ToolTipService.SetToolTip(GlockeButton, text);
            if (GlockeFlyout.IsOpen)
                GlockeListeAufbauen();
        }

        // Die Liste in der Glocke: ungelesene fett, Punkt in Ampelfarbe, darunter Zeit und Bereich.
        private void GlockeListeAufbauen()
        {
            GlockeListe.Children.Clear();
            GlockeListe.Spacing = 6;
            DateTime jetzt = DateTime.Now;
            AlleGelesenLink.Visibility = _benachrichtigungListe.Any(b => !b.Gelesen) ? Visibility.Visible : Visibility.Collapsed;
            GlockeLeerText.Visibility = _benachrichtigungListe.Count == 0 && GlockeHinweis.Text.Length == 0
                ? Visibility.Visible : Visibility.Collapsed;
            GlockeHinweis.Visibility = GlockeHinweis.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (Benachrichtigung b in _benachrichtigungListe)
            {
                // Rot: kritisch oder schon abgelaufen/überfällig; Gelb: bald fällig, neuer Schaden, Disposition.
                bool rot = b.Kritisch || b.Titel.Contains("abgelaufen", StringComparison.Ordinal)
                    || b.Titel.Contains("überfällig", StringComparison.Ordinal);
                WartungsAmpel ampel = rot ? WartungsAmpel.Ueberfaellig : WartungsAmpel.BaldFaellig;
                var punkt = new Ellipse
                {
                    Width = 9, Height = 9, Margin = new Thickness(0, 6, 0, 0), VerticalAlignment = VerticalAlignment.Top,
                    Fill = WartungsAmpelFarben.Pinsel(b.Gelesen ? WartungsAmpel.KeinTermin : ampel)
                };
                var titel = new TextBlock
                {
                    Text = b.Titel, TextWrapping = TextWrapping.Wrap, FontSize = 14,
                    FontWeight = b.Gelesen ? FontWeights.Normal : FontWeights.SemiBold
                };
                var detail = new TextBlock
                {
                    Text = $"{b.Alter(jetzt)} · {b.ArtText}" + (string.IsNullOrWhiteSpace(b.Text) ? "" : $" · {b.Text}"),
                    TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75
                };
                var inhalt = new Grid { ColumnSpacing = 10 };
                inhalt.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                inhalt.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var texte = new StackPanel { Spacing = 2 };
                texte.Children.Add(titel);
                texte.Children.Add(detail);
                Grid.SetColumn(texte, 1);
                inhalt.Children.Add(punkt);
                inhalt.Children.Add(texte);

                var eintrag = new Button
                {
                    Content = inhalt, Tag = b, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    // Jede Meldung mit kleinem Rahmen, damit man sie besser auseinanderhält.
                    // Ungelesene leicht hinterlegt, gelesene ohne Hintergrund.
                    Background = b.Gelesen
                        ? new SolidColorBrush(Microsoft.UI.Colors.Transparent)
                        : (Brush)Application.Current.Resources["StatusBoxBrush"],
                    BorderBrush = (Brush)Application.Current.Resources["BorderBrush"],
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 8, 10, 8)
                };
                AutomationProperties.SetName(eintrag, b.Gelesen ? b.Titel : $"Ungelesen: {b.Titel}");
                eintrag.Click += BenachrichtigungOeffnen_Click;
                GlockeListe.Children.Add(eintrag);
            }
        }

        // Eintrag anklicken: als gelesen markieren und zur passenden Ansicht.
        private async void BenachrichtigungOeffnen_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: Benachrichtigung b })
                return;
            GlockeFlyout.Hide();
            if (b.ZielAnsicht is string ziel)
                Open(ziel, b.Parameter);
            await GelesenMarkierenAsync(new[] { b.Id });
            // Die Zielansicht erledigt oft gleich die Ursache (D09 setzt die Nachrichten auf gelesen).
            // Kurz danach abgleichen, damit die Meldung aus der Liste verschwindet.
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (_benachrichtigungTimer is not null)
                await BenachrichtigungenAktualisierenAsync();
        }

        private async void AlleGelesen_Click(object sender, RoutedEventArgs e) =>
            await GelesenMarkierenAsync(_benachrichtigungListe.Where(b => !b.Gelesen).Select(b => b.Id).ToArray());

        private async Task GelesenMarkierenAsync(IReadOnlyCollection<long> ids)
        {
            if (ids.Count == 0)
                return;
            // Sofort in der Anzeige, die Datenbank folgt. Geht das Speichern schief, kommt der alte Stand im nächsten Takt.
            _benachrichtigungListe = _benachrichtigungListe
                .Select(b => ids.Contains(b.Id) ? b with { Gelesen = true } : b)
                .ToArray();
            GlockeAnzeigen();
            try
            {
                await _benachrichtigungen.AlsGelesenMarkierenAsync(ids);
            }
            catch (Exception)
            {
                GlockeHinweis.Text = "„Gelesen“ konnte nicht gespeichert werden.";
            }
        }
    }
}
