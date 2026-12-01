using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Disposio.Models;
using Disposio.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Disposio.Views
{
    // L04 bearbeitet Status und Kapazitäten eines Fahrzeugs der eigenen Abteilung (Startwert: Fahrzeug-Id aus L02).
    // Das Formular prüft, ob alles ausgefüllt und als Zahl lesbar ist, und umrandet fehlerhafte Felder rot.
    // Wertebereiche und die Abteilungsgrenze prüft danach das AbteilungFahrzeugRepository.
    public sealed partial class L04FahrzeugBearbeiten : UserControl
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        private readonly FirmenAnsichtKontext _kontext;
        private readonly AbteilungFahrzeugRepository _repository = new();
        private readonly long? _fahrzeugId;
        // Rot markierte Felder.
        private readonly HashSet<Control> _markiert = new();
        private Fahrzeug? _fahrzeug;
        private bool _speichert;

        public L04FahrzeugBearbeiten(FirmenAnsichtKontext kontext)
        {
            InitializeComponent();
            _kontext = kontext;
            _fahrzeugId = kontext.Parameter is long fahrzeugId ? fahrzeugId : null;

            foreach (string status in FahrzeugWerte.StatusImFormular)
                StatusBox.Items.Add(new ComboBoxItem { Content = status, Tag = status });

            StatusBox.SelectionChanged += (_, _) => MarkierungEntfernen(StatusBox);
            foreach (TextBox box in Zahlenfelder)
                box.TextChanged += (_, _) => MarkierungEntfernen(box);

            Loaded += async (_, _) => await LadenAsync();
        }

        private IEnumerable<TextBox> Zahlenfelder =>
            new[] { TemperaturBox, NutzlastBox, StellplaetzeBox, LaengeBox, LademeterBox, BreiteBox, HoeheBox };

        private bool Gekuehlt => _fahrzeug?.Aufbau == FahrzeugWerte.Kuehlaufbau;

        private async Task LadenAsync()
        {
            if (_kontext.IstVorschau)
            {
                FormularTitel.Text = "Fahrzeug bearbeiten";
                AktualisiertText.Text = "In der Vorschau ohne Anmeldung werden keine Fahrzeuge geladen.";
                return;
            }

            if (_fahrzeugId is not long fahrzeugId)
            {
                // L04 wird nur aus L02 mit einem Fahrzeug geöffnet. Ohne Startwert gibt es nichts zu bearbeiten.
                Ausfall("Es wurde kein Fahrzeug gewählt. Bitte öffnen Sie das Fahrzeug über „Bearbeiten“ in der Fahrzeugliste.");
                FormularTitel.Text = "Kein Fahrzeug gewählt";
                return;
            }

            try
            {
                if (await _repository.LadenAsync(fahrzeugId) is not Fahrzeug fahrzeug)
                {
                    FormularTitel.Text = "Fahrzeug nicht gefunden";
                    Ausfall("Das Fahrzeug gehört nicht (mehr) zu Ihrer Abteilung oder wurde gelöscht. Bitte gehen Sie zurück zur Fahrzeugliste.");
                    return;
                }

                _fahrzeug = fahrzeug;
                FelderFuellen(fahrzeug);
                AktualisiertText.Text = DatenStand.Zuletzt(DateTime.Now);
                SpeichernButton.IsEnabled = true;
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
            }
            catch (Exception)
            {
                FormularTitel.Text = "Fahrzeug bearbeiten";
                Ausfall("Das Fahrzeug konnte nicht geladen werden. Es werden deshalb keine Werte angezeigt. " +
                        "Bitte prüfen Sie die Verbindung und öffnen Sie es erneut.");
            }
        }

        // Die gespeicherten Werte so eintragen, wie man sie auch eintippen würde: „13,6“.
        private void FelderFuellen(Fahrzeug f)
        {
            FormularTitel.Text = $"Fahrzeug {f.Kennzeichen} bearbeiten";
            StammdatenText.Text = $"{f.Kennzeichen} · {f.Fahrzeugtyp} · {f.Aufbau} · {f.Hersteller} {f.Modell} · " +
                                  $"Abteilung {f.Abteilung ?? "–"}" + (f.Aktiv ? "" : " · inaktiv");

            // Ein Status, den das Formular nicht anbietet (z. B. „Im Einsatz“ aus der Tourenplanung), bleibt sichtbar
            // als eigener Eintrag, damit beim Speichern nichts unbemerkt überschrieben wird.
            if (!FahrzeugWerte.StatusImFormular.Contains(f.Status))
                StatusBox.Items.Insert(0, new ComboBoxItem { Content = $"{f.Status} (bitte neu wählen)", Tag = null, IsEnabled = false });
            StatusBox.SelectedItem = StatusBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, f.Status));

            TemperaturBox.IsEnabled = Gekuehlt;
            TemperaturLabel.Text = Gekuehlt ? "Solltemperatur (°C) *" : "Solltemperatur (°C) · nur bei Frische";
            TemperaturBox.Text = f.SolltemperaturC is decimal temperatur ? Zahl(temperatur) : "";
            NutzlastBox.Text = Zahl(f.NutzlastKg);
            StellplaetzeBox.Text = f.EpStellplaetze.ToString(CultureInfo.InvariantCulture);
            LaengeBox.Text = Zahl(f.NutzbareLaengeM);
            LademeterBox.Text = Zahl(f.NutzbareLademeter);
            BreiteBox.Text = Zahl(f.InnenbreiteM);
            HoeheBox.Text = Zahl(f.InnenhoeheM);
        }

        private void Abbrechen_Click(object sender, RoutedEventArgs e)
        {
            if (!_speichert)
                _kontext.Oeffnen("L02");
        }

        private async void Speichern_Click(object sender, RoutedEventArgs e)
        {
            // Ein Doppelklick während des Speicherns speichert nicht zweimal.
            if (_speichert || _fahrzeugId is not long fahrzeugId)
                return;

            if (EingabenLesen() is not AbteilungFahrzeugAenderung aenderung)
                return;

            _speichert = true;
            SpeichernButton.IsEnabled = AbbrechenButton.IsEnabled = false;
            SpeichernButton.Content = "Speichert …";
            try
            {
                string kennzeichen = await _repository.AendernAsync(fahrzeugId, aenderung, Gekuehlt);
                // Erst nach der Bestätigung aus Neon zurück zur Liste, mit Erfolgsmeldung.
                _kontext.Oeffnen("L02", $"Änderungen an Fahrzeug {kennzeichen} wurden gespeichert.");
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
            }
            catch (ArgumentException fehler)
            {
                // Diese Meldungen stammen aus unserer eigenen Prüfung im Repository.
                FehlerAnzeigen(fehler.Message);
            }
            catch (Exception)
            {
                FehlerAnzeigen("Speichern konnte nicht bestätigt werden. Ihre Eingaben bleiben erhalten. Bitte prüfen Sie die " +
                               "Verbindung und versuchen Sie es erneut.");
            }
            finally
            {
                _speichert = false;
                SpeichernButton.IsEnabled = AbbrechenButton.IsEnabled = true;
                SpeichernButton.Content = "Änderungen speichern";
            }
        }

        // Liest alle Felder. Alle fehlerhaften Felder werden auf einmal rot markiert.
        private AbteilungFahrzeugAenderung? EingabenLesen()
        {
            AlleMarkierungenEntfernen();
            var fehler = new List<(Control Feld, string Meldung)>();

            string? status = (StatusBox.SelectedItem as ComboBoxItem)?.Tag as string;
            if (status is null)
                fehler.Add((StatusBox, "Bitte einen Status auswählen."));

            decimal? solltemperatur = null;
            if (Gekuehlt)
            {
                if (KommazahlLesen(TemperaturBox.Text, negativErlaubt: true, out decimal temperatur))
                    solltemperatur = temperatur;
                else
                    fehler.Add((TemperaturBox, "Bitte die Solltemperatur in °C eingeben, zum Beispiel 4 oder -18."));
            }

            if (!GanzzahlLesen(NutzlastBox.Text, out int nutzlast))
                fehler.Add((NutzlastBox, "Bitte die Nutzlast in kg als ganze Zahl eingeben, zum Beispiel 25000."));
            if (!GanzzahlLesen(StellplaetzeBox.Text, out int stellplaetze))
                fehler.Add((StellplaetzeBox, "Bitte die Euro-Palettenstellplätze als ganze Zahl eingeben."));
            if (!KommazahlLesen(LaengeBox.Text, negativErlaubt: false, out decimal laenge))
                fehler.Add((LaengeBox, "Bitte die nutzbare Ladelänge in Metern eingeben, zum Beispiel 13,6."));
            if (!KommazahlLesen(LademeterBox.Text, negativErlaubt: false, out decimal lademeter))
                fehler.Add((LademeterBox, "Bitte die nutzbaren Lademeter eingeben, zum Beispiel 13,6."));
            if (!KommazahlLesen(BreiteBox.Text, negativErlaubt: false, out decimal breite))
                fehler.Add((BreiteBox, "Bitte die Innenbreite in Metern eingeben, zum Beispiel 2,45."));
            if (!KommazahlLesen(HoeheBox.Text, negativErlaubt: false, out decimal hoehe))
                fehler.Add((HoeheBox, "Bitte die Innenhöhe in Metern eingeben, zum Beispiel 2,6."));

            if (fehler.Count > 0)
            {
                FehlerMarkieren(fehler);
                return null;
            }

            return new AbteilungFahrzeugAenderung(status!, nutzlast, laenge, breite, hoehe, lademeter, stellplaetze, solltemperatur);
        }

        // ---- Anzeige von Fehlern ----

        private void Ausfall(string text)
        {
            AusfallText.Text = text;
            AusfallKarte.Visibility = Visibility.Visible;
            SpeichernButton.IsEnabled = false;
        }

        private void FehlerAnzeigen(string text)
        {
            FehlerAnzeige.Text = text;
            FehlerAnzeige.Visibility = Visibility.Visible;
        }

        private void FehlerMarkieren(List<(Control Feld, string Meldung)> fehler)
        {
            Brush rot = Application.Current.Resources.TryGetValue("ErrorBrush", out object? wert) && wert is Brush brush
                ? brush
                : new SolidColorBrush(Microsoft.UI.Colors.Red);
            foreach (var (feld, meldung) in fehler)
            {
                feld.BorderBrush = rot;
                feld.BorderThickness = new Thickness(2);
                ToolTipService.SetToolTip(feld, meldung);
                _markiert.Add(feld);
            }
            FehlerAnzeigen(fehler.Count == 1
                ? fehler[0].Meldung
                : $"Bitte die {fehler.Count} rot markierten Felder prüfen:\n" +
                  string.Join("\n", fehler.Select(f => "• " + f.Meldung)));
            // Nur hinscrollen, nicht fokussieren: Ein fokussiertes Feld zeigt sonst den Fokusrahmen statt Rot.
            fehler[0].Feld.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3 });
        }

        private void MarkierungEntfernen(Control feld)
        {
            if (!_markiert.Remove(feld))
                return;
            feld.ClearValue(Control.BorderBrushProperty);
            feld.ClearValue(Control.BorderThicknessProperty);
            ToolTipService.SetToolTip(feld, null);
            if (_markiert.Count == 0)
                FehlerAnzeige.Visibility = Visibility.Collapsed;
        }

        private void AlleMarkierungenEntfernen()
        {
            foreach (Control feld in _markiert.ToList())
                MarkierungEntfernen(feld);
            FehlerAnzeige.Visibility = Visibility.Collapsed;
        }

        // ---- Zahlen lesen und schreiben (wie F02) ----

        private static string Zahl(decimal wert) => wert.ToString("0.##", Deutsch);

        // Ganze Zahl: Tausenderpunkte und Leerzeichen sind erlaubt, zum Beispiel „25.000“.
        private static bool GanzzahlLesen(string text, out int wert)
        {
            string bereinigt = text.Replace(".", "").Replace(" ", "").Replace(" ", "").Trim();
            return int.TryParse(bereinigt, NumberStyles.None, CultureInfo.InvariantCulture, out wert);
        }

        // Kommazahl mit Komma oder Punkt („13,6“ oder „13.6“) und höchstens zwei Nachkommastellen.
        private static bool KommazahlLesen(string text, bool negativErlaubt, out decimal wert)
        {
            string bereinigt = text.Trim().Replace(',', '.');
            NumberStyles stil = NumberStyles.AllowDecimalPoint | (negativErlaubt ? NumberStyles.AllowLeadingSign : NumberStyles.None);
            return decimal.TryParse(bereinigt, stil, CultureInfo.InvariantCulture, out wert) && decimal.Round(wert, 2) == wert;
        }
    }
}
