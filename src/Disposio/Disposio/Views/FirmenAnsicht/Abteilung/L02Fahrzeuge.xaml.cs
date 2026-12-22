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
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Disposio.Views
{
    // L02 lädt die Fahrzeuge der Abteilung mit ihrem Stand am gewählten Tag (AbteilungFahrzeugRepository).
    // Kennzeichen und Status filtern danach ohne neue Abfrage; ein anderer Tag lädt neu.
    // Startwert: eine Erfolgsmeldung aus L04 (string). Datenstand (#218) und Ausfälle (#219) wie in L01.
    public sealed partial class L02Fahrzeuge : UserControl
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        private readonly FirmenAnsichtKontext _kontext;
        private readonly AbteilungFahrzeugRepository _repository = new();
        private CancellationTokenSource? _laden;
        private AbteilungFahrzeugListe? _liste;
        // Tag, für den _liste geladen wurde, und wann.
        private DateOnly _geladenerTag;
        private DateTime? _stand;

        public L02Fahrzeuge(FirmenAnsichtKontext kontext)
        {
            InitializeComponent();
            _kontext = kontext;

            foreach (string status in AbteilungFahrzeugWerte.Filter)
                StatusFilter.Items.Add(new ComboBoxItem { Content = status, Tag = status });
            StatusFilter.SelectedIndex = 0;
            DatumAuswahl.Date = new DateTimeOffset(DateTime.Today);

            if (kontext.Parameter is string meldung)
                Status(meldung);

            Loaded += async (_, _) => await LadenAsync();
            Unloaded += (_, _) => _laden?.Cancel();
        }

        private DateOnly GewaehlterTag => DatumAuswahl.Date is DateTimeOffset datum
            ? DateOnly.FromDateTime(datum.Date)
            : DateOnly.FromDateTime(DateTime.Today);

        // Anderer Tag = neue Abfrage (Touren und Wartungen hängen am Tag). Sonst nur neu filtern, aber trotzdem
        // frisch laden, damit „Filter anwenden“ immer aktuelle Daten zeigt.
        private async void FilterAnwenden_Click(object sender, RoutedEventArgs e) => await LadenAsync();

        private async void Suche_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                await LadenAsync();
            }
        }

        private void Bearbeiten_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: long fahrzeugId })
                _kontext.Oeffnen("L04", fahrzeugId);
        }

        private async Task LadenAsync()
        {
            if (_kontext.IstVorschau)
            {
                AktualisiertText.Text = "Vorschau ohne Anmeldung";
                BereichText.Text = "Vorschau ohne Anmeldung · Es werden keine Fahrzeuge geladen.";
                ListeLeer.Text = "In der Vorschau ohne Anmeldung werden keine Fahrzeuge geladen.";
                ListeLeer.Visibility = Visibility.Visible;
                return;
            }

            DateOnly tag = GewaehlterTag;
            _laden?.Cancel();
            var abbruch = new CancellationTokenSource();
            _laden = abbruch;
            LadeAnzeige.IsActive = true;
            LadeAnzeige.Visibility = Visibility.Visible;
            try
            {
                AbteilungFahrzeugListe? liste = await _repository.ListeLadenAsync(tag, abbruch.Token);
                if (abbruch.IsCancellationRequested)
                    return;

                if (liste is null)
                {
                    BereichText.Text = "Ihr Bereich: keine Abteilung zugeordnet";
                    OhneAbteilungKarte.Visibility = Visibility.Visible;
                    InhaltBereich.Visibility = Visibility.Collapsed;
                    AktualisiertText.Text = "";
                    Ausfall(null);
                    return;
                }

                if (!liste.AlleAbteilungen && liste.Abteilung is null)
                {
                    // Abteilung gibt es nicht (mehr): keine leere Liste vortäuschen (#219).
                    BereichText.Text = "Ihr Bereich: Abteilung nicht gefunden";
                    InhaltBereich.Visibility = Visibility.Collapsed;
                    AktualisiertText.Text = "";
                    Ausfall("Die Ihrem Konto zugeordnete Abteilung wurde im Unternehmen nicht gefunden. Es werden deshalb keine " +
                            "Fahrzeuge angezeigt. Bitte wenden Sie sich an Ihren Kundenadmin.", "Abteilung nicht gefunden");
                    return;
                }

                _liste = liste;
                _geladenerTag = tag;
                _stand = DateTime.Now;
                OhneAbteilungKarte.Visibility = Visibility.Collapsed;
                InhaltBereich.Visibility = Visibility.Visible;
                BereichText.Text = liste.AlleAbteilungen
                    ? "Admin-Zugang · Es werden die Fahrzeuge aller Abteilungen angezeigt. Neue Fahrzeuge legt der Fuhrparkmanager an."
                    : $"Abteilung: {liste.Abteilung} · Neue Fahrzeuge legt der Fuhrparkmanager an.";
                AktualisiertText.Text = DatenStand.Zuletzt(_stand.Value);
                Ausfall(null);
                Anzeigen();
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
                // Keine technischen Details. Eine schon geladene Liste bleibt sichtbar, aber als veraltet gekennzeichnet.
                Ausfall(_stand is DateTime stand
                    ? $"Die Fahrzeuge konnten nicht aktualisiert werden. Die Liste ist veraltet: Stand {DatenStand.Zeitpunkt(stand)} " +
                      $"({DatenStand.Alter(stand)}), Tag {_geladenerTag.ToString("dd.MM.yyyy", Deutsch)}. Bitte prüfen Sie die Verbindung " +
                      "und wählen Sie „Filter anwenden“."
                    : "Die Fahrzeuge konnten nicht geladen werden. Es wird deshalb keine Liste angezeigt. " +
                      "Bitte prüfen Sie die Verbindung und wählen Sie „Filter anwenden“.");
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

        // Filtert die geladene Liste nach Kennzeichen und Status (am geladenen Tag).
        private void Anzeigen()
        {
            if (_liste is not AbteilungFahrzeugListe liste)
                return;

            string suche = FahrzeugWerte.KennzeichenVereinheitlichen(SucheBox.Text);
            string status = (StatusFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "Alle";
            var treffer = liste.Fahrzeuge
                .Where(f => suche.Length == 0 || f.Kennzeichen.Contains(suche, StringComparison.OrdinalIgnoreCase))
                .Where(f => status == "Alle" || f.StatusAmTag == status)
                .ToList();

            FahrzeugListe.ItemsSource = treffer.Select(f => new AbteilungFahrzeugZeile(f)).ToList();
            string tagText = _geladenerTag == DateOnly.FromDateTime(DateTime.Today)
                ? "heute"
                : _geladenerTag.ToString("dd.MM.yyyy", Deutsch);
            BestandTitel.Text = $"Fahrzeugbestand · {treffer.Count} von {liste.Fahrzeuge.Count} · Stand {tagText}";

            ListeLeer.Text = liste.Fahrzeuge.Count == 0
                ? "Ihrer Abteilung sind noch keine Fahrzeuge zugeordnet. Fahrzeuge ordnet der Fuhrparkmanager zu (F02)."
                : "Kein Fahrzeug passt zu Kennzeichen und Status.";
            ListeLeer.Visibility = treffer.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            FussnoteText.Visibility = treffer.Any(f => f.KapazitaetUnvollstaendig) ? Visibility.Visible : Visibility.Collapsed;
        }

        // #219: Rote Karte oben. null = alles in Ordnung. Eine veraltete Liste wird blass.
        private void Ausfall(string? text, string titel = "Daten nicht verfügbar")
        {
            bool fehler = text is not null;
            AusfallTitel.Text = titel;
            AusfallText.Text = text ?? "";
            AusfallKarte.Visibility = fehler ? Visibility.Visible : Visibility.Collapsed;
            BestandKarte.Opacity = fehler ? 0.5 : 1;
            if (fehler && _stand is DateTime stand)
                AktualisiertText.Text = $"{DatenStand.Zuletzt(stand)} · veraltet";
            if (fehler && _liste is null)
                BestandKarte.Visibility = Visibility.Collapsed;
            else
                BestandKarte.Visibility = Visibility.Visible;
        }

        private void Status(string text)
        {
            StatusText.Text = text;
            StatusText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    // Eine Zeile im Fahrzeugbestand, schon als Text.
    public sealed class AbteilungFahrzeugZeile
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        public AbteilungFahrzeugZeile(AbteilungFahrzeug f)
        {
            Id = f.Id;
            Kennzeichen = f.Kennzeichen;
            Aufbau = $"{f.Fahrzeugtyp} · {f.Aufbau}";
            // „13,6 Ldm / 33 Plätze“, mit ¹ bei unvollständiger Kapazität (Fußnote unter der Tabelle).
            Kapazitaet = $"{f.NutzbareLademeter.ToString("0.#", Deutsch)} Ldm / {f.EpStellplaetze.ToString(Deutsch)} Plätze" +
                         (f.KapazitaetUnvollstaendig ? " ¹" : "");
            Status = f.StatusAmTag;
            StatusDetail = f.TourenAmTag.Count > 0
                ? (f.TourenAmTag.Count == 1 ? "Tour " : "Touren ") + string.Join(", ", f.TourenAmTag)
                : f.Aktiv && f.StatusAmTag != f.Status ? $"gespeichert: {f.Status}" : "";
            StatusDetailSichtbar = StatusDetail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Deckkraft = f.Aktiv ? 1 : 0.6;
            KnopfBeschreibung = $"Fahrzeug {f.Kennzeichen} bearbeiten";
        }

        public long Id { get; }
        public string Kennzeichen { get; }
        public string Aufbau { get; }
        public string Kapazitaet { get; }
        public string Status { get; }
        public string StatusDetail { get; }
        public Visibility StatusDetailSichtbar { get; }
        public double Deckkraft { get; }
        public string KnopfBeschreibung { get; }
    }
}
