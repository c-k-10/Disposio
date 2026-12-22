using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
    // L05 lädt die abgeschlossenen Touren des Zeitraums einmal (AbteilungskennzahlenRepository) und rechnet alles
    // Weitere im Modell (Abteilungskennzahlen). Ein Wechsel der Kennzahl zeichnet nur das Diagramm neu, ohne neue Abfrage.
    // #218: Oben steht immer, wann die Zahlen berechnet wurden. Wird Von/Bis danach geändert, weist ein Hinweis
    // darauf hin, dass die Anzeige noch zum alten Zeitraum gehört. Der Bericht enthält denselben Datenstand.
    // #219: Ein Ausfall erscheint rot oben; alte Zahlen bleiben sichtbar, aber blass und als veraltet gekennzeichnet.
    // Fehlende Werte sind „–“ (nie 0), und „Hinweise zur Datengrundlage“ sagt, was in den Zahlen fehlt.
    public sealed partial class L05Kennzahlen : UserControl
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        // Höchste Balkenhöhe in Pixeln. Darüber steht noch der Wert (das Diagramm ist 170 hoch).
        private const double BalkenMaximum = 130;

        private readonly FirmenAnsichtKontext _kontext;
        private readonly AbteilungskennzahlenRepository _repository = new();
        private readonly UmsatzRepository _umsatz = new();
        private readonly TextBlock[] _werte;
        private readonly Border[] _balken;
        private readonly TextBlock[] _tage;
        // Rot markierte Felder.
        private readonly HashSet<Control> _markiert = new();
        private CancellationTokenSource? _laden;
        private Abteilungskennzahlen? _daten;
        // Wann _daten geladen wurde. null = noch nie.
        private DateTime? _stand;
        private bool _speichert;

        public L05Kennzahlen(FirmenAnsichtKontext kontext)
        {
            InitializeComponent();
            _kontext = kontext;
            _werte = new[] { Wert0, Wert1, Wert2, Wert3, Wert4 };
            _balken = new[] { Balken0, Balken1, Balken2, Balken3, Balken4 };
            _tage = new[] { Tag0, Tag1, Tag2, Tag3, Tag4 };

            foreach (AbteilungsKennzahl kennzahl in Enum.GetValues<AbteilungsKennzahl>())
                KennzahlAuswahl.Items.Add(new ComboBoxItem { Content = KennzahlRechnung.Name(kennzahl), Tag = kennzahl });
            KennzahlAuswahl.SelectedIndex = 0;

            // Wie im Wireframe: vom Monatsersten bis heute.
            DateTime heute = DateTime.Today;
            VonAuswahl.Date = new DateTimeOffset(new DateTime(heute.Year, heute.Month, 1));
            BisAuswahl.Date = new DateTimeOffset(heute);
            VonAuswahl.DateChanged += (_, _) => { MarkierungEntfernen(VonAuswahl); ZeitraumHinweisAktualisieren(); };
            BisAuswahl.DateChanged += (_, _) => { MarkierungEntfernen(BisAuswahl); ZeitraumHinweisAktualisieren(); };

            Loaded += async (_, _) => await LadenAsync();
            Unloaded += (_, _) => _laden?.Cancel();
        }

        private AbteilungsKennzahl GewaehlteKennzahl =>
            (KennzahlAuswahl.SelectedItem as ComboBoxItem)?.Tag is AbteilungsKennzahl kennzahl ? kennzahl : AbteilungsKennzahl.Puenktlichkeit;

        private async void Aktualisieren_Click(object sender, RoutedEventArgs e) => await LadenAsync();

        // Nur das Diagramm hängt an der Kennzahl. Die Daten sind schon da.
        private void Kennzahl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            MarkierungEntfernen(KennzahlAuswahl);
            if (_daten is not null)
                DiagrammZeichnen(_daten);
        }

        private void ZurUebersicht_Click(object sender, RoutedEventArgs e) => _kontext.Oeffnen("L01");

        // Passen die Felder Von/Bis nicht mehr zu den angezeigten Zahlen, wird das deutlich gesagt.
        private void ZeitraumHinweisAktualisieren()
        {
            bool geaendert = _daten is Abteilungskennzahlen d &&
                (VonAuswahl.Date is not DateTimeOffset von || DateOnly.FromDateTime(von.Date) != d.Von ||
                 BisAuswahl.Date is not DateTimeOffset bis || DateOnly.FromDateTime(bis.Date) != d.Bis);
            ZeitraumGeaendertText.Visibility = geaendert ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- Laden ----

        private async Task LadenAsync()
        {
            if (_kontext.IstVorschau)
            {
                AktualisiertText.Text = "Vorschau ohne Anmeldung";
                Laden(false, "In der Vorschau ohne Anmeldung werden keine Daten geladen.");
                BereichText.Text = "Vorschau ohne Anmeldung · Es werden keine Abteilungsdaten geladen.";
                return;
            }

            if (Pruefen() is not { } zeitraum)
                return;
            var (von, bis) = zeitraum;

            _laden?.Cancel();
            var abbruch = new CancellationTokenSource();
            _laden = abbruch;
            Laden(true, "Kennzahlen werden berechnet …");
            AktualisierenKnopf.IsEnabled = false;
            try
            {
                Abteilungskennzahlen? daten = await _repository.LadenAsync(von, bis, abbruch.Token);
                if (abbruch.IsCancellationRequested)
                    return;

                if (daten is null)
                {
                    // Abteilungsleiter ohne Abteilung: keine Zahlen, nur der Hinweis an den Kundenadmin.
                    BereichText.Text = "Ihr Bereich: keine Abteilung zugeordnet";
                    OhneAbteilungKarte.Visibility = Visibility.Visible;
                    InhaltBereich.Visibility = Visibility.Collapsed;
                    Laden(false, "");
                    return;
                }

                if (!daten.AlleAbteilungen && daten.Abteilung is null)
                {
                    // Die zugeordnete Abteilung gibt es in der Firma nicht (mehr). Alle Zahlen wären leer bzw. 0 –
                    // das wäre ein stiller Fehler. Deshalb keine Zahlen, sondern ein klarer Hinweis (#219).
                    _daten = null;
                    ErgebnisBereich.Visibility = Visibility.Collapsed;
                    ExportKnopf.IsEnabled = false;
                    BereichText.Text = "Ihr Bereich: Abteilung nicht gefunden";
                    Laden(false, "");
                    Ausfall("Die Ihrem Konto zugeordnete Abteilung wurde im Unternehmen nicht gefunden. Es werden deshalb keine " +
                            "Kennzahlen angezeigt. Bitte wenden Sie sich an Ihren Kundenadmin.", "Abteilung nicht gefunden");
                    return;
                }

                _daten = daten;
                _stand = DateTime.Now;
                Anzeigen(daten);
                _ = UmsatzAnzeigenAsync(von, bis, abbruch.Token);
                AktualisiertText.Text = $"{DatenStand.Zuletzt(_stand.Value)} · Zeitraum {Datum(von)} bis {Datum(bis)}";
                ZeitraumHinweisAktualisieren();
                Ausfall(null);
                Laden(false, "");
            }
            catch (OperationCanceledException) when (abbruch.IsCancellationRequested)
            {
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
            }
            catch (ArgumentException fehler)
            {
                // Regelverstoß aus dem Repository, die Meldung ist für die Oberfläche gedacht.
                Laden(false, "");
                FehlerAnzeigen(fehler.Message);
            }
            catch (Exception)
            {
                // Keine technischen Details anzeigen. Die zuletzt geladenen Werte bleiben sichtbar, mit ihrem Stand.
                Laden(false, "");
                Ausfall(_stand is DateTime stand
                    ? $"Die Kennzahlen konnten nicht aktualisiert werden. Die angezeigten Zahlen sind veraltet: Stand " +
                      $"{DatenStand.Zeitpunkt(stand)} ({DatenStand.Alter(stand)}). Bitte prüfen Sie die Verbindung und " +
                      "wählen Sie „Auswertung aktualisieren“."
                    : "Die Kennzahlen konnten nicht geladen werden. Es werden deshalb keine Zahlen angezeigt. " +
                      "Bitte prüfen Sie die Verbindung und wählen Sie „Auswertung aktualisieren“.");
            }
            finally
            {
                if (ReferenceEquals(_laden, abbruch))
                {
                    _laden = null;
                    AktualisierenKnopf.IsEnabled = true;
                    LadeAnzeige.IsActive = false;
                    LadeAnzeige.Visibility = Visibility.Collapsed;
                }
                abbruch.Dispose();
            }
        }

        // #219: Rote Karte oben. null = alles in Ordnung. Mit Daten im Hintergrund werden diese blass und „veraltet“.
        private void Ausfall(string? text, string titel = "Daten nicht verfügbar")
        {
            bool fehler = text is not null;
            AusfallTitel.Text = titel;
            AusfallText.Text = text ?? "";
            AusfallKarte.Visibility = fehler ? Visibility.Visible : Visibility.Collapsed;
            ErgebnisBereich.Opacity = fehler && titel == "Daten nicht verfügbar" ? 0.5 : 1;
            if (fehler && _stand is DateTime stand && titel == "Daten nicht verfügbar")
                AktualisiertText.Text = $"{DatenStand.Zuletzt(stand)} · veraltet";
        }

        // Gleiche Regeln wie AbteilungskennzahlenRepository.LadenAsync, aber jeder Fehler gehört zu einem Feld.
        private (DateOnly Von, DateOnly Bis)? Pruefen()
        {
            AlleMarkierungenEntfernen();
            var fehler = new List<(Control Feld, string Meldung)>();
            DateOnly? von = VonAuswahl.Date is DateTimeOffset v ? DateOnly.FromDateTime(v.Date) : null;
            DateOnly? bis = BisAuswahl.Date is DateTimeOffset b ? DateOnly.FromDateTime(b.Date) : null;

            if (von is null)
                fehler.Add((VonAuswahl, "Bitte ein Datum für „Von“ wählen."));
            if (bis is null)
                fehler.Add((BisAuswahl, "Bitte ein Datum für „Bis“ wählen."));
            if (von is DateOnly a && bis is DateOnly z)
            {
                if (z < a)
                    fehler.Add((BisAuswahl, "„Bis“ darf nicht vor „Von“ liegen."));
                else if (z.DayNumber - a.DayNumber + 1 > AbteilungskennzahlenRepository.MaximaleTage)
                    fehler.Add((BisAuswahl, $"Bitte höchstens {AbteilungskennzahlenRepository.MaximaleTage} Tage auswerten."));
            }
            if (KennzahlAuswahl.SelectedItem is null)
                fehler.Add((KennzahlAuswahl, "Bitte eine Kennzahl wählen."));

            if (fehler.Count > 0)
            {
                FehlerMarkieren(fehler);
                return null;
            }
            return (von!.Value, bis!.Value);
        }

        // ---- Anzeigen ----

        // US-36 #287: Umsatz der Abteilung im selben Zeitraum. Ein Fehler hier lässt die Kennzahlen stehen.
        private async Task UmsatzAnzeigenAsync(DateOnly von, DateOnly bis, CancellationToken abbruch)
        {
            UmsatzAnzeige.Hinweis(UmsatzInhalt, "Umsatz wird geladen …");
            try
            {
                UmsatzAuswertung? umsatz = await _umsatz.AbteilungLadenAsync(von, bis, abbruch);
                if (abbruch.IsCancellationRequested)
                    return;
                if (umsatz is null)
                    UmsatzAnzeige.Hinweis(UmsatzInhalt, "Ohne zugeordnete Abteilung gibt es keinen Umsatz.");
                else
                    UmsatzAnzeige.Fuellen(UmsatzInhalt, umsatz);
            }
            catch (OperationCanceledException) when (abbruch.IsCancellationRequested)
            {
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
            }
            catch (UmsatzNichtVerfuegbarException fehler)
            {
                UmsatzAnzeige.Hinweis(UmsatzInhalt, fehler.Message, fehler: true);
            }
            catch (Exception)
            {
                if (!abbruch.IsCancellationRequested)
                    UmsatzAnzeige.Hinweis(UmsatzInhalt, "Der Umsatz konnte nicht geladen werden. Bitte versuchen Sie es erneut.", fehler: true);
            }
        }

        private void Anzeigen(Abteilungskennzahlen d)
        {
            OhneAbteilungKarte.Visibility = Visibility.Collapsed;
            InhaltBereich.Visibility = Visibility.Visible;
            ErgebnisBereich.Visibility = Visibility.Visible;
            BereichText.Text = d.AlleAbteilungen
                ? "Admin-Zugang · Es werden die Kennzahlen aller Abteilungen des Unternehmens angezeigt."
                : $"Ihr Bereich: {d.Abteilung ?? "Abteilung"} · Kennzahlen anderer Abteilungen sind ausgeblendet.";

            TourenWert.Text = KennzahlRechnung.Anzahl(d.AbgeschlosseneTouren);
            PuenktlichWert.Text = KennzahlRechnung.Prozent(d.Puenktlichkeit);
            AuslastungWert.Text = KennzahlRechnung.Prozent(d.Auslastung);
            VerspaetetWert.Text = d.VerspaeteteAnlieferungenText;
            VerspaetetText.Text = d.VerspaeteteAnlieferungen == 1 ? "Verspätete Anlieferung" : "Verspätete Anlieferungen";

            DiagrammZeichnen(d);

            var klassen = d.NachFahrzeugklasse();
            KlassenListe.ItemsSource = klassen.Select(k => new KlassenZeile(k)).ToList();
            KlassenLeer.Visibility = klassen.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            KlassenLuecke.Visibility = klassen.Any(k => k.Puenktlichkeit is null || k.Auslastung is null)
                ? Visibility.Visible : Visibility.Collapsed;

            IReadOnlyList<string> hinweise = d.DatenHinweise();
            DatenHinweisText.Text = string.Join("\n", hinweise.Select(h => "• " + h));
            DatenHinweisKarte.Visibility = hinweise.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            ExportKnopf.IsEnabled = true;
        }

        // Fünf Balken. Prozentwerte laufen bis 100 %, Anzahlen bis zum größten Tageswert.
        private void DiagrammZeichnen(Abteilungskennzahlen d)
        {
            AbteilungsKennzahl kennzahl = GewaehlteKennzahl;
            IReadOnlyList<KennzahlTag> tage = d.LetzteWerktage(kennzahl);
            DiagrammTitel.Text = $"{KennzahlRechnung.Name(kennzahl)} · letzte {(tage.Count == 1 ? "1 Werktag" : $"{tage.Count} Werktage")}";
            DiagrammLeer.Visibility = tage.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            DiagrammLuecke.Visibility = tage.Any(t => t.Wert is null) ? Visibility.Visible : Visibility.Collapsed;

            bool prozent = kennzahl is AbteilungsKennzahl.Puenktlichkeit or AbteilungsKennzahl.Auslastung;
            decimal groesster = tage.Select(t => t.Wert ?? 0).DefaultIfEmpty(0).Max();
            decimal skala = prozent ? Math.Max(100, groesster) : Math.Max(1, groesster);

            for (int i = 0; i < _balken.Length; i++)
            {
                if (i < tage.Count)
                {
                    KennzahlTag tag = tage[i];
                    _werte[i].Text = KennzahlRechnung.Wert(kennzahl, tag.Wert);
                    _balken[i].Height = tag.Wert is decimal wert ? (double)(wert / skala) * BalkenMaximum : 0;
                    _tage[i].Text = KennzahlRechnung.Wochentag(tag.Tag);
                    ToolTipService.SetToolTip(_balken[i], $"{tag.Tag.ToString("dddd, dd.MM.yyyy", Deutsch)}: {_werte[i].Text}");
                    _werte[i].Visibility = _tage[i].Visibility = Visibility.Visible;
                }
                else
                {
                    _balken[i].Height = 0;
                    _werte[i].Visibility = _tage[i].Visibility = Visibility.Collapsed;
                }
            }
        }

        // ---- Export ----

        private async void Exportieren_Click(object sender, RoutedEventArgs e)
        {
            // Ein Doppelklick erzeugt keine zweite Datei.
            if (_daten is not Abteilungskennzahlen daten || _stand is not DateTime stand || _speichert)
                return;

            _speichert = true;
            Laden(true, "Bericht wird erstellt …");
            try
            {
                AbteilungsKennzahl kennzahl = GewaehlteKennzahl;
                string pfad = await Task.Run(() => AbteilungskennzahlenPdf.InDownloadsSpeichern(daten, kennzahl, stand, DateTime.Now));
                // Ein früherer Bericht-Fehler ist damit erledigt; ein Datenausfall bleibt stehen.
                if (AusfallTitel.Text == "Bericht nicht gespeichert")
                    Ausfall(null);
                Laden(false, $"Gespeichert in „Downloads“: {Path.GetFileName(pfad)}");
            }
            catch (IOException)
            {
                Laden(false, "");
                Ausfall("Der Bericht konnte nicht im Ordner „Downloads“ gespeichert werden. Bitte prüfen Sie, ob der Ordner beschreibbar ist.",
                    "Bericht nicht gespeichert");
            }
            catch (Exception)
            {
                Laden(false, "");
                Ausfall("Der Bericht konnte nicht erstellt werden. Bitte versuchen Sie es erneut.", "Bericht nicht gespeichert");
            }
            finally
            {
                _speichert = false;
            }
        }

        private void Laden(bool aktiv, string text)
        {
            LadeAnzeige.IsActive = aktiv;
            LadeAnzeige.Visibility = aktiv ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = text;
            StatusText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private static string Datum(DateOnly tag) => tag.ToString("dd.MM.yyyy", Deutsch);

        // ---- Fehlerhafte Felder rot markieren (wie D03/D15) ----

        private void FehlerAnzeigen(string text)
        {
            FehlerText.Text = text;
            FehlerText.Visibility = Visibility.Visible;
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
        }

        private void MarkierungEntfernen(Control feld)
        {
            if (!_markiert.Remove(feld))
                return;
            feld.ClearValue(Control.BorderBrushProperty);
            feld.ClearValue(Control.BorderThicknessProperty);
            ToolTipService.SetToolTip(feld, null);
            if (_markiert.Count == 0)
                FehlerText.Visibility = Visibility.Collapsed;
        }

        private void AlleMarkierungenEntfernen()
        {
            foreach (Control feld in _markiert.ToList())
                MarkierungEntfernen(feld);
            FehlerText.Visibility = Visibility.Collapsed;
        }
    }

    // Eine Zeile „Ergebnis nach Fahrzeugklasse“, schon als Text.
    public sealed class KlassenZeile
    {
        public KlassenZeile(KennzahlKlasse k)
        {
            Klasse = k.Fahrzeugklasse;
            Touren = KennzahlRechnung.Anzahl(k.Touren);
            Puenktlichkeit = KennzahlRechnung.Prozent(k.Puenktlichkeit);
            Auslastung = KennzahlRechnung.Prozent(k.Auslastung);
        }

        public string Klasse { get; }
        public string Touren { get; }
        public string Puenktlichkeit { get; }
        public string Auslastung { get; }
    }
}
