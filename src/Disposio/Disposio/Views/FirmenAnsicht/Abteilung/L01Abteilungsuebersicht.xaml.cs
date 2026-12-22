using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Disposio.Models;
using Disposio.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Disposio.Views
{
    // L01 lädt alles beim Öffnen in einem Rutsch (AbteilungsuebersichtRepository) und zeigt es nur an.
    // „Aktualisieren“ lädt neu, zusätzlich lädt die Ansicht jede Minute selbst neu, solange sie offen ist (#218).
    // Oben steht immer, von wann die angezeigten Zahlen sind.
    // #219: Ein Ausfall erscheint rot oben; alte Zahlen bleiben sichtbar, aber blass und als veraltet gekennzeichnet.
    // Ohne erfolgreiches Laden gibt es gar keine Zahlen statt „0“.
    // Meldungen öffnen L03 mit der gewählten Meldung, „Fahrzeuge öffnen“ öffnet L02.
    public sealed partial class L01Abteilungsuebersicht : UserControl
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        private readonly FirmenAnsichtKontext _kontext;
        // Wie oft die offene Ansicht selbst neu lädt.
        private static readonly TimeSpan AutomatischAlle = TimeSpan.FromMinutes(1);

        private readonly AbteilungsuebersichtRepository _repository = new();
        private readonly DispatcherTimer _automatisch = new() { Interval = AutomatischAlle };
        private CancellationTokenSource? _laden;
        // Zeitpunkt der zuletzt erfolgreich geladenen Daten. null = noch nie geladen.
        private DateTime? _stand;

        public L01Abteilungsuebersicht(FirmenAnsichtKontext kontext)
        {
            InitializeComponent();
            _kontext = kontext;

            _automatisch.Tick += async (_, _) => await LadenAsync(automatisch: true);
            Loaded += async (_, _) =>
            {
                if (!_kontext.IstVorschau)
                    _automatisch.Start();
                await LadenAsync();
            };
            Unloaded += (_, _) =>
            {
                _automatisch.Stop();
                _laden?.Cancel();
            };
        }

        private async void Aktualisieren_Click(object sender, RoutedEventArgs e) => await LadenAsync();

        // L03 (= D15, auf die eigene Abteilung begrenzt) wählt die Meldung über ihren Schlüssel „Art:Id“ direkt aus.
        private void Meldung_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: AbteilungMeldungZeile zeile })
                _kontext.Oeffnen("L03", zeile.Schluessel);
        }

        private void AlleMeldungen_Click(object sender, RoutedEventArgs e) => _kontext.Oeffnen("L03");

        private void Fahrzeuge_Click(object sender, RoutedEventArgs e) => _kontext.Oeffnen("L02");

        // automatisch = vom Minuten-Timer. Läuft gerade schon ein Laden, wird dieser Durchlauf übersprungen,
        // und es erscheint kein „wird geladen“-Text, damit die Ansicht nicht jede Minute flackert.
        private async Task LadenAsync(bool automatisch = false)
        {
            if (_kontext.IstVorschau)
            {
                AktualisiertText.Text = "Vorschau ohne Anmeldung";
                Status("In der Vorschau ohne Anmeldung werden keine Daten geladen.");
                BereichText.Text = "Vorschau ohne Anmeldung · Es werden keine Abteilungsdaten geladen.";
                MeldungLeer.Visibility = Visibility.Visible;
                return;
            }

            if (automatisch && _laden is not null)
                return;

            _laden?.Cancel();
            var abbruch = new CancellationTokenSource();
            _laden = abbruch;
            LadeAnzeige.IsActive = true;
            LadeAnzeige.Visibility = Visibility.Visible;
            if (!automatisch)
                Status(_stand is null ? "Abteilungsübersicht wird geladen …" : "Wird aktualisiert …");
            try
            {
                Abteilungsuebersicht? daten = await _repository.LadenAsync(abbruch.Token);
                if (abbruch.IsCancellationRequested)
                    return;

                if (daten is null)
                {
                    // Abteilungsleiter ohne Abteilung: keine Zahlen, nur der Hinweis an den Kundenadmin.
                    BereichText.Text = "Ihr Bereich: keine Abteilung zugeordnet";
                    OhneAbteilungKarte.Visibility = Visibility.Visible;
                    InhaltBereich.Visibility = Visibility.Collapsed;
                    AktualisiertText.Text = "";
                    Status("");
                    Ausfall(null);
                    _automatisch.Stop();
                    return;
                }

                if (!daten.AlleAbteilungen && daten.Abteilung is null)
                {
                    // Die zugeordnete Abteilung gibt es in der Firma nicht (mehr). Alle Zahlen wären 0 – das wäre ein
                    // stiller Fehler. Deshalb keine Zahlen, sondern ein klarer Hinweis (#219).
                    BereichText.Text = "Ihr Bereich: Abteilung nicht gefunden";
                    InhaltBereich.Visibility = Visibility.Collapsed;
                    AktualisiertText.Text = "";
                    Status("");
                    Ausfall("Die Ihrem Konto zugeordnete Abteilung wurde im Unternehmen nicht gefunden. Es werden deshalb keine " +
                            "Zahlen angezeigt. Bitte wenden Sie sich an Ihren Kundenadmin.", "Abteilung nicht gefunden");
                    _automatisch.Stop();
                    return;
                }

                OhneAbteilungKarte.Visibility = Visibility.Collapsed;
                InhaltBereich.Visibility = Visibility.Visible;
                Anzeigen(daten);
                _stand = DateTime.Now;
                AktualisiertText.Text = $"{DatenStand.Zuletzt(_stand.Value)} · wird jede Minute automatisch aktualisiert";
                Status("");
                Ausfall(null);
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
                // Keine technischen Details anzeigen. Die zuletzt geladenen Werte bleiben sichtbar, und es steht dabei,
                // wie alt sie sind. Der Timer versucht es in einer Minute von selbst wieder.
                Status("");
                Ausfall(_stand is DateTime stand
                    ? $"Die Abteilungsübersicht konnte nicht aktualisiert werden. Die angezeigten Zahlen sind veraltet: Stand " +
                      $"{DatenStand.Zeitpunkt(stand)} ({DatenStand.Alter(stand)}). Ein neuer Versuch folgt automatisch in einer " +
                      "Minute, oder wählen Sie „Aktualisieren“."
                    : "Die Abteilungsübersicht konnte nicht geladen werden. Es werden deshalb keine Zahlen angezeigt. " +
                      "Ein neuer Versuch folgt automatisch in einer Minute, oder wählen Sie „Aktualisieren“.");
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

        // #219: Rote Karte oben. null = alles in Ordnung. Mit Daten im Hintergrund werden diese blass und „veraltet“.
        private void Ausfall(string? text, string titel = "Daten nicht verfügbar")
        {
            bool fehler = text is not null;
            AusfallTitel.Text = titel;
            AusfallText.Text = text ?? "";
            AusfallKarte.Visibility = fehler ? Visibility.Visible : Visibility.Collapsed;
            InhaltBereich.Opacity = fehler ? 0.5 : 1;
            if (fehler && _stand is DateTime stand)
                AktualisiertText.Text = $"{DatenStand.Zuletzt(stand)} · veraltet";
        }

        private void Status(string text)
        {
            StatusText.Text = text;
            StatusText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Anzeigen(Abteilungsuebersicht d)
        {
            string bereich = d.Abteilung ?? "Abteilung";
            BereichText.Text = d.AlleAbteilungen
                ? "Admin-Zugang · Es werden die Zahlen aller Abteilungen des Unternehmens angezeigt."
                : $"Ihr Bereich: {bereich} · Daten anderer Abteilungen sind ausgeblendet.";

            TourenWert.Text = d.TourenHeute.ToString(Deutsch);
            FahrzeugeWert.Text = d.FahrzeugeVerfuegbar.ToString(Deutsch);
            FahrzeugeText.Text = d.FahrzeugeVerfuegbar == 1 ? "Verfügbares Fahrzeug" : "Verfügbare Fahrzeuge";
            SchaedenWert.Text = d.SchaedenOffen.ToString(Deutsch);
            SchaedenText.Text = d.SchaedenOffen == 1 ? "Offener Schaden" : "Offene Schäden";
            TankWert.Text = d.TankbelegeOffen.ToString(Deutsch);
            TankText.Text = d.TankbelegeOffen == 1 ? "Tankbeleg zu prüfen" : "Tankbelege zu prüfen";

            MeldungListe.ItemsSource = d.Meldungen.Select(m => new AbteilungMeldungZeile(m)).ToList();
            MeldungLeer.Visibility = d.Meldungen.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            // Gibt es mehr offene Meldungen als angezeigt, führt ein Knopf zur ganzen Liste.
            AlleMeldungenKnopf.Visibility = d.SchaedenOffen + d.TankbelegeOffen > d.Meldungen.Count
                ? Visibility.Visible : Visibility.Collapsed;

            WartungKopf.Text = d.WartungenDieseWoche switch
            {
                0 => "Keine Wartung in dieser Woche",
                1 => "1 Wartung in dieser Woche",
                int n => $"{n.ToString(Deutsch)} Wartungen in dieser Woche"
            };
            string wartungHinweis = d.WartungenDieseWoche > 0 ? "Ersatzfahrzeug rechtzeitig abstimmen." : "Alle Fahrzeuge planmäßig im Einsatz.";
            if (d.WartungenUeberfaellig > 0)
                wartungHinweis += d.WartungenUeberfaellig == 1
                    ? " · 1 Termin ist überfällig."
                    : $" · {d.WartungenUeberfaellig.ToString(Deutsch)} Termine sind überfällig.";
            WartungDetail.Text = wartungHinweis;

            KapazitaetKopf.Text = d.AlleAbteilungen ? "Kapazitätsübersicht Unternehmen" : $"Kapazitätsübersicht {bereich}";
            KapazitaetDetail.Text = d.FahrzeugeAktiv == 0
                ? "Ihrer Abteilung sind noch keine aktiven Fahrzeuge zugeordnet."
                : $"{d.FahrzeugeAktiv.ToString(Deutsch)} {(d.FahrzeugeAktiv == 1 ? "Fahrzeug" : "Fahrzeuge")} · " +
                  $"{(d.NutzlastKg / 1000m).ToString("0.#", Deutsch)} t Nutzlast · " +
                  $"{d.Stellplaetze.ToString(Deutsch)} Stellplätze · " +
                  $"{d.Lademeter.ToString("0.#", Deutsch)} Lademeter";
        }
    }

    // Eine Zeile in „Aktuelle Meldungen“, z. B. „H-FC 401 · Seitentür beschädigt“ / „Gemeldet heute · Prüfung offen“.
    public sealed class AbteilungMeldungZeile
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        public AbteilungMeldungZeile(AbteilungsMeldung m)
        {
            bool tank = m.Art == MeldungWerte.ArtTank;
            string titel = tank
                ? (m.Status == "Beleg fehlt" ? "Tankbeleg fehlt" : $"Tankvorgang {m.Titel}".TrimEnd())
                : m.Titel;
            // Fehlt die Beschreibung aus der Fahrer-App, steht das ausdrücklich da (#219).
            Kopf = $"{m.Kennzeichen} · {(string.IsNullOrWhiteSpace(titel) ? "(ohne Beschreibung)" : titel)}";
            Detail = $"Gemeldet {Tag(m.Datum)} · {StatusText(m.Status)}";
            KnopfText = tank ? "Prüfen" : "Bearbeiten";
            KnopfBeschreibung = $"{KnopfText}: {Kopf}";
            Schluessel = $"{m.Art}:{m.Id}";
        }

        // Für Tag="{x:Bind Selbst}": Der Knopf kennt so seine Zeile.
        public AbteilungMeldungZeile Selbst => this;
        public string Kopf { get; }
        public string Detail { get; }
        public string KnopfText { get; }
        public string KnopfBeschreibung { get; }

        /// <summary>Schlüssel wie Meldung.Schluessel in D15, z. B. „Schaden:12“.</summary>
        public string Schluessel { get; }

        private static string StatusText(string status) => status switch
        {
            "" or MeldungWerte.StatusOffen => "Prüfung offen",
            "Rückfrage an Fahrer" => "Rückfrage erforderlich",
            _ => status
        };

        // „heute“, „gestern“ oder z. B. „am 03.11.2026“
        private static string Tag(DateOnly datum)
        {
            var heute = DateOnly.FromDateTime(DateTime.Today);
            if (datum == heute)
                return "heute";
            if (datum == heute.AddDays(-1))
                return "gestern";
            return "am " + datum.ToString("dd.MM.yyyy", Deutsch);
        }
    }
}
