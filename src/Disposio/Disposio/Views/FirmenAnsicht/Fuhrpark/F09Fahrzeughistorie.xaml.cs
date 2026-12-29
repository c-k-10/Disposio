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
    // F09 „Fahrzeughistorie“ (#190). Startwert: Fahrzeug-Id aus F01. Zeigt alle behobenen Schäden des Fahrzeugs
    // (SchadenRepository.HistorieLadenAsync, Rolle Fuhrparkmanager). Nur lesen.
    // #176: Darunter die Fahrerbelegung aus der Fahrerzuordnung (FahrerzuordnungRepository.FahrzeugLadenAsync),
    // filterbar nach Fahrer. Ein Fehler dort verdeckt die Schäden nicht, er steht nur im eigenen Kasten.
    // Datenstand (#218), Ausfälle und fehlende Werte (#219) wie in den anderen Ansichten.
    public sealed partial class F09Fahrzeughistorie : UserControl
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        private readonly FirmenAnsichtKontext _kontext;
        private readonly SchadenRepository _repository = new();
        // Die Fahrzeugliste liefert das FahrzeugdokumentRepository (gleiche Rolle, liest nur public.fahrzeug).
        private readonly FahrzeugdokumentRepository _fahrzeuge = new();
        private readonly FahrerzuordnungRepository _zuordnungen = new();
        private IReadOnlyList<Fahrerzuordnung> _belegungen = Array.Empty<Fahrerzuordnung>();
        private string? _belegungFehler;
        private readonly long? _startFahrzeug;
        private Fahrzeughistorie? _historie;
        private CancellationTokenSource? _laden;
        private DateTime? _stand;
        private bool _fahrzeugeGeladen;
        private bool _auswahlIgnorieren;
        private bool _arbeitet;

        public F09Fahrzeughistorie(FirmenAnsichtKontext kontext)
        {
            InitializeComponent();
            _kontext = kontext;
            _startFahrzeug = kontext.Parameter as long?;

            Loaded += async (_, _) => await LadenAsync();
            Unloaded += (_, _) => _laden?.Cancel();
        }

        private long? GewaehltesFahrzeug => (FahrzeugBox.SelectedItem as ComboBoxItem)?.Tag as long?;

        private string GewaehltesKennzeichen => (FahrzeugBox.SelectedItem as ComboBoxItem)?.Content as string ?? "";

        private async void Fahrzeug_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_auswahlIgnorieren && IsLoaded)
                await LadenAsync();
        }

        private async void Aktualisieren_Click(object sender, RoutedEventArgs e) => await LadenAsync();

        private void OffeneSchaeden_Click(object sender, RoutedEventArgs e) => _kontext.Oeffnen("F08");

        // ---- Laden ----

        private async Task LadenAsync()
        {
            if (_kontext.IstVorschau)
            {
                AktualisiertText.Text = "Vorschau ohne Anmeldung";
                Status("In der Vorschau ohne Anmeldung wird keine Fahrzeughistorie geladen.");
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
                    IReadOnlyList<DokumentFahrzeug> fahrzeuge = await _fahrzeuge.FahrzeugeLadenAsync(abbruch.Token);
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
                    AktualisiertText.Text = "";
                    Status("Ihr Unternehmen hat noch keine Fahrzeuge.");
                    return;
                }

                Fahrzeughistorie historie = await _repository.HistorieLadenAsync(fahrzeugId, abbruch.Token);
                IReadOnlyList<Fahrerzuordnung>? belegungen = await BelegungLadenAsync(fahrzeugId, abbruch.Token);
                if (abbruch.IsCancellationRequested)
                    return;
                _historie = historie;
                _stand = DateTime.Now;
                Ausfall(null);
                Anzeigen(historie);
                BelegungAnzeigen(belegungen);
                AktualisiertText.Text = DatenStand.Zuletzt(_stand.Value);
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
                Ausfall(fehler.Message, "Einrichtung fehlt");
                InhaltBereich.Visibility = Visibility.Collapsed;
            }
            catch (Exception)
            {
                Ausfall(_stand is DateTime stand
                    ? $"Die Fahrzeughistorie konnte nicht aktualisiert werden. Die Anzeige ist veraltet: Stand {DatenStand.Zeitpunkt(stand)} " +
                      $"({DatenStand.Alter(stand)}). Bitte prüfen Sie die Verbindung und wählen Sie „Aktualisieren“."
                    : "Die Fahrzeughistorie konnte nicht geladen werden. Es werden deshalb keine Einträge angezeigt. " +
                      "Bitte prüfen Sie die Verbindung und wählen Sie „Aktualisieren“.");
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

        private void Anzeigen(Fahrzeughistorie h)
        {
            InhaltBereich.Visibility = Visibility.Visible;
            ListeTitel.Text = $"Behobene Schäden · {GewaehltesKennzeichen}";

            BehobenWert.Text = h.Behoben.Count.ToString(Deutsch);
            BehobenText.Text = h.Behoben.Count == 1 ? "Behobener Schaden" : "Behobene Schäden";

            // Ø Dauer nur aus Einträgen mit bekanntem Behebungsdatum (ab Migration 022).
            var dauern = h.Behoben.Where(s => s.BehobenAm is not null)
                .Select(s => Math.Max(0, DateOnly.FromDateTime(s.BehobenAm!.Value).DayNumber - s.Datum.DayNumber))
                .ToList();
            DauerWert.Text = dauern.Count == 0 ? "–" : Tage((int)Math.Round(dauern.Average(), MidpointRounding.AwayFromZero));

            decimal kosten = h.Behoben.Sum(s => s.Kosten);
            KostenWert.Text = kosten > 0 ? kosten.ToString("C0", Deutsch) : "–";

            OffenWert.Text = h.Offen.ToString(Deutsch);
            OffenText.Text = h.Offen == 1 ? "Derzeit offener Schaden" : "Derzeit offene Schäden";

            HistorieListe.ItemsSource = h.Behoben.Select(s => new HistorieZeile(s)).ToList();
            LeerText.Text = $"Für {GewaehltesKennzeichen} sind noch keine behobenen Schäden gespeichert.";
            LeerText.Visibility = h.Behoben.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            // #219: sagen, was fehlt, statt es still wegzulassen.
            var hinweise = new List<string>();
            int ohneDatum = h.Behoben.Count(s => s.BehobenAm is null);
            if (ohneDatum > 0)
                hinweise.Add($"{ohneDatum} {(ohneDatum == 1 ? "Schaden wurde" : "Schäden wurden")} vor Einführung der Historie erledigt. " +
                             "Das Behebungsdatum ist dafür nicht bekannt; sie fehlen in der Ø Dauer.");
            if (kosten <= 0 && h.Behoben.Count > 0)
                hinweise.Add("Zu den behobenen Schäden sind keine Kosten erfasst („–“ heißt: nicht erfasst, nicht 0 €).");
            if (h.Gekuerzt)
                hinweise.Add($"Es werden nur die {SchadenRepository.MaximaleAnzahl} zuletzt behobenen Schäden angezeigt.");
            DatenHinweis.Text = string.Join("\n", hinweise.Select(t => "• " + t));
            DatenHinweis.Visibility = hinweise.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            Status("");
        }

        private static string Tage(int tage) => tage == 1 ? "1 Tag" : $"{tage} Tage";

        // ---- #176 Fahrerbelegung ----

        // null = konnte nicht geladen werden (z. B. Migration 010 fehlt). Abbruch und fehlende Rechte gehen weiter nach oben.
        private async Task<IReadOnlyList<Fahrerzuordnung>?> BelegungLadenAsync(long fahrzeugId, CancellationToken abbruch)
        {
            try
            {
                return await _zuordnungen.FahrzeugLadenAsync(fahrzeugId, abbruch);
            }
            catch (Exception fehler) when (fehler is not OperationCanceledException and not UnauthorizedAccessException)
            {
                return null;
            }
        }

        private void BelegungAnzeigen(IReadOnlyList<Fahrerzuordnung>? belegungen)
        {
            _belegungen = belegungen ?? Array.Empty<Fahrerzuordnung>();
            _belegungFehler = belegungen is null
                ? "Die Fahrerbelegung konnte nicht geladen werden. Bitte prüfen Sie die Verbindung und wählen Sie „Aktualisieren“."
                : null;
            BelegungTitel.Text = $"Fahrerbelegung · {GewaehltesKennzeichen}";

            // Filter: alle Fahrer, die dieses Fahrzeug je hatten. Die bisherige Wahl bleibt, wenn der Fahrer wieder vorkommt.
            long? vorher = (BelegungFahrerBox.SelectedItem as ComboBoxItem)?.Tag as long?;
            BelegungFahrerBox.SelectionChanged -= BelegungFahrer_SelectionChanged;
            BelegungFahrerBox.Items.Clear();
            BelegungFahrerBox.Items.Add(new ComboBoxItem { Content = "Alle Fahrer", Tag = null });
            BelegungFahrerBox.SelectedIndex = 0;
            foreach (Fahrerzuordnung fahrer in _belegungen
                         .GroupBy(z => z.FahrerId).Select(g => g.First())
                         .OrderBy(z => z.Fahrername, StringComparer.CurrentCulture))
            {
                BelegungFahrerBox.Items.Add(new ComboBoxItem { Content = fahrer.Fahrername, Tag = fahrer.FahrerId });
                if (fahrer.FahrerId == vorher)
                    BelegungFahrerBox.SelectedIndex = BelegungFahrerBox.Items.Count - 1;
            }
            BelegungFahrerBox.IsEnabled = _belegungen.Count > 0;
            BelegungFahrerBox.SelectionChanged += BelegungFahrer_SelectionChanged;
            BelegungListeAnzeigen();
        }

        private void BelegungFahrer_SelectionChanged(object sender, SelectionChangedEventArgs e) => BelegungListeAnzeigen();

        private void BelegungListeAnzeigen()
        {
            long? fahrerId = (BelegungFahrerBox.SelectedItem as ComboBoxItem)?.Tag as long?;
            var zeilen = _belegungen
                .Where(z => fahrerId is null || z.FahrerId == fahrerId)
                .Select(z => new BelegungZeile(z))
                .ToList();
            BelegungListe.ItemsSource = zeilen;
            BelegungLeerText.Text = _belegungFehler
                ?? $"Für {GewaehltesKennzeichen} ist noch keine Fahrerbelegung gespeichert. Fahrer werden in der Fahrerzuordnung zugeordnet.";
            BelegungLeerText.Visibility = zeilen.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- Foto herunterladen (neuestes Dokument zur Meldung) ----

        private async void Foto_Click(object sender, RoutedEventArgs e)
        {
            if (_arbeitet || sender is not FrameworkElement { Tag: long id } ||
                _historie?.Behoben.FirstOrDefault(s => s.Id == id) is not { FotoAdresse: string adresse } s)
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

        // ---- Meldungen ----

        private void Status(string text)
        {
            StatusText.Text = text;
            StatusText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        // #219: Rote Karte oben. null = alles in Ordnung. Eine veraltete Anzeige wird blass.
        private void Ausfall(string? text, string titel = "Daten nicht verfügbar")
        {
            bool fehler = text is not null;
            AusfallTitel.Text = titel;
            AusfallText.Text = text ?? "";
            AusfallKarte.Visibility = fehler ? Visibility.Visible : Visibility.Collapsed;
            bool veraltet = fehler && titel == "Daten nicht verfügbar";
            InhaltBereich.Opacity = veraltet ? 0.5 : 1;
            if (veraltet && _stand is DateTime stand)
                AktualisiertText.Text = $"{DatenStand.Zuletzt(stand)} · veraltet";
        }
    }

    // #176: Eine Zeile der Fahrerbelegung, schon als Text. Bis = null heißt: Der Fahrer hat das Fahrzeug noch.
    public sealed class BelegungZeile
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        public BelegungZeile(Fahrerzuordnung z)
        {
            Fahrer = z.Fahrername;
            Von = z.Von.ToString("dd.MM.yyyy, HH:mm 'Uhr'", Deutsch);
            Bis = z.Bis is DateTime bis ? bis.ToString("dd.MM.yyyy, HH:mm 'Uhr'", Deutsch) : "läuft noch";
            int tage = (int)Math.Floor(((z.Bis ?? DateTime.Now) - z.Von).TotalDays);
            string dauer = tage switch { <= 0 => "unter 1 Tag", 1 => "1 Tag", _ => $"{tage} Tage" };
            Dauer = z.Bis is null ? $"{dauer} (bisher)" : dauer;
            Bemerkung = string.IsNullOrWhiteSpace(z.Bemerkung) ? "–" : z.Bemerkung!;
        }

        public string Fahrer { get; }
        public string Von { get; }
        public string Bis { get; }
        public string Dauer { get; }
        public string Bemerkung { get; }
    }

    // Eine Zeile der Fahrzeughistorie, schon als Text.
    public sealed class HistorieZeile
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        public HistorieZeile(Schaden s)
        {
            var (bauteil, _, ort, text) = s.Zerlegen();

            Id = s.Id;
            Behoben = s.BehobenAm is DateTime am
                ? am.ToString("dd.MM.yyyy, HH:mm 'Uhr'", Deutsch)
                : "erledigt (Datum nicht erfasst)";
            BehobenVon = s.BehobenVon is null ? $"Status: {s.Status}" : $"von {s.BehobenVon} · {s.Status}";
            Gemeldet = s.Datum.ToString("dd.MM.yyyy", Deutsch);
            Dauer = s.BehobenAm is DateTime behoben
                ? (DateOnly.FromDateTime(behoben).DayNumber - s.Datum.DayNumber) switch
                {
                    <= 0 => "am selben Tag behoben",
                    1 => "nach 1 Tag behoben",
                    int tage => $"nach {tage} Tagen behoben"
                }
                : "Dauer unbekannt";
            Titel = string.Join(" · ", new[] { s.Schadensart.Length > 0 ? s.Schadensart : "Schaden", bauteil }
                .Where(t => !string.IsNullOrEmpty(t)));
            Text = text.Length > 0 ? text : "(ohne Beschreibung)";
            Herkunft = string.Join(" · ", new[]
            {
                s.Fahrer is null ? "Fahrer unbekannt" : $"Gemeldet von {s.Fahrer}",
                ort is null ? null : $"Ort: {ort}"
            }.Where(t => t is not null));
            Notiz = string.IsNullOrWhiteSpace(s.Notiz) ? "–" : s.Notiz!;
            Kosten = s.Kosten > 0 ? s.Kosten.ToString("C2", Deutsch) : "–";
            FotoText = s.Fotos <= 1 ? "Foto" : $"Foto (1 von {s.Fotos})";
            FotoSichtbar = s.FotoAdresse is null ? Visibility.Collapsed : Visibility.Visible;
            OhneFotoSichtbar = s.FotoAdresse is null ? Visibility.Visible : Visibility.Collapsed;
        }

        public long Id { get; }
        public string Behoben { get; }
        public string BehobenVon { get; }
        public string Gemeldet { get; }
        public string Dauer { get; }
        public string Titel { get; }
        public string Text { get; }
        public string Herkunft { get; }
        public string Notiz { get; }
        public string Kosten { get; }
        public string FotoText { get; }
        public Visibility FotoSichtbar { get; }
        public Visibility OhneFotoSichtbar { get; }
    }
}
