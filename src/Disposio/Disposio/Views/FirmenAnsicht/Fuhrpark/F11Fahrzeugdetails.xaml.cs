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
    // F11 „Fahrzeugdetails“ (#192, Grundlage für #201). Startwert: Fahrzeug-Id aus F01. Zeigt die Fahrzeugdaten
    // (FahrzeugRepository) und alle Dokumente des Fahrzeugs (FahrzeugdokumentRepository, wie F07). Nur lesen,
    // außer „Verlängern …“ (#195, DokumentVerlaengernDialog). Fehlen die Dokumente (z. B. Migration 021 fehlt),
    // bleiben die Fahrzeugdaten sichtbar. Datenstand (#218) und Ausfälle (#219) wie in den anderen Ansichten.
    public sealed partial class F11Fahrzeugdetails : UserControl
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        private readonly FirmenAnsichtKontext _kontext;
        private readonly IFahrzeugRepository _fahrzeugRepository = new FahrzeugRepository();
        private readonly FahrzeugdokumentRepository _dokumentRepository = new();
        private readonly long? _startFahrzeug;
        private IReadOnlyList<Fahrzeugdokument> _dokumente = Array.Empty<Fahrzeugdokument>();
        private CancellationTokenSource? _laden;
        private DateTime? _stand;
        private bool _fahrzeugeGeladen;
        private bool _auswahlIgnorieren;
        private bool _arbeitet;

        public F11Fahrzeugdetails(FirmenAnsichtKontext kontext)
        {
            InitializeComponent();
            _kontext = kontext;
            _startFahrzeug = kontext.Parameter as long?;

            Loaded += async (_, _) => await LadenAsync();
            Unloaded += (_, _) => _laden?.Cancel();
        }

        private long? GewaehltesFahrzeug => (FahrzeugBox.SelectedItem as ComboBoxItem)?.Tag as long?;

        private string GewaehltesKennzeichen => KennzeichenText.Text;

        private async void Fahrzeug_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_auswahlIgnorieren && IsLoaded)
                await LadenAsync();
        }

        private async void Aktualisieren_Click(object sender, RoutedEventArgs e) => await LadenAsync();

        private void Zurueck_Click(object sender, RoutedEventArgs e)
        {
            if (!_arbeitet)
                _kontext.Oeffnen("F01");
        }

        private void Bearbeiten_Click(object sender, RoutedEventArgs e)
        {
            if (!_arbeitet && GewaehltesFahrzeug is long id)
                _kontext.Oeffnen("F02", id);
        }

        private void DokumenteVerwalten_Click(object sender, RoutedEventArgs e)
        {
            if (!_arbeitet && GewaehltesFahrzeug is long id)
                _kontext.Oeffnen("F07", id);
        }

        // ---- Laden ----

        private async Task LadenAsync()
        {
            if (_kontext.IstVorschau)
            {
                AktualisiertText.Text = "Vorschau ohne Anmeldung";
                Status("In der Vorschau ohne Anmeldung werden keine Fahrzeugdetails geladen.");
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
                    IReadOnlyList<DokumentFahrzeug> fahrzeuge = await _dokumentRepository.FahrzeugeLadenAsync(abbruch.Token);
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
                    if (FahrzeugBox.SelectedItem is null && FahrzeugBox.Items.Count > 0)
                        FahrzeugBox.SelectedIndex = 0;
                    _auswahlIgnorieren = false;
                    _fahrzeugeGeladen = true;
                }

                if (GewaehltesFahrzeug is not long fahrzeugId)
                {
                    InhaltBereich.Visibility = Visibility.Collapsed;
                    BearbeitenButton.IsEnabled = false;
                    AktualisiertText.Text = "";
                    Status("Ihr Unternehmen hat noch keine Fahrzeuge.");
                    return;
                }

                Fahrzeug? fahrzeug = await _fahrzeugRepository.LadenAsync(fahrzeugId, abbruch.Token);
                if (abbruch.IsCancellationRequested)
                    return;
                if (fahrzeug is null)
                {
                    Ausfall("Das Fahrzeug gibt es nicht mehr oder es gehört nicht zu Ihrem Unternehmen.", "Fahrzeug nicht gefunden");
                    InhaltBereich.Visibility = Visibility.Collapsed;
                    return;
                }

                // Dokumente getrennt laden: Ein Fehler dort soll die Fahrzeugdaten nicht verhindern.
                string? dokumenteFehler = null;
                try
                {
                    _dokumente = await _dokumentRepository.LadenAsync(fahrzeugId, abbruch.Token);
                }
                catch (FahrzeugdokumentTabelleFehltException fehler)
                {
                    _dokumente = Array.Empty<Fahrzeugdokument>();
                    dokumenteFehler = fehler.Message;
                }
                catch (Exception exception) when (exception is not UnauthorizedAccessException &&
                    !(exception is OperationCanceledException && abbruch.IsCancellationRequested))
                {
                    _dokumente = Array.Empty<Fahrzeugdokument>();
                    dokumenteFehler = "Die Dokumente konnten nicht geladen werden. Bitte prüfen Sie die Verbindung und wählen Sie „Aktualisieren“.";
                }
                if (abbruch.IsCancellationRequested)
                    return;

                _stand = DateTime.Now;
                Ausfall(null);
                FahrzeugAnzeigen(fahrzeug);
                DokumenteAnzeigen(dokumenteFehler);
                InhaltBereich.Visibility = Visibility.Visible;
                InhaltBereich.Opacity = 1;
                BearbeitenButton.IsEnabled = true;
                AktualisiertText.Text = DatenStand.Zuletzt(_stand.Value);
            }
            catch (OperationCanceledException) when (abbruch.IsCancellationRequested)
            {
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
            }
            catch (Exception)
            {
                // Keine technischen Details. Eine schon geladene Anzeige bleibt sichtbar, aber blass und als veraltet markiert.
                Ausfall(_stand is DateTime stand
                    ? $"Die Fahrzeugdetails konnten nicht aktualisiert werden. Die Anzeige ist veraltet: Stand {DatenStand.Zeitpunkt(stand)} " +
                      $"({DatenStand.Alter(stand)}). Bitte prüfen Sie die Verbindung und wählen Sie „Aktualisieren“."
                    : "Die Fahrzeugdetails konnten nicht geladen werden. Bitte prüfen Sie die Verbindung und wählen Sie „Aktualisieren“.");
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

        // ---- Anzeigen ----

        private void FahrzeugAnzeigen(Fahrzeug f)
        {
            KennzeichenText.Text = f.Kennzeichen;
            StatusWert.Text = f.Aktiv ? f.Status : "Inaktiv";
            ModellText.Text = $"{f.Hersteller} {f.Modell} · Baujahr {f.Baujahr}";

            string aufbau = f.SolltemperaturC is decimal temperatur
                ? $"{f.Aufbau} ({temperatur.ToString("0.#", Deutsch)} °C)"
                : f.Aufbau;
            AngabenListe.ItemsSource = new List<FahrzeugAngabe>
            {
                new("Fahrzeugklasse", f.Fahrzeugtyp),
                new("Aufbau", aufbau),
                new("Kilometerstand", $"{f.Kilometerstand.ToString("N0", Deutsch)} km"),
                new("TÜV / HU bis", f.TuevDatum.ToString("dd.MM.yyyy", Deutsch)),
                new("Nutzlast", $"{f.NutzlastKg.ToString("N0", Deutsch)} kg"),
                new("Lademeter", $"{f.NutzbareLademeter.ToString("0.##", Deutsch)} Ldm"),
                new("EP-Stellplätze", f.EpStellplaetze.ToString(Deutsch)),
                new("Laderaum (L × B × H)",
                    $"{f.NutzbareLaengeM.ToString("0.##", Deutsch)} × {f.InnenbreiteM.ToString("0.##", Deutsch)} × {f.InnenhoeheM.ToString("0.##", Deutsch)} m"),
                new("Abteilung", f.Abteilung ?? "–")
            };
        }

        // #192: alle Dokumente des Fahrzeugs, Markierung wie in F07 (#193).
        private void DokumenteAnzeigen(string? fehler)
        {
            DateOnly heute = DateOnly.FromDateTime(DateTime.Today);
            DokumentListe.ItemsSource = _dokumente.Select(d => new FahrzeugdokumentZeile(d, heute)).ToList();
            DokumenteTitel.Text = _dokumente.Count == 0 ? "Dokumente" : $"Dokumente ({_dokumente.Count})";

            if (fehler is not null)
            {
                DokumenteZusammenfassung.Text = "";
                DokumenteLeerText.Text = fehler;
                DokumenteLeerText.Visibility = Visibility.Visible;
                return;
            }

            int abgelaufen = _dokumente.Count(d => d.Frist(heute) == DokumentFrist.Abgelaufen);
            int bald = _dokumente.Count(d => d.Frist(heute) == DokumentFrist.LaeuftBaldAb);
            var teile = new List<string>();
            if (abgelaufen > 0)
                teile.Add($"{abgelaufen} abgelaufen");
            if (bald > 0)
                teile.Add(bald == 1 ? "1 läuft bald ab" : $"{bald} laufen bald ab");
            DokumenteZusammenfassung.Text = _dokumente.Count == 0
                ? ""
                : teile.Count == 0 ? "Alle Dokumente sind gültig." : string.Join(" · ", teile);

            DokumenteLeerText.Text = "Für dieses Fahrzeug sind noch keine Dokumente erfasst. Über „Dokumente verwalten“ können Sie welche erfassen.";
            DokumenteLeerText.Visibility = _dokumente.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- Dokumente: Verlängern, Herunterladen ----

        private Fahrzeugdokument? Dokument(object sender) =>
            sender is FrameworkElement { Tag: long id } ? _dokumente.FirstOrDefault(d => d.Id == id) : null;

        // #195: Dialog für die Verlängerung, danach neu laden.
        private async void Verlaengern_Click(object sender, RoutedEventArgs e)
        {
            if (_arbeitet || Dokument(sender) is not Fahrzeugdokument d || d.Ablaufdatum is null)
                return;
            _arbeitet = true;
            try
            {
                DateOnly? neu = await DokumentVerlaengernDialog.ZeigenAsync(XamlRoot, d, GewaehltesKennzeichen, _dokumentRepository);
                if (neu is not DateOnly datum)
                    return;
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

        // Wie in F07: erst laden, dann fragen, wo gespeichert werden soll. Bei einem Fehler entsteht keine leere Datei.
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

        // ---- Hilfen ----

        private void Status(string text)
        {
            StatusText.Text = text;
            StatusText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Ausfall(string? text, string titel = "Daten nicht verfügbar")
        {
            AusfallTitel.Text = titel;
            AusfallText.Text = text ?? "";
            AusfallKarte.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    // Eine Zeile der Fahrzeugangaben in F11: Bezeichnung links, Wert rechts.
    public sealed class FahrzeugAngabe
    {
        public FahrzeugAngabe(string bezeichnung, string wert)
        {
            Bezeichnung = bezeichnung;
            Wert = wert;
        }

        public string Bezeichnung { get; }
        public string Wert { get; }
    }
}
