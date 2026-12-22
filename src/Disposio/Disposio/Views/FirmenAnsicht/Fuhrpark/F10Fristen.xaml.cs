using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Disposio.Models;
using Disposio.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Disposio.Views
{
    // F10 „Fristen & Termine“ (#194): lädt einmal alle Dokumente mit Ablaufdatum der Firma (FahrzeugdokumentRepository,
    // Rolle Fuhrparkmanager) und filtert danach ohne neue Abfrage. Sortiert nach Ablaufdatum, abgelaufene zuerst.
    // Markierung wie in F07 (#193, DokumentFristDarstellung). Datenstand (#218) und Ausfälle (#219) wie in F08.
    // #195: „Verlängern …“ öffnet DokumentVerlaengernDialog.
    public sealed partial class F10Fristen : UserControl
    {
        private const string ZeitraumBald = "bald";
        private const string Zeitraum90 = "90";
        private const string ZeitraumAlle = "alle";
        private const string AlleArten = "Alle Dokumentarten";
        private const int Tage90 = 90;

        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        private readonly FirmenAnsichtKontext _kontext;
        private readonly FahrzeugdokumentRepository _repository = new();
        private IReadOnlyList<FuhrparkFrist>? _fristen;
        private CancellationTokenSource? _laden;
        private DateTime? _stand;
        private bool _filterIgnorieren;
        private bool _arbeitet;

        public F10Fristen(FirmenAnsichtKontext kontext)
        {
            InitializeComponent();
            _kontext = kontext;
            ZeitraumFuellen();
            ArtenFuellen();

            Loaded += async (_, _) => await LadenAsync();
            Unloaded += (_, _) => _laden?.Cancel();
        }

        private async void Aktualisieren_Click(object sender, RoutedEventArgs e) => await LadenAsync();

        private void Suche_TextChanged(object sender, TextChangedEventArgs e) => Anzeigen();

        private void Inaktive_Changed(object sender, RoutedEventArgs e) => Anzeigen();

        private void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_filterIgnorieren)
                Anzeigen();
        }

        // Öffnet F07 mit dem Fahrzeug als Startwert. Dort kann das Dokument verlängert werden.
        private void DokumenteOeffnen_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: long fahrzeugId })
                _kontext.Oeffnen("F07", fahrzeugId);
        }

        // #195: Verlängerung direkt aus der Übersicht. Danach neu laden, damit Reihenfolge und Kennzahlen stimmen.
        private async void Verlaengern_Click(object sender, RoutedEventArgs e)
        {
            if (_arbeitet || sender is not FrameworkElement { Tag: long dokumentId } ||
                _fristen?.FirstOrDefault(f => f.Dokument.Id == dokumentId) is not FuhrparkFrist frist)
                return;
            _arbeitet = true;
            try
            {
                DateOnly? neu = await DokumentVerlaengernDialog.ZeigenAsync(XamlRoot, frist.Dokument, frist.Kennzeichen, _repository);
                if (neu is not DateOnly datum)
                    return;
                await LadenAsync();
                Status($"{frist.Dokument.Art} „{frist.Dokument.Nummer}“ ({frist.Kennzeichen}) wurde verlängert, " +
                       $"gültig bis {datum.ToString("dd.MM.yyyy", Deutsch)}.");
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

        // ---- Laden ----

        private async Task LadenAsync()
        {
            if (_kontext.IstVorschau)
            {
                AktualisiertText.Text = "Vorschau ohne Anmeldung";
                Status("In der Vorschau ohne Anmeldung werden keine Termine geladen.");
                return;
            }

            _laden?.Cancel();
            var abbruch = new CancellationTokenSource();
            _laden = abbruch;
            LadeAnzeige.IsActive = true;
            LadeAnzeige.Visibility = Visibility.Visible;
            try
            {
                IReadOnlyList<FuhrparkFrist> fristen = await _repository.FristenLadenAsync(abbruch.Token);
                if (abbruch.IsCancellationRequested)
                    return;
                _fristen = fristen;
                _stand = DateTime.Now;
                AusfallKarte.Visibility = Visibility.Collapsed;
                InhaltBereich.Visibility = Visibility.Visible;
                InhaltBereich.Opacity = 1;
                AktualisiertText.Text = DatenStand.Zuletzt(_stand.Value);
                ArtenFuellen();
                Anzeigen();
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
                AusfallTitel.Text = "Einrichtung fehlt";
                AusfallText.Text = fehler.Message;
                AusfallKarte.Visibility = Visibility.Visible;
                InhaltBereich.Visibility = Visibility.Collapsed;
            }
            catch (Exception)
            {
                // Keine technischen Details. Eine schon geladene Liste bleibt sichtbar, aber blass und als veraltet markiert.
                AusfallTitel.Text = "Daten nicht verfügbar";
                AusfallText.Text = _stand is DateTime stand
                    ? $"Die Termine konnten nicht aktualisiert werden. Die Liste ist veraltet: Stand {DatenStand.Zeitpunkt(stand)} " +
                      $"({DatenStand.Alter(stand)}). Bitte prüfen Sie die Verbindung und wählen Sie „Aktualisieren“."
                    : "Die Termine konnten nicht geladen werden. Es wird deshalb keine Liste angezeigt. " +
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

        private void ZeitraumFuellen()
        {
            _filterIgnorieren = true;
            ZeitraumFilter.Items.Add(new ComboBoxItem
            {
                Content = $"Abgelaufen und nächste {FahrzeugdokumentWerte.BaldAblaufendTage} Tage",
                Tag = ZeitraumBald
            });
            ZeitraumFilter.Items.Add(new ComboBoxItem { Content = $"Abgelaufen und nächste {Tage90} Tage", Tag = Zeitraum90 });
            ZeitraumFilter.Items.Add(new ComboBoxItem { Content = "Alle Termine", Tag = ZeitraumAlle });
            // Standard: alle Termine, damit die Übersicht vollständig ist. Eingrenzen ist eine Auswahl entfernt.
            ZeitraumFilter.SelectedIndex = 2;
            _filterIgnorieren = false;
        }

        // „Alle“ plus alle vorkommenden Dokumentarten. Die bisherige Wahl bleibt erhalten.
        private void ArtenFuellen()
        {
            string? bisher = (ArtFilter.SelectedItem as ComboBoxItem)?.Tag as string;
            _filterIgnorieren = true;
            ArtFilter.Items.Clear();
            var arten = new List<string> { AlleArten };
            if (_fristen is not null)
                arten.AddRange(_fristen.Select(f => f.Dokument.Art).Distinct().OrderBy(a => a, StringComparer.CurrentCultureIgnoreCase));
            foreach (string art in arten)
            {
                var eintrag = new ComboBoxItem { Content = art, Tag = art };
                ArtFilter.Items.Add(eintrag);
                if (art == bisher)
                    ArtFilter.SelectedItem = eintrag;
            }
            if (ArtFilter.SelectedItem is null)
                ArtFilter.SelectedIndex = 0;
            _filterIgnorieren = false;
        }

        // ---- Anzeigen ----

        private void Anzeigen()
        {
            if (_fristen is not IReadOnlyList<FuhrparkFrist> fristen)
                return;

            DateOnly heute = DateOnly.FromDateTime(DateTime.Today);
            bool mitInaktiven = InaktiveBox.IsChecked == true;
            var basis = fristen.Where(f => mitInaktiven || f.FahrzeugAktiv).ToList();
            KennzahlenAnzeigen(basis, heute);

            string suche = SuchBox.Text.Trim();
            string zeitraum = (ZeitraumFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? ZeitraumAlle;
            string art = (ArtFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? AlleArten;
            var treffer = basis
                .Where(f => zeitraum switch
                {
                    ZeitraumBald => f.Dokument.Frist(heute) is DokumentFrist.Abgelaufen or DokumentFrist.LaeuftBaldAb,
                    Zeitraum90 => f.Dokument.TageBisAblauf(heute) <= Tage90,
                    _ => true
                })
                .Where(f => art == AlleArten || f.Dokument.Art == art)
                .Where(f => suche.Length == 0 ||
                            f.Kennzeichen.Contains(suche, StringComparison.CurrentCultureIgnoreCase) ||
                            f.Dokument.Nummer.Contains(suche, StringComparison.CurrentCultureIgnoreCase) ||
                            (f.Dokument.Bemerkung ?? "").Contains(suche, StringComparison.CurrentCultureIgnoreCase))
                // Die Datenbank sortiert schon; hier noch einmal, damit es nicht von der Abfrage abhängt.
                .OrderBy(f => f.Dokument.Ablaufdatum)
                .ThenBy(f => f.Kennzeichen, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(f => f.Dokument.Art, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            TerminListe.ItemsSource = treffer.Select(f => new FristZeile(f, heute)).ToList();
            bool ungefiltert = zeitraum == ZeitraumAlle && art == AlleArten && suche.Length == 0;
            ListeTitel.Text = ungefiltert ? "Alle Termine nach Datum" : $"Termine nach Datum · {treffer.Count} Treffer";
            LeerText.Text = basis.Count == 0
                ? "Es sind noch keine Dokumente mit Ablaufdatum erfasst. Dokumente erfassen Sie in der Fuhrparkübersicht über „Mehr ▾ → Dokumente“."
                : "Kein Termin passt zu Suche, Zeitraum und Dokumentart.";
            LeerText.Visibility = treffer.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Status(treffer.Count == 0 ? "" : treffer.Count == 1 ? "1 Termin angezeigt" : $"{treffer.Count} Termine angezeigt");
        }

        private void KennzahlenAnzeigen(IReadOnlyList<FuhrparkFrist> basis, DateOnly heute)
        {
            int abgelaufen = basis.Count(f => f.Dokument.Frist(heute) == DokumentFrist.Abgelaufen);
            int bald = basis.Count(f => f.Dokument.Frist(heute) == DokumentFrist.LaeuftBaldAb);
            int neunzig = basis.Count(f => f.Dokument.TageBisAblauf(heute) is int t && t >= 0 && t <= Tage90);

            AbgelaufenWert.Text = abgelaufen.ToString(Deutsch);
            AbgelaufenPunkt.Fill = DokumentFristDarstellung.Farbe(abgelaufen > 0 ? DokumentFrist.Abgelaufen : DokumentFrist.Gueltig);
            BaldWert.Text = bald.ToString(Deutsch);
            BaldPunkt.Fill = DokumentFristDarstellung.Farbe(bald > 0 ? DokumentFrist.LaeuftBaldAb : DokumentFrist.Gueltig);
            BaldText.Text = $"Laufen in den nächsten {FahrzeugdokumentWerte.BaldAblaufendTage} Tagen ab";
            NeunzigWert.Text = neunzig.ToString(Deutsch);

            // Nächster Termin = frühestes Ablaufdatum ab heute (abgelaufene zählen oben schon).
            FuhrparkFrist? naechster = basis
                .Where(f => f.Dokument.TageBisAblauf(heute) >= 0)
                .OrderBy(f => f.Dokument.Ablaufdatum)
                .FirstOrDefault();
            if (naechster?.Dokument.Ablaufdatum is DateOnly datum)
            {
                NaechsterWert.Text = datum.ToString("dd.MM.", Deutsch);
                NaechsterText.Text = $"Nächster Termin: {naechster.Kennzeichen} · {naechster.Dokument.Art}";
            }
            else
            {
                NaechsterWert.Text = "–";
                NaechsterText.Text = "Nächster Termin";
            }
        }

        private void Status(string text)
        {
            StatusText.Text = text;
            StatusText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    // Eine Zeile der Terminliste, schon als Text.
    public sealed class FristZeile
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        public FristZeile(FuhrparkFrist f, DateOnly heute)
        {
            Fahrzeugdokument d = f.Dokument;
            DokumentFrist frist = d.Frist(heute);

            FahrzeugId = d.FahrzeugId;
            DokumentId = d.Id;
            VerlaengernBeschreibung = $"{d.Art} {d.Nummer} von {f.Kennzeichen} verlängern";
            GueltigBis = d.Ablaufdatum is DateOnly datum ? datum.ToString("dd.MM.yyyy", Deutsch) : "–";
            FristText = DokumentFristDarstellung.Text(frist, d.TageBisAblauf(heute));
            FristFarbe = DokumentFristDarstellung.Farbe(frist);
            ZeilenHintergrund = DokumentFristDarstellung.Hintergrund(frist);
            RandSichtbar = DokumentFristDarstellung.IstMarkiert(frist) ? Visibility.Visible : Visibility.Collapsed;
            Kennzeichen = f.Kennzeichen;
            InaktivSichtbar = f.FahrzeugAktiv ? Visibility.Collapsed : Visibility.Visible;
            Art = d.Art;
            Nummer = d.Nummer;
            Bemerkung = d.Bemerkung ?? "";
            BemerkungSichtbar = Bemerkung.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            OeffnenBeschreibung = $"Dokumente von Fahrzeug {f.Kennzeichen} öffnen";
            Deckkraft = f.FahrzeugAktiv ? 1 : 0.6;
        }

        public long FahrzeugId { get; }
        public long DokumentId { get; }
        public string VerlaengernBeschreibung { get; }
        public string GueltigBis { get; }
        public string FristText { get; }
        public SolidColorBrush FristFarbe { get; }
        public SolidColorBrush ZeilenHintergrund { get; }
        public Visibility RandSichtbar { get; }
        public string Kennzeichen { get; }
        public Visibility InaktivSichtbar { get; }
        public string Art { get; }
        public string Nummer { get; }
        public string Bemerkung { get; }
        public Visibility BemerkungSichtbar { get; }
        public string OeffnenBeschreibung { get; }
        public double Deckkraft { get; }
    }
}
