using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Disposio.Models;
using Disposio.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Disposio.Views
{
    // F08 lädt die Schäden einmal (SchadenRepository, Rolle Fuhrparkmanager) und filtert danach ohne neue Abfrage.
    // Kennzahlen beziehen sich immer auf die offenen Schäden. Nicht fahrbereite Fahrzeuge stehen oben.
    // Datenstand (#218) und Ausfälle (#219) wie in den Ansichten des Abteilungsleiters.
    // #188: „Status ändern“ öffnet einen ContentDialog (Status + optionale Notiz) und speichert mit Protokolleintrag.
    // #189: Aus F01 kommt ein Kennzeichen als Startwert; es steht dann schon im Suchfeld.
    public sealed partial class F08Schaeden : UserControl
    {
        private const string AlleOffenen = "Alle offenen";
        private const string NichtFahrbereit = "Nur nicht fahrbereit";
        private const string Alle = "Alle (inkl. erledigte)";

        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        private readonly FirmenAnsichtKontext _kontext;
        private readonly SchadenRepository _repository = new();
        private SchadenListe? _liste;
        private CancellationTokenSource? _laden;
        private DateTime? _stand;
        private bool _filterIgnorieren;
        private bool _arbeitet;

        public F08Schaeden(FirmenAnsichtKontext kontext)
        {
            InitializeComponent();
            _kontext = kontext;
            StatusFilterFuellen();
            if (kontext.Parameter is string kennzeichen)
                SuchBox.Text = kennzeichen;

            Loaded += async (_, _) => await LadenAsync();
            Unloaded += (_, _) => _laden?.Cancel();
        }

        private async void Aktualisieren_Click(object sender, RoutedEventArgs e) => await LadenAsync();

        private async void Erledigte_Changed(object sender, RoutedEventArgs e)
        {
            if (IsLoaded)
                await LadenAsync();
        }

        private void Suche_TextChanged(object sender, TextChangedEventArgs e) => Anzeigen();

        private void StatusFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_filterIgnorieren)
                Anzeigen();
        }

        // ---- Laden ----

        private async Task LadenAsync()
        {
            if (_kontext.IstVorschau)
            {
                AktualisiertText.Text = "Vorschau ohne Anmeldung";
                Status("In der Vorschau ohne Anmeldung werden keine Schäden geladen.");
                return;
            }

            _laden?.Cancel();
            var abbruch = new CancellationTokenSource();
            _laden = abbruch;
            LadeAnzeige.IsActive = true;
            LadeAnzeige.Visibility = Visibility.Visible;
            try
            {
                SchadenListe liste = await _repository.LadenAsync(ErledigteBox.IsChecked == true, abbruch.Token);
                if (abbruch.IsCancellationRequested)
                    return;
                _liste = liste;
                _stand = DateTime.Now;
                AusfallKarte.Visibility = Visibility.Collapsed;
                InhaltBereich.Visibility = Visibility.Visible;
                InhaltBereich.Opacity = 1;
                AktualisiertText.Text = DatenStand.Zuletzt(_stand.Value);
                StatusFilterFuellen();
                Anzeigen();
            }
            catch (OperationCanceledException) when (abbruch.IsCancellationRequested)
            {
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
            }
            catch (SchadenMigrationFehltException fehler)
            {
                AusfallText.Text = fehler.Message;
                AusfallKarte.Visibility = Visibility.Visible;
                InhaltBereich.Visibility = Visibility.Collapsed;
            }
            catch (Exception)
            {
                // Keine technischen Details. Eine schon geladene Liste bleibt sichtbar, aber blass und als veraltet markiert.
                AusfallText.Text = _stand is DateTime stand
                    ? $"Die Schäden konnten nicht aktualisiert werden. Die Liste ist veraltet: Stand {DatenStand.Zeitpunkt(stand)} " +
                      $"({DatenStand.Alter(stand)}). Bitte prüfen Sie die Verbindung und wählen Sie „Aktualisieren“."
                    : "Die Schäden konnten nicht geladen werden. Es wird deshalb keine Liste angezeigt. " +
                      "Bitte prüfen Sie die Verbindung und wählen Sie „Aktualisieren“.";
                AusfallKarte.Visibility = Visibility.Visible;
                InhaltBereich.Opacity = 0.5;
                if (_stand is DateTime alt)
                    AktualisiertText.Text = $"{DatenStand.Zuletzt(alt)} · veraltet";
            }
            finally
            {
                if (ReferenceEquals(_laden, abbruch))
                {
                    _laden = null;
                    LadeAnzeige.IsActive = false;
                    LadeAnzeige.Visibility = Visibility.Collapsed;
                }
                abbruch.Dispose();
            }
        }

        // Feste Einträge plus alle vorkommenden Status. Die bisherige Wahl bleibt erhalten.
        private void StatusFilterFuellen()
        {
            string? bisher = (StatusFilter.SelectedItem as ComboBoxItem)?.Tag as string;
            _filterIgnorieren = true;
            StatusFilter.Items.Clear();
            var eintraege = new List<string> { AlleOffenen, NichtFahrbereit };
            if (_liste?.MitErledigten == true)
                eintraege.Add(Alle);
            if (_liste is not null)
                eintraege.AddRange(_liste.Schaeden.Select(s => s.Status).Where(s => s.Length > 0).Distinct()
                    .OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase));
            foreach (string eintrag in eintraege.Distinct())
            {
                var item = new ComboBoxItem { Content = eintrag, Tag = eintrag };
                StatusFilter.Items.Add(item);
                if (eintrag == bisher)
                    StatusFilter.SelectedItem = item;
            }
            if (StatusFilter.SelectedItem is null)
                StatusFilter.SelectedIndex = 0;
            _filterIgnorieren = false;
        }

        // ---- Anzeigen ----

        private void Anzeigen()
        {
            if (_liste is not SchadenListe liste)
                return;

            DateOnly heute = DateOnly.FromDateTime(DateTime.Today);
            var offen = liste.Schaeden.Where(s => s.IstOffen).ToList();
            int nichtFahrbereit = offen.Count(s => s.Zerlegen().Fahrbereit == false);
            int fahrzeuge = offen.Select(s => s.FahrzeugId).Distinct().Count();
            OffenWert.Text = offen.Count.ToString(Deutsch);
            OffenText.Text = offen.Count == 1 ? "Offener Schaden / Mangel" : "Offene Schäden / Mängel";
            NichtFahrbereitWert.Text = nichtFahrbereit.ToString(Deutsch);
            FahrzeugeWert.Text = fahrzeuge.ToString(Deutsch);
            FahrzeugeText.Text = fahrzeuge == 1 ? "Betroffenes Fahrzeug" : "Betroffene Fahrzeuge";
            AeltesterWert.Text = offen.Count == 0 ? "–" : Tage(offen.Max(s => s.TageOffen(heute)));

            string suche = SuchBox.Text.Trim();
            string filter = (StatusFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? AlleOffenen;
            var treffer = liste.Schaeden
                .Where(s => filter switch
                {
                    AlleOffenen => s.IstOffen,
                    NichtFahrbereit => s.IstOffen && s.Zerlegen().Fahrbereit == false,
                    Alle => true,
                    _ => s.Status == filter
                })
                .Where(s => suche.Length == 0 ||
                            s.Kennzeichen.Contains(suche, StringComparison.CurrentCultureIgnoreCase) ||
                            (s.Fahrer ?? "").Contains(suche, StringComparison.CurrentCultureIgnoreCase) ||
                            s.Schadensart.Contains(suche, StringComparison.CurrentCultureIgnoreCase) ||
                            s.BeschreibungRoh.Contains(suche, StringComparison.CurrentCultureIgnoreCase))
                // Nicht fahrbereit zuerst, dann offene vor erledigten, dann die neuesten.
                .OrderBy(s => s.IstOffen && s.Zerlegen().Fahrbereit == false ? 0 : 1)
                .ThenBy(s => s.IstOffen ? 0 : 1)
                .ThenByDescending(s => s.Datum)
                .ThenByDescending(s => s.Id)
                .ToList();

            MeldungsListe.ItemsSource = treffer.Select(s => new SchadenZeile(s, heute)).ToList();
            ListeTitel.Text = filter == AlleOffenen && suche.Length == 0
                ? "Offene Schäden und Mängel"
                : $"Schäden und Mängel · {treffer.Count} Treffer";
            LeerText.Text = offen.Count == 0 && filter is AlleOffenen or NichtFahrbereit
                ? "Keine offenen Schäden oder Mängel. Neue Meldungen kommen aus der Fahrer-App."
                : "Keine Meldung passt zu Suche und Status.";
            LeerText.Visibility = treffer.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            // #219: nicht still abschneiden.
            GekuerztText.Text = $"Es werden nur die neuesten {SchadenRepository.MaximaleAnzahl} Meldungen angezeigt. " +
                                "Bitte die Suche eingrenzen.";
            GekuerztText.Visibility = liste.Gekuerzt ? Visibility.Visible : Visibility.Collapsed;
            Status(treffer.Count == 0 ? "" : $"{treffer.Count} Meldungen angezeigt");
        }

        private static string Tage(int tage) => tage switch
        {
            0 => "heute",
            1 => "1 Tag",
            _ => $"{tage} Tage"
        };

        // ---- #188: Status ändern ----

        private async void StatusAendern_Click(object sender, RoutedEventArgs e)
        {
            if (_arbeitet || sender is not FrameworkElement { Tag: long id } ||
                _liste?.Schaeden.FirstOrDefault(s => s.Id == id) is not Schaden schaden)
                return;

            // Dialoginhalt: aktueller Stand, Status (Pflicht) und Notiz (optional, mit der bisherigen vorbelegt).
            var statusBox = new ComboBox
            {
                Header = "Neuer Status *",
                PlaceholderText = "Bitte wählen",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinWidth = 320
            };
            foreach (string status in SchadenWerte.Status)
                statusBox.Items.Add(new ComboBoxItem { Content = status, Tag = status });
            statusBox.SelectedItem = statusBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, schaden.Status));

            var notizBox = new TextBox
            {
                Header = "Notiz (optional)",
                Text = schaden.Notiz ?? "",
                PlaceholderText = "z. B. Werkstatttermin am 05.12. vereinbart",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MaxLength = SchadenWerte.NotizMaxLaenge,
                Height = 100
            };
            var fehlerText = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            if (Application.Current.Resources.TryGetValue("ErrorBrush", out object? rot) && rot is Microsoft.UI.Xaml.Media.Brush pinsel)
                fehlerText.Foreground = pinsel;

            var (bauteil, _, _, _) = schaden.Zerlegen();
            var inhalt = new StackPanel { Spacing = 14 };
            inhalt.Children.Add(new TextBlock
            {
                Text = $"{schaden.Kennzeichen} · {schaden.Schadensart}{(bauteil is null ? "" : " · " + bauteil)}\n" +
                       $"Bisheriger Status: {(schaden.Status.Length > 0 ? schaden.Status : "ohne Status")}",
                TextWrapping = TextWrapping.Wrap
            });
            inhalt.Children.Add(statusBox);
            inhalt.Children.Add(notizBox);
            inhalt.Children.Add(fehlerText);

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Status ändern",
                Content = inhalt,
                PrimaryButtonText = "Status speichern",
                CloseButtonText = "Abbrechen",
                DefaultButton = ContentDialogButton.Primary
            };

            // Speichern im Dialog: Bei einem Fehler bleibt er offen und zeigt die Meldung (Eingaben gehen nicht verloren).
            dialog.PrimaryButtonClick += async (_, args) =>
            {
                var aufschub = args.GetDeferral();
                try
                {
                    if ((statusBox.SelectedItem as ComboBoxItem)?.Tag is not string neu)
                    {
                        fehlerText.Text = "Bitte einen Status auswählen.";
                        fehlerText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }
                    if (neu == schaden.Status && notizBox.Text.Trim() == (schaden.Notiz ?? "").Trim())
                    {
                        fehlerText.Text = "Es wurde nichts geändert.";
                        fehlerText.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }

                    _arbeitet = true;
                    dialog.IsPrimaryButtonEnabled = false;
                    await _repository.StatusAendernAsync(schaden.Id, schaden.Status, neu, notizBox.Text);
                    Status($"Status von {schaden.Kennzeichen} · {schaden.Schadensart} auf „{neu}“ geändert.");
                }
                catch (UnauthorizedAccessException)
                {
                    _kontext.ZugriffBeenden();
                }
                catch (ArgumentException fehler)
                {
                    fehlerText.Text = fehler.Message;
                    fehlerText.Visibility = Visibility.Visible;
                    args.Cancel = true;
                }
                catch (Exception)
                {
                    fehlerText.Text = "Der Status konnte nicht gespeichert werden. Bitte prüfen Sie die Verbindung und versuchen Sie es erneut.";
                    fehlerText.Visibility = Visibility.Visible;
                    args.Cancel = true;
                }
                finally
                {
                    _arbeitet = false;
                    dialog.IsPrimaryButtonEnabled = true;
                    aufschub.Complete();
                }
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                // Meldung merken: LadenAsync überschreibt den Status nicht, wenn Anzeigen ihn neu setzt.
                string erfolg = StatusText.Text;
                await LadenAsync();
                Status(erfolg);
            }
        }

        // ---- Foto herunterladen (neuestes Dokument zur Meldung) ----

        private async void Foto_Click(object sender, RoutedEventArgs e)
        {
            if (_arbeitet || sender is not FrameworkElement { Tag: long id } ||
                _liste?.Schaeden.FirstOrDefault(s => s.Id == id) is not { FotoAdresse: string adresse } s)
                return;

            _arbeitet = true;
            Status("Foto wird geladen …");
            try
            {
                // Erst laden, dann fragen, wo gespeichert werden soll: Bei einem Fehler entsteht keine leere Datei.
                byte[] inhalt = await CloudinarySpeicher.DateiLadenAsync(adresse);
                string name = s.FotoName ?? $"Schaden {s.Kennzeichen} {s.Datum.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
                string endung = Path.GetExtension(name).ToLowerInvariant();
                if (endung.Length == 0)
                    endung = s.FotoMimeTyp switch { "application/pdf" => ".pdf", "image/png" => ".png", _ => ".jpg" };

                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.Downloads,
                    SuggestedFileName = Path.GetFileNameWithoutExtension(name)
                };
                picker.FileTypeChoices.Add(endung == ".pdf" ? "PDF-Dokument" : "Bild", new List<string> { endung });
                IntPtr fenster = Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, fenster);

                Windows.Storage.StorageFile? ziel = await picker.PickSaveFileAsync();
                if (ziel is null)
                {
                    Status("");
                    return;
                }
                await Windows.Storage.FileIO.WriteBytesAsync(ziel, inhalt);
                Status($"„{ziel.Name}“ wurde gespeichert.");
            }
            catch (DokumentAbrufException fehler)
            {
                Status(fehler.Message);
            }
            catch (Exception)
            {
                Status("Das Foto konnte nicht gespeichert werden.");
            }
            finally
            {
                _arbeitet = false;
            }
        }

        private void Status(string text)
        {
            StatusText.Text = text;
            StatusText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    // Eine Zeile der Schadenliste, schon als Text.
    public sealed class SchadenZeile
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        public SchadenZeile(Schaden s, DateOnly heute)
        {
            var (bauteil, fahrbereit, ort, text) = s.Zerlegen();
            int tage = s.TageOffen(heute);

            Id = s.Id;
            Datum = s.Datum.ToString("dd.MM.yyyy", Deutsch);
            Alter = !s.IstOffen
                ? (s.BehobenAm is DateTime behoben ? $"behoben {behoben.ToString("dd.MM.yyyy", Deutsch)}" : "erledigt")
                : tage switch { 0 => "heute", 1 => "seit 1 Tag", _ => $"seit {tage} Tagen" };
            Kennzeichen = s.Kennzeichen;
            FahrzeugInfo = string.Join(" · ", new[]
            {
                s.FahrzeugAktiv ? (s.FahrzeugStatus.Length > 0 ? s.FahrzeugStatus : "Status unbekannt") : "inaktiv",
                s.Abteilung is null ? null : $"Abteilung {s.Abteilung}"
            }.Where(t => t is not null));
            Titel = string.Join(" · ", new[] { s.Schadensart.Length > 0 ? s.Schadensart : "Schaden", bauteil }.Where(t => !string.IsNullOrEmpty(t)));
            // Fehlt die Beschreibung, steht das ausdrücklich da (#219).
            Text = text.Length > 0 ? text : "(ohne Beschreibung)";
            TextSichtbar = Visibility.Visible;
            Herkunft = string.Join(" · ", new[]
            {
                s.Fahrer is null ? "Fahrer unbekannt" : $"Fahrer: {s.Fahrer}",
                ort is null ? null : $"Ort: {ort}"
            }.Where(t => t is not null));
            Fahrbereit = fahrbereit switch { true => "ja", null => "unbekannt", _ => "" };
            FahrbereitNormalSichtbar = fahrbereit == false ? Visibility.Collapsed : Visibility.Visible;
            NichtFahrbereitSichtbar = fahrbereit == false ? Visibility.Visible : Visibility.Collapsed;
            Status = s.Status.Length > 0 ? s.Status : "ohne Status";
            Zustaendig = s.Zustaendig is null ? "noch niemand zuständig" : $"Zuständig: {s.Zustaendig}";
            StatusAendernBeschreibung = $"Status von {s.Kennzeichen} · {s.Schadensart} ändern";
            FotoText = s.Fotos <= 1 ? "Foto" : $"Foto (1 von {s.Fotos})";
            FotoSichtbar = s.FotoAdresse is null ? Visibility.Collapsed : Visibility.Visible;
            OhneFotoSichtbar = s.FotoAdresse is null ? Visibility.Visible : Visibility.Collapsed;
            Deckkraft = s.IstOffen ? 1 : 0.6;
        }

        public long Id { get; }
        public string Datum { get; }
        public string Alter { get; }
        public string Kennzeichen { get; }
        public string FahrzeugInfo { get; }
        public string Titel { get; }
        public string Text { get; }
        public Visibility TextSichtbar { get; }
        public string Herkunft { get; }
        public string Fahrbereit { get; }
        public Visibility FahrbereitNormalSichtbar { get; }
        public Visibility NichtFahrbereitSichtbar { get; }
        public string Status { get; }
        public string Zustaendig { get; }
        public string StatusAendernBeschreibung { get; }
        public string FotoText { get; }
        public Visibility FotoSichtbar { get; }
        public Visibility OhneFotoSichtbar { get; }
        public double Deckkraft { get; }
    }
}
