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
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace Disposio.Views
{
    // F07 „Fahrzeugdokumente“ (#191). Startwert: Fahrzeug-Id aus F01. Die Rechteprüfung (Fuhrparkmanager, nur eigene
    // Firma) steckt im FahrzeugdokumentRepository. Das Formular prüft Pflichtfelder und umrandet Fehler rot;
    // Grenzen und Dateityp prüft das Repository noch einmal. Entfernen fragt vorher per ContentDialog nach.
    // #193: Abgelaufene (rot) und bald ablaufende Dokumente (orange, BaldAblaufendTage) werden in der Liste markiert,
    // darüber fasst eine Hinweiskarte zusammen, wie viele betroffen sind.
    // #195: „Verlängern …“ je Dokument mit Ablaufdatum öffnet DokumentVerlaengernDialog (neues Datum, optional neuer Nachweis).
    public sealed partial class F07Fahrzeugdokumente : UserControl
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        private readonly FirmenAnsichtKontext _kontext;
        private readonly FahrzeugdokumentRepository _repository = new();
        private readonly long? _startFahrzeug;
        // Rot markierte Felder.
        private readonly HashSet<Control> _markiert = new();
        private IReadOnlyList<Fahrzeugdokument> _dokumente = Array.Empty<Fahrzeugdokument>();
        private CancellationTokenSource? _laden;
        private bool _fahrzeugeGeladen;
        private bool _auswahlIgnorieren;
        private bool _arbeitet;
        private DateTime? _stand;

        // Formularzustand: null = neues Dokument, sonst das Dokument, das bearbeitet wird.
        private Fahrzeugdokument? _bearbeitet;
        private FahrzeugdokumentDatei? _neueDatei;
        private bool _dateiEntfernen;

        public F07Fahrzeugdokumente(FirmenAnsichtKontext kontext)
        {
            InitializeComponent();
            _kontext = kontext;
            _startFahrzeug = kontext.Parameter as long?;

            ArtenFuellen(null);
            ArtBox.SelectionChanged += (_, _) => MarkierungEntfernen(ArtBox);
            NummerBox.TextChanged += (_, _) => MarkierungEntfernen(NummerBox);
            BemerkungBox.TextChanged += (_, _) => MarkierungEntfernen(BemerkungBox);
            AblaufPicker.DateChanged += (_, _) => MarkierungEntfernen(AblaufPicker);

            Loaded += async (_, _) => await LadenAsync();
            Unloaded += (_, _) => _laden?.Cancel();
        }

        private long? GewaehltesFahrzeug => (FahrzeugBox.SelectedItem as ComboBoxItem)?.Tag as long?;

        private string GewaehltesKennzeichen =>
            (FahrzeugBox.SelectedItem as ComboBoxItem)?.Content as string ?? "dem Fahrzeug";

        private async void Fahrzeug_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_auswahlIgnorieren || !IsLoaded)
                return;
            FormularLeeren();
            await LadenAsync();
        }

        private async void NeuLaden_Click(object sender, RoutedEventArgs e) => await LadenAsync();

        private void Zurueck_Click(object sender, RoutedEventArgs e)
        {
            if (!_arbeitet)
                _kontext.Oeffnen("F01");
        }

        // ---- Laden ----

        private async Task LadenAsync()
        {
            if (_kontext.IstVorschau)
            {
                AktualisiertText.Text = "Vorschau ohne Anmeldung";
                Status("In der Vorschau ohne Anmeldung werden keine Fahrzeugdokumente geladen.");
                NeuLadenButton.IsEnabled = SpeichernButton.IsEnabled = false;
                return;
            }

            _laden?.Cancel();
            var abbruch = new CancellationTokenSource();
            _laden = abbruch;
            LadeAnzeige.IsActive = true;
            LadeAnzeige.Visibility = Visibility.Visible;
            try
            {
                if (!_fahrzeugeGeladen)
                {
                    IReadOnlyList<DokumentFahrzeug> fahrzeuge = await _repository.FahrzeugeLadenAsync(abbruch.Token);
                    if (abbruch.IsCancellationRequested)
                        return;
                    _auswahlIgnorieren = true;
                    foreach (DokumentFahrzeug f in fahrzeuge)
                    {
                        var eintrag = new ComboBoxItem { Content = f.Anzeige, Tag = f.Id };
                        FahrzeugBox.Items.Add(eintrag);
                        if (f.Id == _startFahrzeug)
                            FahrzeugBox.SelectedItem = eintrag;
                    }
                    // Ohne Startwert: das erste Fahrzeug.
                    if (FahrzeugBox.SelectedItem is null && FahrzeugBox.Items.Count > 0)
                        FahrzeugBox.SelectedIndex = 0;
                    _auswahlIgnorieren = false;
                    _fahrzeugeGeladen = true;
                }

                if (GewaehltesFahrzeug is not long fahrzeugId)
                {
                    ListeTitel.Text = "Dokumente";
                    DokumentListe.ItemsSource = null;
                    LeerText.Text = "Ihr Unternehmen hat noch keine Fahrzeuge. Legen Sie zuerst in der Fuhrparkübersicht ein Fahrzeug an.";
                    LeerText.Visibility = Visibility.Visible;
                    FormularKarte.Visibility = Visibility.Collapsed;
                    AktualisiertText.Text = "";
                    return;
                }

                IReadOnlyList<Fahrzeugdokument> dokumente = await _repository.LadenAsync(fahrzeugId, abbruch.Token);
                if (abbruch.IsCancellationRequested)
                    return;
                _dokumente = dokumente;
                _stand = DateTime.Now;
                Ausfall(null);
                Anzeigen();
                AktualisiertText.Text = DatenStand.Zuletzt(_stand.Value);
            }
            catch (OperationCanceledException) when (abbruch.IsCancellationRequested)
            {
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
            }
            catch (FahrzeugdokumentTabelleFehltException fehler)
            {
                Ausfall(fehler.Message, "Einrichtung fehlt");
                FormularKarte.Visibility = Visibility.Collapsed;
            }
            catch (Exception)
            {
                Ausfall(_stand is DateTime stand
                    ? $"Die Dokumente konnten nicht aktualisiert werden. Die Liste ist veraltet: Stand {DatenStand.Zeitpunkt(stand)} " +
                      $"({DatenStand.Alter(stand)}). Bitte prüfen Sie die Verbindung und laden Sie erneut."
                    : "Die Dokumente konnten nicht geladen werden. Es wird deshalb keine Liste angezeigt. " +
                      "Bitte prüfen Sie die Verbindung und laden Sie erneut.");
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

        private void Anzeigen()
        {
            DateOnly heute = DateOnly.FromDateTime(DateTime.Today);
            int abgelaufen = _dokumente.Count(d => d.Frist(heute) == DokumentFrist.Abgelaufen);
            int bald = _dokumente.Count(d => d.Frist(heute) == DokumentFrist.LaeuftBaldAb);
            ListeTitel.Text = $"Dokumente von {GewaehltesKennzeichen}";
            DokumentListe.ItemsSource = _dokumente.Select(d => new FahrzeugdokumentZeile(d, heute)).ToList();
            LeerText.Text = "Für dieses Fahrzeug sind noch keine Dokumente erfasst. Erfassen Sie das erste Dokument unten.";
            LeerText.Visibility = _dokumente.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            FormularKarte.Visibility = Visibility.Visible;
            FristenAnzeigen(abgelaufen, bald);

            if (_dokumente.Count == 0)
            {
                Status("");
                return;
            }
            var teile = new List<string> { _dokumente.Count == 1 ? "1 Dokument" : $"{_dokumente.Count} Dokumente" };
            if (abgelaufen > 0)
                teile.Add($"{abgelaufen} abgelaufen");
            if (bald > 0)
                teile.Add(bald == 1 ? "1 läuft bald ab" : $"{bald} laufen bald ab");
            Status(string.Join(" · ", teile));
        }

        // #193: Hinweiskarte über der Liste, solange Dokumente abgelaufen sind oder bald ablaufen.
        // Rot, sobald eines abgelaufen ist, sonst orange (gleiche Ampelfarben wie Wartung und Schäden).
        private void FristenAnzeigen(int abgelaufen, int bald)
        {
            if (abgelaufen == 0 && bald == 0)
            {
                FristKarte.Visibility = Visibility.Collapsed;
                return;
            }
            WartungsAmpel ampel = abgelaufen > 0 ? WartungsAmpel.Ueberfaellig : WartungsAmpel.BaldFaellig;
            FristKarte.BorderBrush = WartungsAmpelFarben.Pinsel(ampel);
            FristPunkt.Fill = WartungsAmpelFarben.Pinsel(ampel);

            var teile = new List<string>();
            if (abgelaufen > 0)
                teile.Add(abgelaufen == 1 ? "1 Dokument ist abgelaufen" : $"{abgelaufen} Dokumente sind abgelaufen");
            if (bald > 0)
                teile.Add(bald == 1
                    ? $"1 Dokument läuft in den nächsten {FahrzeugdokumentWerte.BaldAblaufendTage} Tagen ab"
                    : $"{bald} Dokumente laufen in den nächsten {FahrzeugdokumentWerte.BaldAblaufendTage} Tagen ab");
            FristTitel.Text = string.Join(" · ", teile);
            FristText.Text = "Die betroffenen Dokumente sind in der Liste markiert. Nach der Verlängerung über „Bearbeiten“ " +
                             "das neue Ablaufdatum eintragen.";
            FristKarte.Visibility = Visibility.Visible;
        }

        // ---- Liste: Bearbeiten, Entfernen, Herunterladen ----

        private Fahrzeugdokument? Dokument(object sender) =>
            sender is FrameworkElement { Tag: long id } ? _dokumente.FirstOrDefault(d => d.Id == id) : null;

        private void Bearbeiten_Click(object sender, RoutedEventArgs e)
        {
            if (_arbeitet || Dokument(sender) is not Fahrzeugdokument d)
                return;
            FormularLeeren();
            _bearbeitet = d;
            FormularTitel.Text = $"Dokument bearbeiten · {d.Art}";
            ArtenFuellen(d.Art);
            NummerBox.Text = d.Nummer;
            BemerkungBox.Text = d.Bemerkung ?? "";
            UnbefristetBox.IsChecked = d.Ablaufdatum is null;
            AblaufPicker.Date = d.Ablaufdatum is DateOnly datum ? new DateTimeOffset(datum.ToDateTime(TimeOnly.MinValue)) : null;
            DateiAnzeigen();
            SpeichernButton.Content = "Änderungen speichern";
            FormularKarte.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.1 });
        }

        // #195: Dialog für die Verlängerung. Danach neu laden, damit Markierung und Hinweiskarte stimmen.
        private async void Verlaengern_Click(object sender, RoutedEventArgs e)
        {
            if (_arbeitet || Dokument(sender) is not Fahrzeugdokument d || d.Ablaufdatum is null)
                return;
            _arbeitet = true;
            try
            {
                DateOnly? neu = await DokumentVerlaengernDialog.ZeigenAsync(XamlRoot, d, GewaehltesKennzeichen, _repository);
                if (neu is not DateOnly datum)
                    return;
                // Ein offenes Formular zu diesem Dokument hätte noch das alte Datum: verwerfen.
                if (_bearbeitet?.Id == d.Id)
                    FormularLeeren();
                await LadenAsync();
                Status($"„{d.Nummer}“ wurde verlängert, gültig bis {datum.ToString("dd.MM.yyyy", Deutsch)}.");
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
            }
            finally
            {
                _arbeitet = false;
            }
        }

        private async void Entfernen_Click(object sender, RoutedEventArgs e)
        {
            if (_arbeitet || Dokument(sender) is not Fahrzeugdokument d)
                return;
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Dokument entfernen?",
                Content = $"„{d.Nummer}“ ({d.Art}) wird von {GewaehltesKennzeichen} entfernt" +
                          (d.HatDatei ? " und die Datei gelöscht." : "."),
                PrimaryButtonText = "Entfernen",
                CloseButtonText = "Abbrechen",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            _arbeitet = true;
            Status("Wird entfernt …");
            try
            {
                await _repository.EntfernenAsync(d.Id);
                if (_bearbeitet?.Id == d.Id)
                    FormularLeeren();
                await LadenAsync();
                Status($"„{d.Nummer}“ wurde entfernt.");
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
            }
            catch (ArgumentException fehler)
            {
                Ausfall(fehler.Message, "Nicht entfernt");
            }
            catch (Exception)
            {
                Ausfall("Das Dokument konnte nicht entfernt werden. Bitte prüfen Sie die Verbindung und versuchen Sie es erneut.",
                    "Nicht entfernt");
            }
            finally
            {
                _arbeitet = false;
            }
        }

        // Erst laden, dann fragen, wo gespeichert werden soll: Bei einem Fehler entsteht keine leere Datei.
        private async void Herunterladen_Click(object sender, RoutedEventArgs e)
        {
            if (_arbeitet || Dokument(sender) is not { Adresse: string adresse } d)
                return;
            _arbeitet = true;
            Status($"„{d.Dateiname}“ wird geladen …");
            try
            {
                byte[] inhalt = await CloudinarySpeicher.DateiLadenAsync(adresse);
                string name = d.Dateiname ?? d.Nummer;
                string endung = Path.GetExtension(name).ToLowerInvariant();
                if (endung.Length == 0)
                    endung = d.MimeTyp switch { "application/pdf" => ".pdf", "image/png" => ".png", _ => ".jpg" };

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
                Ausfall(fehler.Message, "Datei nicht geladen");
            }
            catch (Exception)
            {
                Ausfall("Die Datei konnte nicht gespeichert werden.", "Datei nicht gespeichert");
            }
            finally
            {
                _arbeitet = false;
            }
        }

        // ---- Formular ----

        private void Unbefristet_Changed(object sender, RoutedEventArgs e)
        {
            bool unbefristet = UnbefristetBox.IsChecked == true;
            AblaufPicker.IsEnabled = !unbefristet;
            AblaufLabel.Text = unbefristet ? "Gültig bis (Ablaufdatum)" : "Gültig bis (Ablaufdatum) *";
            if (unbefristet)
            {
                AblaufPicker.Date = null;
                MarkierungEntfernen(AblaufPicker);
            }
        }

        private async void DateiWaehlen_Click(object sender, RoutedEventArgs e)
        {
            Windows.Storage.StorageFile? datei;
            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                foreach (string endung in new[] { ".pdf", ".jpg", ".jpeg", ".png" })
                    picker.FileTypeFilter.Add(endung);
                IntPtr fenster = Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, fenster);
                datei = await picker.PickSingleFileAsync();
            }
            catch (Exception)
            {
                FehlerAnzeigen("Die Dateiauswahl konnte nicht geöffnet werden.");
                return;
            }
            if (datei is null)
                return;

            try
            {
                var info = await datei.GetBasicPropertiesAsync();
                if (info.Size > (ulong)FahrzeugdokumentWerte.MaxBytes)
                    throw new ArgumentException("Die Datei ist größer als 10 MB.");
                var gewaehlt = new FahrzeugdokumentDatei(datei.Name, await File.ReadAllBytesAsync(datei.Path));
                FahrzeugdokumentRepository.DateiPruefen(gewaehlt);
                _neueDatei = gewaehlt;
                _dateiEntfernen = false;
                FehlerAnzeige.Visibility = Visibility.Collapsed;
            }
            catch (ArgumentException fehler)
            {
                FehlerAnzeigen($"{datei.Name}: {fehler.Message}");
            }
            catch (Exception)
            {
                FehlerAnzeigen($"{datei.Name} konnte nicht gelesen werden.");
            }
            DateiAnzeigen();
        }

        // Entfernt die gewählte neue Datei bzw. markiert die gespeicherte Datei zum Entfernen beim Speichern.
        private void DateiEntfernen_Click(object sender, RoutedEventArgs e)
        {
            if (_neueDatei is not null)
                _neueDatei = null;
            else if (_bearbeitet?.HatDatei == true)
                _dateiEntfernen = true;
            DateiAnzeigen();
        }

        private void DateiAnzeigen()
        {
            if (_neueDatei is { } neu)
            {
                DateiText.Text = _bearbeitet?.HatDatei == true
                    ? $"{neu.Name} ({Groesse(neu.Inhalt.LongLength)}) ersetzt beim Speichern „{_bearbeitet.Dateiname}“."
                    : $"{neu.Name} ({Groesse(neu.Inhalt.LongLength)}) wird beim Speichern hochgeladen.";
                DateiEntfernenButton.Visibility = Visibility.Visible;
                DateiWaehlenButton.Content = "Andere Datei wählen …";
            }
            else if (_bearbeitet?.HatDatei == true && !_dateiEntfernen)
            {
                DateiText.Text = $"Gespeichert: {_bearbeitet.Dateiname}" +
                                 (_bearbeitet.Groesse is long g ? $" ({Groesse(g)})" : "");
                DateiEntfernenButton.Visibility = Visibility.Visible;
                DateiWaehlenButton.Content = "Datei ersetzen …";
            }
            else
            {
                DateiText.Text = _dateiEntfernen
                    ? $"„{_bearbeitet?.Dateiname}“ wird beim Speichern entfernt. Das Dokument bleibt ohne Datei erhalten."
                    : "Keine Datei gewählt – das Dokument kann auch ohne Datei erfasst werden.";
                DateiEntfernenButton.Visibility = Visibility.Collapsed;
                DateiWaehlenButton.Content = "Datei wählen …";
            }
        }

        private void Zuruecksetzen_Click(object sender, RoutedEventArgs e)
        {
            if (!_arbeitet)
                FormularLeeren();
        }

        private void FormularLeeren()
        {
            AlleMarkierungenEntfernen();
            _bearbeitet = null;
            _neueDatei = null;
            _dateiEntfernen = false;
            FormularTitel.Text = "Dokument erfassen";
            ArtenFuellen(null);
            NummerBox.Text = "";
            BemerkungBox.Text = "";
            UnbefristetBox.IsChecked = false;
            AblaufPicker.Date = null;
            SpeichernButton.Content = "Dokument speichern";
            DateiAnzeigen();
        }

        // Füllt die Dokumentarten. Eine unbekannte Art eines vorhandenen Dokuments bleibt wählbar.
        private void ArtenFuellen(string? auswahl)
        {
            ArtBox.Items.Clear();
            var arten = FahrzeugdokumentWerte.Arten.ToList();
            if (auswahl is not null && !arten.Contains(auswahl))
                arten.Insert(0, auswahl);
            foreach (string art in arten)
            {
                var eintrag = new ComboBoxItem { Content = art, Tag = art };
                ArtBox.Items.Add(eintrag);
                if (art == auswahl)
                    ArtBox.SelectedItem = eintrag;
            }
        }

        private async void Speichern_Click(object sender, RoutedEventArgs e)
        {
            // Ein Doppelklick während des Speicherns speichert nicht zweimal.
            if (_arbeitet || GewaehltesFahrzeug is not long fahrzeugId)
                return;
            if (EingabenLesen() is not FahrzeugdokumentEingabe eingabe)
                return;

            _arbeitet = true;
            SpeichernButton.IsEnabled = ZuruecksetzenButton.IsEnabled = false;
            SpeichernButton.Content = _neueDatei is null ? "Speichert …" : "Lädt hoch und speichert …";
            bool neu = _bearbeitet is null;
            try
            {
                if (_bearbeitet is Fahrzeugdokument d)
                    await _repository.AendernAsync(d.Id, eingabe, _neueDatei, _dateiEntfernen);
                else
                    await _repository.AnlegenAsync(fahrzeugId, eingabe, _neueDatei);

                FormularLeeren();
                await LadenAsync();
                Status(neu ? $"„{eingabe.Nummer}“ wurde erfasst." : $"Änderungen an „{eingabe.Nummer}“ wurden gespeichert.");
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
            }
            catch (ArgumentException fehler)
            {
                FehlerAnzeigen(fehler.Message);
            }
            catch (FahrzeugdokumentTabelleFehltException fehler)
            {
                FehlerAnzeigen(fehler.Message);
            }
            catch (InvalidOperationException fehler) when (fehler.Message.StartsWith("Der Dokumentenspeicher", StringComparison.Ordinal))
            {
                // Cloudinary nicht eingerichtet oder Upload abgelehnt.
                FehlerAnzeigen(fehler.Message + " Ohne Datei kann das Dokument trotzdem erfasst werden.");
            }
            catch (Exception)
            {
                FehlerAnzeigen("Speichern konnte nicht bestätigt werden. Ihre Eingaben bleiben erhalten. Bitte prüfen Sie die " +
                               "Verbindung und laden Sie die Liste neu, bevor Sie es erneut versuchen.");
            }
            finally
            {
                _arbeitet = false;
                SpeichernButton.IsEnabled = ZuruecksetzenButton.IsEnabled = true;
                SpeichernButton.Content = _bearbeitet is null ? "Dokument speichern" : "Änderungen speichern";
            }
        }

        // Liest das Formular. Alle fehlerhaften Felder werden auf einmal rot markiert.
        private FahrzeugdokumentEingabe? EingabenLesen()
        {
            AlleMarkierungenEntfernen();
            var fehler = new List<(Control Feld, string Meldung)>();

            string? art = (ArtBox.SelectedItem as ComboBoxItem)?.Tag as string;
            if (art is null)
                fehler.Add((ArtBox, "Bitte eine Dokumentart wählen."));
            if (string.IsNullOrWhiteSpace(NummerBox.Text))
                fehler.Add((NummerBox, "Bitte eine Nummer oder Bezeichnung eingeben."));

            bool unbefristet = UnbefristetBox.IsChecked == true;
            DateOnly? ablauf = AblaufPicker.Date is DateTimeOffset datum ? DateOnly.FromDateTime(datum.Date) : null;
            if (!unbefristet && ablauf is null)
                fehler.Add((AblaufPicker, "Bitte das Ablaufdatum wählen oder „Läuft nicht ab“ ankreuzen."));

            if (fehler.Count > 0)
            {
                FehlerMarkieren(fehler);
                return null;
            }
            return new FahrzeugdokumentEingabe(art!, NummerBox.Text, unbefristet ? null : ablauf, BemerkungBox.Text);
        }

        // ---- Meldungen ----

        private void Status(string text)
        {
            StatusText.Text = text;
            StatusText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        // #219: Rote Karte oben. null = alles in Ordnung. Eine veraltete Liste wird blass.
        private void Ausfall(string? text, string titel = "Daten nicht verfügbar")
        {
            bool fehler = text is not null;
            AusfallTitel.Text = titel;
            AusfallText.Text = text ?? "";
            AusfallKarte.Visibility = fehler ? Visibility.Visible : Visibility.Collapsed;
            bool veraltet = fehler && titel == "Daten nicht verfügbar";
            ListeKarte.Opacity = veraltet ? 0.5 : 1;
            if (veraltet && _stand is DateTime stand)
                AktualisiertText.Text = $"{DatenStand.Zuletzt(stand)} · veraltet";
            if (fehler)
                Status("");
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
                : new SolidColorBrush(Colors.Red);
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

        private static string Groesse(long bytes) => bytes >= 1024 * 1024
            ? $"{(bytes / 1024d / 1024d).ToString("0.0", Deutsch)} MB"
            : $"{Math.Max(1, bytes / 1024).ToString(Deutsch)} KB";
    }

    // #193/#194: Darstellung einer Dokumentfrist, gemeinsam für F07 und F10. Abgelaufen = rot, läuft bald ab = orange,
    // gültig = grün (nur in F10 als Plakette), gleiche Farben wie die Wartungsampel.
    public static class DokumentFristDarstellung
    {
        public static bool IstMarkiert(DokumentFrist frist) => frist is DokumentFrist.Abgelaufen or DokumentFrist.LaeuftBaldAb;

        public static WartungsAmpel Ampel(DokumentFrist frist) => frist switch
        {
            DokumentFrist.Abgelaufen => WartungsAmpel.Ueberfaellig,
            DokumentFrist.LaeuftBaldAb => WartungsAmpel.BaldFaellig,
            DokumentFrist.Gueltig => WartungsAmpel.Geplant,
            _ => WartungsAmpel.KeinTermin
        };

        public static SolidColorBrush Farbe(DokumentFrist frist) => WartungsAmpelFarben.Pinsel(Ampel(frist));

        // Leicht getönter Zeilenhintergrund für markierte Dokumente, sonst durchsichtig.
        public static SolidColorBrush Hintergrund(DokumentFrist frist) => IstMarkiert(frist)
            ? WartungsAmpelFarben.Pinsel(Ampel(frist), 0.08)
            : new SolidColorBrush(Colors.Transparent);

        // tage: Tage bis zum Ablauf (negativ = abgelaufen), null = läuft nicht ab.
        public static string Text(DokumentFrist frist, int? tage) => (frist, tage ?? 0) switch
        {
            (DokumentFrist.Abgelaufen, -1) => "Seit gestern abgelaufen",
            (DokumentFrist.Abgelaufen, int t) => $"Seit {-t} Tagen abgelaufen",
            (DokumentFrist.LaeuftBaldAb or DokumentFrist.Gueltig, 0) => "Läuft heute ab",
            (DokumentFrist.LaeuftBaldAb or DokumentFrist.Gueltig, 1) => "Läuft morgen ab",
            (DokumentFrist.LaeuftBaldAb or DokumentFrist.Gueltig, int t) => $"Läuft in {t} Tagen ab",
            _ => ""
        };
    }

    // Eine Zeile der Dokumentliste, schon als Text.
    public sealed class FahrzeugdokumentZeile
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        public FahrzeugdokumentZeile(Fahrzeugdokument d, DateOnly heute)
        {
            Id = d.Id;
            Art = d.Art;
            Nummer = d.Nummer;
            Bemerkung = d.Bemerkung ?? "";
            BemerkungSichtbar = Bemerkung.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            GueltigBis = d.Ablaufdatum is DateOnly datum ? datum.ToString("dd.MM.yyyy", Deutsch) : "läuft nicht ab";

            // #193: abgelaufen = rot, läuft bald ab = orange. Die Zeile bekommt einen farbigen Rand links und einen
            // leicht getönten Hintergrund, unter dem Datum steht, wie lange es noch gilt bzw. seit wann es abgelaufen ist.
            DokumentFrist frist = d.Frist(heute);
            bool markiert = DokumentFristDarstellung.IstMarkiert(frist);
            FristText = DokumentFristDarstellung.Text(frist, d.TageBisAblauf(heute));
            FristSichtbar = markiert ? Visibility.Visible : Visibility.Collapsed;
            FristFarbe = DokumentFristDarstellung.Farbe(frist);
            ZeilenHintergrund = DokumentFristDarstellung.Hintergrund(frist);
            DateiText = d.Dateiname ?? "Datei";
            DateiSichtbar = d.HatDatei ? Visibility.Visible : Visibility.Collapsed;
            OhneDateiSichtbar = d.HatDatei ? Visibility.Collapsed : Visibility.Visible;
            BearbeitenBeschreibung = $"{d.Art} {d.Nummer} bearbeiten";
            EntfernenBeschreibung = $"{d.Art} {d.Nummer} entfernen";
            VerlaengernSichtbar = d.Ablaufdatum is null ? Visibility.Collapsed : Visibility.Visible;
            VerlaengernBeschreibung = $"{d.Art} {d.Nummer} verlängern";
        }

        public long Id { get; }
        public string Art { get; }
        public string Nummer { get; }
        public string Bemerkung { get; }
        public Visibility BemerkungSichtbar { get; }
        public string GueltigBis { get; }
        public string FristText { get; }
        public Visibility FristSichtbar { get; }
        public SolidColorBrush FristFarbe { get; }
        public SolidColorBrush ZeilenHintergrund { get; }
        public string DateiText { get; }
        public Visibility DateiSichtbar { get; }
        public Visibility OhneDateiSichtbar { get; }
        public string BearbeitenBeschreibung { get; }
        public string EntfernenBeschreibung { get; }
        public Visibility VerlaengernSichtbar { get; }
        public string VerlaengernBeschreibung { get; }
    }
}
