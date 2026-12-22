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
    // F01 lädt die Fahrzeuge beim Öffnen. Die Rechteprüfung steckt im FahrzeugRepository:
    // Es liefert nur Fahrzeuge der Firma, für die das Konto gerade berechtigt ist.
    public sealed partial class F01Fuhrpark : UserControl
    {
        private readonly FirmenAnsichtKontext _kontext;
        private readonly IFahrzeugRepository _repository = new FahrzeugRepository();
        private readonly IFahrerzuordnungRepository _zuordnungen = new FahrerzuordnungRepository();
        private readonly IWartungRepository _wartungen = new WartungRepository();
        private readonly SchadenRepository _schaeden = new();
        private CancellationTokenSource? _laden;
        private bool _laedt;
        // Läuft gerade „Inaktiv setzen“ oder „Aktivieren“? Dann zählt kein weiterer Klick.
        private bool _schaltet;
        // Nach dem Speichern in F02 kommt eine Erfolgsmeldung als Startwert. Sie erscheint nur einmal.
        private string? _meldung;
        // Alle zuletzt geladenen Fahrzeuge. Angezeigt werden davon die aktiven, auf Wunsch auch die inaktiven.
        private IReadOnlyList<Fahrzeug> _fahrzeuge = Array.Empty<Fahrzeug>();
        private bool _inaktiveAnzeigen;
        // Aktueller Fahrer je Fahrzeug (F03) und offene Wartungstermine (F04). Fehlen sie, zeigt F01 trotzdem die Fahrzeuge.
        private IReadOnlyDictionary<long, string> _fahrerJeFahrzeug = new Dictionary<long, string>();
        private IReadOnlyList<Wartungstermin> _termine = Array.Empty<Wartungstermin>();
        private bool _zusatzGeladen;
        // #189: offene Schäden je Fahrzeug aus demselben Repository wie F08, damit beide Ansichten gleich zählen.
        // Fehlen sie, zeigt F01 „–“ statt „Keine“.
        private IReadOnlyDictionary<long, List<Schaden>> _offeneSchaeden = new Dictionary<long, List<Schaden>>();
        private bool _schaedenGeladen;
        private bool _schaedenGekuerzt;
        // #199: Dokumente mit Ablaufdatum je Fahrzeug aus demselben Repository wie F10, damit beide gleich zählen.
        // Fehlen sie (z. B. Migration 021 fehlt), zeigt F01 „–“.
        private readonly FahrzeugdokumentRepository _dokumente = new();
        private IReadOnlyDictionary<long, List<Fahrzeugdokument>> _fristenJeFahrzeug = new Dictionary<long, List<Fahrzeugdokument>>();
        private bool _dokumenteGeladen;
        // Filter über der Tabelle (nur Anzeige, keine neue Abfrage).
        private enum FilterArt { Alle, Handlungsbedarf, ImEinsatz }
        private FilterArt _filter = FilterArt.Alle;

        public F01Fuhrpark(FirmenAnsichtKontext kontext)
        {
            InitializeComponent();
            _kontext = kontext;
            _meldung = kontext.Parameter as string;
            Loaded += async (_, _) => await LadenAsync();
            // Wer die Ansicht verlässt, braucht das Ladeergebnis nicht mehr.
            Unloaded += (_, _) => _laden?.Cancel();
        }

        private async void NeuLaden_Click(object sender, RoutedEventArgs e) => await LadenAsync();

        private void Anlegen_Click(object sender, RoutedEventArgs e) => _kontext.Oeffnen("F02");

        // F02 bekommt die Fahrzeug-Id als Startwert und öffnet sich dann zum Bearbeiten.
        private void Bearbeiten_Click(object sender, RoutedEventArgs e)
        {
            if (!_schaltet && ZeileVon(sender) is FahrzeugZeile zeile)
                _kontext.Oeffnen("F02", zeile.Id);
        }

        // F06 bekommt die Fahrzeug-Id als Startwert und zeigt dessen Tankvorgänge.
        private void Tankvorgaenge_Click(object sender, RoutedEventArgs e)
        {
            if (!_schaltet && ZeileVon(sender) is FahrzeugZeile zeile)
                _kontext.Oeffnen("F06", zeile.Id);
        }

        // F07 bekommt die Fahrzeug-Id als Startwert und zeigt dessen Dokumente (#191).
        private void Dokumente_Click(object sender, RoutedEventArgs e)
        {
            if (!_schaltet && ZeileVon(sender) is FahrzeugZeile zeile)
                _kontext.Oeffnen("F07", zeile.Id);
        }

        // F09 bekommt die Fahrzeug-Id als Startwert und zeigt dessen Historie (behobene Schäden, #190).
        private void Historie_Click(object sender, RoutedEventArgs e)
        {
            if (!_schaltet && ZeileVon(sender) is FahrzeugZeile zeile)
                _kontext.Oeffnen("F09", zeile.Id);
        }

        // #189: F08 bekommt das Kennzeichen als Startwert und zeigt die offenen Schäden dieses Fahrzeugs.
        private void Schaeden_Click(object sender, RoutedEventArgs e)
        {
            if (!_schaltet && ZeileVon(sender) is FahrzeugZeile zeile)
                _kontext.Oeffnen("F08", zeile.Kennzeichen);
        }

        // F04 bekommt die Fahrzeug-Id als Startwert und zeigt dessen Wartungstermine.
        private void Wartung_Click(object sender, RoutedEventArgs e)
        {
            if (!_schaltet && ZeileVon(sender) is FahrzeugZeile zeile)
                _kontext.Oeffnen("F04", zeile.Id);
        }

        // Ein Eintrag unter „Zustand“ öffnet die Ansicht, in der er erledigt wird (F04, F07 oder F08).
        private void Zustand_Click(object sender, RoutedEventArgs e)
        {
            if (!_schaltet && sender is FrameworkElement { Tag: ZustandEintrag { Ziel: string ziel } eintrag })
                _kontext.Oeffnen(ziel, eintrag.Parameter);
        }

        // Filter „Alle / Handlungsbedarf / Im Einsatz“: immer genau einer ist gewählt.
        private void Filter_Click(object sender, RoutedEventArgs e)
        {
            _filter = sender == FilterHandlungsbedarf ? FilterArt.Handlungsbedarf
                : sender == FilterImEinsatz ? FilterArt.ImEinsatz
                : FilterArt.Alle;
            Anzeigen();
        }

        private void Suche_TextChanged(object sender, TextChangedEventArgs e) => Anzeigen();

        // #199: Leiste „Anstehendes“ führt zu den Gesamtübersichten.
        private void FristenOeffnen_Click(object sender, RoutedEventArgs e)
        {
            if (!_schaltet)
                _kontext.Oeffnen("F10");
        }

        private void SchaedenUebersicht_Click(object sender, RoutedEventArgs e)
        {
            if (!_schaltet)
                _kontext.Oeffnen("F08");
        }

        // Knöpfe in der Zeile erben die Zeile als DataContext, Einträge im Menü „Mehr“ tragen sie im Tag.
        private static FahrzeugZeile? ZeileVon(object sender) => sender switch
        {
            FrameworkElement { Tag: FahrzeugZeile zeile } => zeile,
            FrameworkElement { DataContext: FahrzeugZeile zeile } => zeile,
            _ => null
        };

        private void InaktiveUmschalten_Click(object sender, RoutedEventArgs e)
        {
            _inaktiveAnzeigen = !_inaktiveAnzeigen;
            Anzeigen();
            StatusText.Text = Zusammenfassung();
        }

        private async void AktivUmschalten_Click(object sender, RoutedEventArgs e)
        {
            if (_laedt || _schaltet || XamlRoot is null || ZeileVon(sender) is not FahrzeugZeile zeile)
                return;

            // Schon vor dem Dialog sperren: Ein Doppelklick darf keinen zweiten Dialog öffnen.
            _schaltet = true;
            bool aktivieren = !zeile.Aktiv;
            try
            {
                if (!aktivieren)
                {
                    var bestaetigen = new ContentDialog
                    {
                        XamlRoot = XamlRoot,
                        RequestedTheme = RequestedTheme,
                        Title = $"Fahrzeug {zeile.Kennzeichen} inaktiv setzen?",
                        Content = "Das Fahrzeug wird nicht gelöscht. Touren, Wartungen und Dokumente bleiben ihm zugeordnet, " +
                            "und Sie können es jederzeit wieder aktivieren. In der Liste ist es danach ausgeblendet.",
                        PrimaryButtonText = "Inaktiv setzen",
                        CloseButtonText = "Abbrechen",
                        DefaultButton = ContentDialogButton.Close
                    };
                    if (await bestaetigen.ShowAsync() != ContentDialogResult.Primary)
                        return;
                }

                FahrzeugListe.IsEnabled = false;
                bool geaendert = await _repository.AktivSetzenAsync(zeile.Id, aktivieren);
                _meldung = !geaendert
                    ? "Das Fahrzeug wurde inzwischen geändert. Die Liste zeigt jetzt den aktuellen Stand."
                    : aktivieren
                        ? $"Fahrzeug {zeile.Kennzeichen} ist wieder aktiv."
                        : $"Fahrzeug {zeile.Kennzeichen} ist jetzt inaktiv.";
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
                return;
            }
            catch (Exception)
            {
                // Vielleicht ist die Änderung trotzdem angekommen. Deshalb zum Neuladen auffordern.
                StatusText.Text = "Die Änderung konnte nicht bestätigt werden. Bitte laden Sie die Liste neu und prüfen Sie den Stand.";
                return;
            }
            finally
            {
                _schaltet = false;
                FahrzeugListe.IsEnabled = true;
            }

            await LadenAsync();
        }

        private async Task LadenAsync()
        {
            if (_kontext.IstVorschau)
            {
                // In der Vorschau gibt es keine Firma. „Fahrzeug anlegen“ zeigt trotzdem das Formular.
                StatusText.Text = "In der Vorschau ohne Anmeldung werden keine Fahrzeuge geladen.";
                NeuLadenButton.IsEnabled = false;
                return;
            }

            if (_laedt)
                return;

            _laedt = true;
            var abbruch = new CancellationTokenSource();
            _laden = abbruch;
            NeuLadenButton.IsEnabled = false;
            LadeAnzeige.IsActive = true;
            LadeAnzeige.Visibility = Visibility.Visible;
            StatusText.Text = "Fahrzeuge werden geladen …";
            try
            {
                IReadOnlyList<Fahrzeug> fahrzeuge = await _repository.LadenAsync(abbruch.Token);
                _zusatzGeladen = await ZusatzLadenAsync(abbruch.Token);
                _schaedenGeladen = await SchaedenLadenAsync(abbruch.Token);
                _dokumenteGeladen = await DokumenteLadenAsync(abbruch.Token);
                if (abbruch.IsCancellationRequested)
                    return;

                _fahrzeuge = fahrzeuge;
                Anzeigen();
                StatusText.Text = (_meldung ?? Zusammenfassung()) +
                    (_zusatzGeladen ? "" : " Fahrer und Wartungsstatus konnten nicht geladen werden.") +
                    (!_schaedenGeladen ? " Offene Schäden konnten nicht geladen werden."
                        : _schaedenGekuerzt ? $" Es gibt mehr als {SchadenRepository.MaximaleAnzahl} offene Schäden, die Zahlen sind deshalb unvollständig." : "") +
                    (_dokumenteGeladen ? "" : " Dokumententermine konnten nicht geladen werden.");
                _meldung = null;
            }
            catch (OperationCanceledException) when (abbruch.IsCancellationRequested)
            {
            }
            catch (UnauthorizedAccessException)
            {
                // Rolle entzogen oder Konto deaktiviert: Sitzung beenden, Anmeldung zeigen.
                _kontext.ZugriffBeenden();
            }
            catch (Exception)
            {
                // Keine technischen Details anzeigen. Die zuletzt geladene Liste bleibt sichtbar.
                StatusText.Text = "Die Fahrzeuge konnten nicht geladen werden. Bitte prüfen Sie die Verbindung und laden Sie erneut.";
            }
            finally
            {
                _laedt = false;
                if (ReferenceEquals(_laden, abbruch))
                    _laden = null;
                abbruch.Dispose();
                LadeAnzeige.IsActive = false;
                LadeAnzeige.Visibility = Visibility.Collapsed;
                NeuLadenButton.IsEnabled = true;
            }
        }

        // Lädt die laufenden Fahrerzuordnungen (#85) und offenen Wartungstermine (#92). Ein Fehler hier soll die
        // Fahrzeugliste nicht verhindern, deshalb false statt Ausnahme. Entzogene Rechte beenden aber die Sitzung.
        private async Task<bool> ZusatzLadenAsync(CancellationToken abbruch)
        {
            try
            {
                IReadOnlyList<Fahrerzuordnung> zuordnungen = await _zuordnungen.AktuelleLadenAsync(abbruch);
                IReadOnlyList<Wartungstermin> termine = await _wartungen.OffeneTermineLadenAsync(abbruch);
                _fahrerJeFahrzeug = zuordnungen
                    .GroupBy(zuordnung => zuordnung.FahrzeugId)
                    .ToDictionary(gruppe => gruppe.Key, gruppe => string.Join(", ", gruppe.Select(z => z.Fahrername)));
                _termine = termine;
                return true;
            }
            catch (Exception exception) when (exception is not UnauthorizedAccessException &&
                !(exception is OperationCanceledException && abbruch.IsCancellationRequested))
            {
                _fahrerJeFahrzeug = new Dictionary<long, string>();
                _termine = Array.Empty<Wartungstermin>();
                return false;
            }
        }

        // #189: offene Schäden (wie F08: Status nicht erledigt) nach Fahrzeug gruppiert. Ein Fehler hier soll die
        // Fahrzeugliste nicht verhindern, deshalb false statt Ausnahme. Entzogene Rechte beenden aber die Sitzung.
        private async Task<bool> SchaedenLadenAsync(CancellationToken abbruch)
        {
            try
            {
                SchadenListe liste = await _schaeden.LadenAsync(mitErledigten: false, abbruch);
                _offeneSchaeden = liste.Schaeden
                    .Where(schaden => schaden.IstOffen)
                    .GroupBy(schaden => schaden.FahrzeugId)
                    .ToDictionary(gruppe => gruppe.Key, gruppe => gruppe.ToList());
                _schaedenGekuerzt = liste.Gekuerzt;
                return true;
            }
            catch (Exception exception) when (exception is not UnauthorizedAccessException &&
                !(exception is OperationCanceledException && abbruch.IsCancellationRequested))
            {
                // Auch SchadenMigrationFehltException (Migration 022 fehlt) landet hier: F08 erklärt das ausführlich.
                _offeneSchaeden = new Dictionary<long, List<Schaden>>();
                _schaedenGekuerzt = false;
                return false;
            }
        }

        // #199: alle Dokumente mit Ablaufdatum (wie F10) nach Fahrzeug gruppiert. Ein Fehler hier soll die
        // Fahrzeugliste nicht verhindern, deshalb false statt Ausnahme. Entzogene Rechte beenden aber die Sitzung.
        private async Task<bool> DokumenteLadenAsync(CancellationToken abbruch)
        {
            try
            {
                IReadOnlyList<FuhrparkFrist> fristen = await _dokumente.FristenLadenAsync(abbruch);
                _fristenJeFahrzeug = fristen
                    .GroupBy(frist => frist.Dokument.FahrzeugId)
                    .ToDictionary(gruppe => gruppe.Key, gruppe => gruppe.Select(frist => frist.Dokument).ToList());
                return true;
            }
            catch (Exception exception) when (exception is not UnauthorizedAccessException &&
                !(exception is OperationCanceledException && abbruch.IsCancellationRequested))
            {
                // Auch FahrzeugdokumentTabelleFehltException (Migration 021 fehlt) landet hier: F07/F10 erklären das.
                _fristenJeFahrzeug = new Dictionary<long, List<Fahrzeugdokument>>();
                return false;
            }
        }

        // #199: null = nicht geladen, leere Liste = keine Dokumente mit Ablaufdatum.
        private IReadOnlyList<Fahrzeugdokument>? FristenVon(long fahrzeugId)
        {
            if (!_dokumenteGeladen)
                return null;
            return _fristenJeFahrzeug.TryGetValue(fahrzeugId, out List<Fahrzeugdokument>? dokumente)
                ? dokumente
                : Array.Empty<Fahrzeugdokument>();
        }

        // #199: Leiste „Anstehendes“. Zählt nur aktive Fahrzeuge, wie die Gesamtübersichten F10 und F08 standardmäßig.
        private void AnstehendesAnzeigen(DateOnly heute)
        {
            var aktive = _fahrzeuge.Where(fahrzeug => fahrzeug.Aktiv).Select(fahrzeug => fahrzeug.Id).ToHashSet();
            AnstehendBereich.Visibility = Visibility.Visible;

            // #196 Gesamtzahl: aktive Fahrzeuge, aufgeteilt nach Fahrzeugtyp (Reihenfolge wie im Formular), dazu inaktive.
            GesamtWert.Text = aktive.Count.ToString(CultureInfo.GetCultureInfo("de-DE"));
            GesamtEinheit.Text = aktive.Count == 1 ? "aktives Fahrzeug" : "aktive Fahrzeuge";
            List<string> reihenfolge = FahrzeugWerte.Fahrzeugtypen.ToList();
            var typen = _fahrzeuge
                .Where(fahrzeug => fahrzeug.Aktiv)
                .GroupBy(fahrzeug => fahrzeug.Fahrzeugtyp)
                .OrderBy(gruppe => reihenfolge.IndexOf(gruppe.Key) is int index && index >= 0 ? index : int.MaxValue)
                .ThenBy(gruppe => gruppe.Key, StringComparer.CurrentCultureIgnoreCase)
                .Select(gruppe => $"{gruppe.Count()} × {gruppe.Key}")
                .ToList();
            GesamtTypen.Text = typen.Count == 0 ? "Noch keine aktiven Fahrzeuge." : string.Join(" · ", typen);
            int inaktiv = _fahrzeuge.Count - aktive.Count;
            GesamtInaktiv.Text = inaktiv == 0 ? "" : inaktiv == 1 ? "Zusätzlich 1 inaktives Fahrzeug" : $"Zusätzlich {inaktiv} inaktive Fahrzeuge";
            GesamtInaktiv.Visibility = inaktiv == 0 ? Visibility.Collapsed : Visibility.Visible;

            // Dokumententermine
            if (!_dokumenteGeladen)
            {
                AnstehendKarte(DokumenteKarte, DokumentePunkt, WartungsAmpel.KeinTermin);
                DokumenteTitel.Text = "–";
                DokumenteHinweis.Text = "Die Dokumententermine konnten nicht geladen werden.";
            }
            else
            {
                var dokumente = _fristenJeFahrzeug.Where(eintrag => aktive.Contains(eintrag.Key)).SelectMany(eintrag => eintrag.Value).ToList();
                int abgelaufen = dokumente.Count(d => d.Frist(heute) == DokumentFrist.Abgelaufen);
                int bald = dokumente.Count(d => d.Frist(heute) == DokumentFrist.LaeuftBaldAb);
                AnstehendKarte(DokumenteKarte, DokumentePunkt,
                    abgelaufen > 0 ? WartungsAmpel.Ueberfaellig : bald > 0 ? WartungsAmpel.BaldFaellig : WartungsAmpel.Geplant);
                var teile = new List<string>();
                if (abgelaufen > 0)
                    teile.Add($"{abgelaufen} abgelaufen");
                if (bald > 0)
                    teile.Add(bald == 1 ? "1 läuft bald ab" : $"{bald} laufen bald ab");
                DokumenteTitel.Text = teile.Count == 0 ? "Alles aktuell" : string.Join(" · ", teile);
                Fahrzeugdokument? naechstes = dokumente
                    .Where(d => d.TageBisAblauf(heute) >= 0)
                    .OrderBy(d => d.Ablaufdatum)
                    .FirstOrDefault();
                DokumenteHinweis.Text = dokumente.Count == 0
                    ? "Noch keine Dokumente mit Ablaufdatum erfasst."
                    : naechstes?.Ablaufdatum is DateOnly datum
                        ? $"Nächster Termin: {datum.ToString("dd.MM.yyyy", CultureInfo.GetCultureInfo("de-DE"))} · " +
                          $"{naechstes.Art} ({KennzeichenVon(naechstes.FahrzeugId)})"
                        : "Keine weiteren Termine.";
            }

            // Offene Schäden
            if (!_schaedenGeladen)
            {
                AnstehendKarte(SchaedenKarte, SchaedenPunkt, WartungsAmpel.KeinTermin);
                SchaedenTitel.Text = "–";
                SchaedenHinweis.Text = "Die offenen Schäden konnten nicht geladen werden.";
            }
            else
            {
                var schaeden = _offeneSchaeden.Where(eintrag => aktive.Contains(eintrag.Key)).SelectMany(eintrag => eintrag.Value).ToList();
                int nichtFahrbereit = schaeden.Count(schaden => schaden.Zerlegen().Fahrbereit == false);
                int fahrzeuge = _offeneSchaeden.Count(eintrag => aktive.Contains(eintrag.Key) && eintrag.Value.Count > 0);
                AnstehendKarte(SchaedenKarte, SchaedenPunkt,
                    nichtFahrbereit > 0 ? WartungsAmpel.Ueberfaellig : schaeden.Count > 0 ? WartungsAmpel.BaldFaellig : WartungsAmpel.Geplant);
                SchaedenTitel.Text = schaeden.Count == 0
                    ? "Keine offenen Schäden"
                    : (schaeden.Count == 1 ? "1 offen" : $"{schaeden.Count} offen") +
                      (nichtFahrbereit > 0 ? $" · {nichtFahrbereit} nicht fahrbereit" : "");
                SchaedenHinweis.Text = schaeden.Count == 0
                    ? "Alle gemeldeten Schäden sind erledigt."
                    : (fahrzeuge == 1 ? "Betrifft 1 Fahrzeug." : $"Betrifft {fahrzeuge} Fahrzeuge.") +
                      (_schaedenGekuerzt ? " Die Zahlen sind unvollständig (sehr viele offene Schäden)." : "");
            }
        }

        // Linker Rand und Punkt in Ampelfarbe, wie die Spalten in der Tabelle.
        private static void AnstehendKarte(Border karte, Microsoft.UI.Xaml.Shapes.Ellipse punkt, WartungsAmpel ampel)
        {
            punkt.Fill = WartungsAmpelFarben.Pinsel(ampel);
            karte.BorderBrush = WartungsAmpelFarben.Pinsel(ampel);
        }

        private string KennzeichenVon(long fahrzeugId) =>
            _fahrzeuge.FirstOrDefault(fahrzeug => fahrzeug.Id == fahrzeugId)?.Kennzeichen ?? "unbekanntes Fahrzeug";

        // Zeigt die geladenen Fahrzeuge an. Inaktive nur, wenn „Inaktive anzeigen“ gewählt ist.
        // Reihenfolge: Handlungsbedarf zuerst (rot vor orange), dann nach Kennzeichen. Danach Filter und Suche.
        private void Anzeigen()
        {
            int inaktive = _fahrzeuge.Count(fahrzeug => !fahrzeug.Aktiv);
            if (inaktive == 0)
                _inaktiveAnzeigen = false;

            DateOnly heute = WartungsRegeln.Heute();
            var zeilen = _fahrzeuge
                .Where(fahrzeug => fahrzeug.Aktiv || _inaktiveAnzeigen)
                .Select(fahrzeug => new FahrzeugZeile(
                    fahrzeug,
                    _fahrerJeFahrzeug.TryGetValue(fahrzeug.Id, out string? fahrer) ? fahrer : null,
                    WartungsRegeln.DringendsterTermin(_termine.Where(termin => termin.FahrzeugId == fahrzeug.Id), heute),
                    heute,
                    _zusatzGeladen,
                    OffeneSchaedenVon(fahrzeug.Id),
                    FristenVon(fahrzeug.Id)))
                .OrderByDescending(zeile => zeile.Aktiv)
                .ThenByDescending(zeile => zeile.Prioritaet)
                .ThenBy(zeile => zeile.Kennzeichen, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            int handlungsbedarf = zeilen.Count(zeile => zeile.Aktiv && zeile.Prioritaet > 0);
            int imEinsatz = zeilen.Count(zeile => zeile.Aktiv && zeile.Status == "Im Einsatz");
            FilterAlle.Content = $"Alle ({zeilen.Count})";
            FilterHandlungsbedarf.Content = $"Handlungsbedarf ({handlungsbedarf})";
            FilterImEinsatz.Content = $"Im Einsatz ({imEinsatz})";
            FilterAlle.IsChecked = _filter == FilterArt.Alle;
            FilterHandlungsbedarf.IsChecked = _filter == FilterArt.Handlungsbedarf;
            FilterImEinsatz.IsChecked = _filter == FilterArt.ImEinsatz;

            string suche = SuchBox.Text.Trim();
            var sichtbar = zeilen
                .Where(zeile => _filter switch
                {
                    FilterArt.Handlungsbedarf => zeile.Aktiv && zeile.Prioritaet > 0,
                    FilterArt.ImEinsatz => zeile.Aktiv && zeile.Status == "Im Einsatz",
                    _ => true
                })
                .Where(zeile => suche.Length == 0 || zeile.Suchtext.Contains(suche, StringComparison.CurrentCultureIgnoreCase))
                .ToList();
            FahrzeugListe.ItemsSource = sichtbar;
            AnstehendesAnzeigen(heute);

            InaktiveButton.Visibility = inaktive > 0 ? Visibility.Visible : Visibility.Collapsed;
            InaktiveButton.Content = _inaktiveAnzeigen ? "Inaktive ausblenden" : $"Inaktive anzeigen ({inaktive})";

            LeerText.Text = _fahrzeuge.Count == 0
                ? "Noch keine Fahrzeuge angelegt. Legen Sie das erste Fahrzeug mit „+ Fahrzeug anlegen“ an."
                : zeilen.Count == 0
                    ? "Alle Fahrzeuge sind inaktiv. Mit „Inaktive anzeigen“ sehen Sie sie wieder."
                    : _filter == FilterArt.Handlungsbedarf && suche.Length == 0
                        ? "Kein Fahrzeug hat gerade Handlungsbedarf."
                        : "Kein Fahrzeug passt zu Filter und Suche.";
            LeerText.Visibility = sichtbar.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // #189: null = Schäden nicht geladen, leere Liste = keine offenen Schäden.
        private IReadOnlyList<Schaden>? OffeneSchaedenVon(long fahrzeugId)
        {
            if (!_schaedenGeladen)
                return null;
            return _offeneSchaeden.TryGetValue(fahrzeugId, out List<Schaden>? schaeden) ? schaeden : Array.Empty<Schaden>();
        }

        // Zum Beispiel „2 aktive Fahrzeuge, 1 inaktives geladen.“
        private string Zusammenfassung()
        {
            int aktive = _fahrzeuge.Count(fahrzeug => fahrzeug.Aktiv);
            int inaktive = _fahrzeuge.Count - aktive;
            string text = aktive == 1 ? "1 aktives Fahrzeug" : $"{aktive} aktive Fahrzeuge";
            if (inaktive > 0)
                text += inaktive == 1 ? ", 1 inaktives" : $", {inaktive} inaktive";
            return text + " geladen.";
        }
    }

    // Ein Eintrag der Spalte „Zustand“: nur was ansteht (Wartung, Dokumente, Schäden) oder „Alles in Ordnung“.
    // Rang 2 = rot, 1 = orange, 0 = grün/grau. Ziel ist die Ansicht, in der es erledigt wird.
    public sealed class ZustandEintrag
    {
        public ZustandEintrag(string text, WartungsAmpel ampel, string? ziel = null, object? parameter = null, string? hinweis = null)
        {
            Text = text;
            Rang = ampel switch { WartungsAmpel.Ueberfaellig => 2, WartungsAmpel.BaldFaellig => 1, _ => 0 };
            Farbe = WartungsAmpelFarben.Pinsel(ampel);
            Ziel = ziel;
            Parameter = parameter;
            Hinweis = hinweis ?? "";
            Beschreibung = ziel is null ? text : $"{text}: öffnen";
            KnopfSichtbarkeit = ziel is null ? Visibility.Collapsed : Visibility.Visible;
            AnzeigeSichtbarkeit = ziel is null ? Visibility.Visible : Visibility.Collapsed;
        }

        public string Text { get; }
        public int Rang { get; }
        public SolidColorBrush Farbe { get; }
        public string? Ziel { get; }
        public object? Parameter { get; }
        public string Hinweis { get; }
        public string Beschreibung { get; }
        public Visibility KnopfSichtbarkeit { get; }
        public Visibility AnzeigeSichtbarkeit { get; }
    }

    // Eine Tabellenzeile mit fertig formatierten Texten. Die XAML-Vorlage bindet mit {x:Bind Name} daran.
    public sealed class FahrzeugZeile
    {
        // Die App ist deutschsprachig: Datumsangaben unabhängig von der Windows-Sprache.
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        // naechsterTermin: dringendster offener Wartungstermin (null = keiner). zusatzGeladen = Fahrer/Wartung geladen.
        // offeneSchaeden bzw. fristen (Dokumente mit Ablaufdatum): null = nicht geladen, leer = keine.
        public FahrzeugZeile(Fahrzeug fahrzeug, string? fahrer, Wartungstermin? naechsterTermin, DateOnly heute, bool zusatzGeladen,
            IReadOnlyList<Schaden>? offeneSchaeden, IReadOnlyList<Fahrzeugdokument>? fristen)
        {
            Id = fahrzeug.Id;
            Aktiv = fahrzeug.Aktiv;
            Kennzeichen = fahrzeug.Kennzeichen;
            Abteilung = fahrzeug.Abteilung is null ? "" : $"Abteilung {fahrzeug.Abteilung}";
            AbteilungSichtbarkeit = fahrzeug.Abteilung is null ? Visibility.Collapsed : Visibility.Visible;
            string aufbau = fahrzeug.SolltemperaturC is decimal temperatur
                ? $"{fahrzeug.Aufbau} {temperatur.ToString("0.#", Deutsch)} °C"
                : fahrzeug.Aufbau;
            ModellZeile = $"{fahrzeug.Hersteller} {fahrzeug.Modell} · {fahrzeug.Fahrzeugtyp} · {aufbau}";
            Fahrer = fahrer is null ? (zusatzGeladen ? "Kein Fahrer zugeordnet" : "Fahrer unbekannt") : $"Fahrer: {fahrer}";
            // Bei einem inaktiven Fahrzeug zählt sein letzter Status nicht mehr.
            Status = fahrzeug.Aktiv ? fahrzeug.Status : "Inaktiv";
            Deckkraft = fahrzeug.Aktiv ? 1 : 0.55;
            AktivUmschaltenText = fahrzeug.Aktiv ? "Inaktiv setzen" : "Aktivieren";
            BearbeitenBeschreibung = $"Fahrzeug {fahrzeug.Kennzeichen} bearbeiten";
            WartungBeschreibung = $"Wartung von Fahrzeug {fahrzeug.Kennzeichen} anzeigen";
            TankvorgaengeBeschreibung = $"Tankvorgänge von Fahrzeug {fahrzeug.Kennzeichen} anzeigen";
            DokumenteBeschreibung = $"Dokumente von Fahrzeug {fahrzeug.Kennzeichen} anzeigen";
            HistorieBeschreibung = $"Historie von Fahrzeug {fahrzeug.Kennzeichen} anzeigen";
            SchaedenBeschreibung = $"Schäden an Fahrzeug {fahrzeug.Kennzeichen} anzeigen";
            MehrBeschreibung = $"Weitere Aktionen für Fahrzeug {fahrzeug.Kennzeichen}";
            AktivUmschaltenBeschreibung = fahrzeug.Aktiv
                ? $"Fahrzeug {fahrzeug.Kennzeichen} inaktiv setzen"
                : $"Fahrzeug {fahrzeug.Kennzeichen} aktivieren";
            Suchtext = $"{fahrzeug.Kennzeichen} {fahrzeug.Hersteller} {fahrzeug.Modell} {fahrzeug.Fahrzeugtyp} {fahrzeug.Aufbau} {fahrer} {fahrzeug.Abteilung}";

            var zustand = new List<ZustandEintrag>();
            bool unbekannt = false;

            // Schäden (#189): rot = nicht fahrbereit, orange = offen. Öffnet F08 mit dem Kennzeichen.
            if (offeneSchaeden is null)
                unbekannt = true;
            else if (offeneSchaeden.Count > 0)
            {
                int nichtFahrbereit = offeneSchaeden.Count(schaden => schaden.Zerlegen().Fahrbereit == false);
                string anzahl = offeneSchaeden.Count == 1 ? "1 offener Schaden" : $"{offeneSchaeden.Count} offene Schäden";
                zustand.Add(nichtFahrbereit > 0
                    ? new ZustandEintrag($"Nicht fahrbereit · {anzahl}", WartungsAmpel.Ueberfaellig, "F08", fahrzeug.Kennzeichen,
                        "Schäden in „Schäden & Mängel“ anzeigen")
                    : new ZustandEintrag(anzahl, WartungsAmpel.BaldFaellig, "F08", fahrzeug.Kennzeichen,
                        "Schäden in „Schäden & Mängel“ anzeigen"));
            }

            // Wartung (#92): nur überfällig oder bald fällig. Öffnet F04 für das Fahrzeug.
            if (!zusatzGeladen)
                unbekannt = true;
            else if (naechsterTermin is not null)
            {
                WartungsAmpel ampel = WartungsRegeln.Bewerten(naechsterTermin, heute);
                int tage = naechsterTermin.Termin.DayNumber - heute.DayNumber;
                string text = ampel switch
                {
                    WartungsAmpel.Ueberfaellig => $"{naechsterTermin.Wartungsart} überfällig",
                    WartungsAmpel.BaldFaellig when tage <= 0 => $"{naechsterTermin.Wartungsart} heute fällig",
                    WartungsAmpel.BaldFaellig when tage == 1 => $"{naechsterTermin.Wartungsart} morgen fällig",
                    WartungsAmpel.BaldFaellig when tage <= WartungsRegeln.BaldFaelligTage =>
                        $"{naechsterTermin.Wartungsart} in {tage} Tagen",
                    WartungsAmpel.BaldFaellig => $"{naechsterTermin.Wartungsart} bald fällig (Kilometer)",
                    _ => ""
                };
                if (text.Length > 0)
                    zustand.Add(new ZustandEintrag(text, ampel, "F04", fahrzeug.Id,
                        $"Termin {naechsterTermin.Termin.ToString("dd.MM.yyyy", Deutsch)} – Wartung öffnen"));
            }

            // Dokumente (#193/#199): abgelaufen = rot, läuft bald ab = orange. Öffnet F07 für das Fahrzeug.
            if (fristen is null)
                unbekannt = true;
            else
            {
                var abgelaufen = fristen.Where(d => d.Frist(heute) == DokumentFrist.Abgelaufen).OrderBy(d => d.Ablaufdatum).ToList();
                var bald = fristen.Where(d => d.Frist(heute) == DokumentFrist.LaeuftBaldAb).OrderBy(d => d.Ablaufdatum).ToList();
                if (abgelaufen.Count > 0)
                    zustand.Add(new ZustandEintrag(
                        abgelaufen.Count == 1 ? $"{abgelaufen[0].Art} abgelaufen" : $"{abgelaufen.Count} Dokumente abgelaufen",
                        WartungsAmpel.Ueberfaellig, "F07", fahrzeug.Id, "Dokumente öffnen und verlängern"));
                if (bald.Count > 0)
                    zustand.Add(new ZustandEintrag(
                        bald.Count == 1
                            ? $"{bald[0].Art}: {DokumentFristDarstellung.Text(DokumentFrist.LaeuftBaldAb, bald[0].TageBisAblauf(heute))}"
                            : $"{bald.Count} Dokumente laufen bald ab",
                        WartungsAmpel.BaldFaellig, "F07", fahrzeug.Id, "Dokumente öffnen und verlängern"));
            }

            // Dringendes zuerst. Ohne Einträge: „Alles in Ordnung“ bzw. ehrlich „unvollständig“, wenn etwas nicht geladen ist.
            zustand = zustand.OrderByDescending(eintrag => eintrag.Rang).ToList();
            if (zustand.Count == 0)
                zustand.Add(unbekannt
                    ? new ZustandEintrag("Nicht vollständig geladen", WartungsAmpel.KeinTermin)
                    : new ZustandEintrag("Alles in Ordnung", WartungsAmpel.Geplant));
            else if (unbekannt)
                zustand.Add(new ZustandEintrag("Weitere Angaben nicht geladen", WartungsAmpel.KeinTermin));
            Zustand = zustand;

            Prioritaet = zustand.Max(eintrag => eintrag.Rang);
            RandSichtbarkeit = Prioritaet > 0 ? Visibility.Visible : Visibility.Collapsed;
            RandFarbe = WartungsAmpelFarben.Pinsel(Prioritaet == 2 ? WartungsAmpel.Ueberfaellig : WartungsAmpel.BaldFaellig);
        }

        public long Id { get; }
        public bool Aktiv { get; }
        public string Kennzeichen { get; }
        public string Abteilung { get; }
        public Visibility AbteilungSichtbarkeit { get; }
        public string ModellZeile { get; }
        public string Fahrer { get; }
        public string Status { get; }
        public double Deckkraft { get; }
        public string AktivUmschaltenText { get; }
        public IReadOnlyList<ZustandEintrag> Zustand { get; }
        // 2 = mindestens ein roter Eintrag, 1 = orange, 0 = nichts zu tun. Bestimmt Reihenfolge und Filter.
        public int Prioritaet { get; }
        public SolidColorBrush RandFarbe { get; }
        public Visibility RandSichtbarkeit { get; }
        public string Suchtext { get; }
        // Für Bildschirmleser: Welches Fahrzeug ein Knopf betrifft.
        public string BearbeitenBeschreibung { get; }
        public string WartungBeschreibung { get; }
        public string TankvorgaengeBeschreibung { get; }
        public string DokumenteBeschreibung { get; }
        public string HistorieBeschreibung { get; }
        public string SchaedenBeschreibung { get; }
        public string MehrBeschreibung { get; }
        public string AktivUmschaltenBeschreibung { get; }
    }
}
