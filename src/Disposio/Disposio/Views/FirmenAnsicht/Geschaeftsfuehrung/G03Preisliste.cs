using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Disposio.Models;
using Disposio.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Disposio.Views
{
    /// <summary>
    /// G03 „Preisliste“ (US-36 #284). Versionen statt Überschreiben, damit man sieht, welche Preise wann galten:
    /// <list type="bullet">
    /// <item>Oben die Auswahl aller Versionen (gilt jetzt, geplant, früher).</item>
    /// <item>Die gültige und frühere Versionen sind nur zum Ansehen.</item>
    /// <item>„Neue Version …“ kopiert die gewählte Version in einen Entwurf, der ab einem Datum in der Zukunft gilt.
    /// Geplante Versionen lassen sich ändern oder löschen, bis sie gelten.</item>
    /// <item>Unten rechnet eine Beispielsendung mit den Werten im Formular, sodass man sofort sieht, was eine
    /// Änderung bewirkt (gleiche Rechnung wie D03: <see cref="PreisRechner"/>).</item>
    /// </list>
    /// Ändern darf nur der Inhaber/Geschäftsführer (G03). Der Kundenadmin sieht dieselbe Ansicht als K07 nur zum Lesen.
    /// Die Rechte prüft zusätzlich das <see cref="PreisRepository"/>. Nur in C# gebaut, Stile aus FirmenStil.
    /// </summary>
    public sealed class G03Preisliste : UserControl
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        private readonly FirmenAnsichtKontext _kontext;
        private readonly bool _darfAendern;
        private readonly PreisRepository _repository = new();

        private IReadOnlyList<PreislisteVersion> _versionen = Array.Empty<PreislisteVersion>();
        private DateOnly _heute = DateOnly.FromDateTime(DateTime.Now);
        private PreislisteVersion? _version;      // gewählte gespeicherte Version (null = neuer Entwurf)
        private bool _bearbeitbar;
        private bool _arbeitet;
        private bool _auswahlWirdGesetzt;

        // Oberfläche
        private readonly ComboBox _versionBox = new() { MinWidth = 340, PlaceholderText = "Version wählen" };
        private readonly Button _neuButton = new() { Content = "Neue Version …" };
        private readonly Button _loeschenButton = new() { Content = "Version löschen" };
        private readonly Button _speichernButton = new() { Content = "Speichern" };
        private readonly Button _verwerfenButton = new() { Content = "Verwerfen" };
        private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _modusText = new() { TextWrapping = TextWrapping.Wrap };
        private readonly StackPanel _inhalt = new() { Spacing = 18, Visibility = Visibility.Collapsed };

        // Kopf
        private readonly TextBox _name = new() { Header = "Name", MaxLength = 100, Width = 260 };
        private readonly CalendarDatePicker _gueltigAb = new() { Header = "Gültig ab", Width = 200 };
        private readonly NumberBox _mindestpreis = Zahl("Mindestpreis je Sendung (€)", 0, 10000, 1);
        private readonly NumberBox _volumenfaktor = Zahl("Volumenfaktor (kg je m³)", 1, 1000, 10);
        private readonly NumberBox _umwegfaktor = Zahl("Umwegfaktor Luftlinie → Straße", 1, 3, 0.05);
        private readonly NumberBox _mwst = Zahl("Mehrwertsteuer (%)", 0, 100, 1);

        // Tabellen
        private readonly StackPanel _klassenListe = new() { Spacing = 6 };
        private readonly Button _klasseHinzu = new() { Content = "+ Gewichtsklasse" };
        private readonly List<KlassenZeile> _klassen = new();
        private readonly StackPanel _zuschlagListe = new() { Spacing = 6 };
        private readonly List<ZuschlagZeile> _zuschlaege = new();

        // Beispielrechnung
        private readonly NumberBox _bspKm = Zahl("Entfernung (km)", 1, 3000, 10);
        private readonly NumberBox _bspGewicht = Zahl("Gewicht (kg)", 1, 40000, 100);
        private readonly NumberBox _bspPaletten = Zahl("Europaletten", 1, 33, 1);
        private readonly StackPanel _bspErgebnis = new() { Spacing = 4 };

        public G03Preisliste(FirmenAnsichtKontext kontext, bool darfAendern)
        {
            _kontext = kontext;
            _darfAendern = darfAendern;
            Content = Aufbauen();
            Loaded += async (_, _) => await LadenAsync(null);
        }

        // ------------------------------------------------------------------ Aufbau

        private UIElement Aufbauen()
        {
            Stil(_neuButton, "DashboardButton");
            Stil(_loeschenButton, "DashboardButton");
            Stil(_speichernButton, "PrimaryButton");
            Stil(_verwerfenButton, "DashboardButton");
            Stil(_versionBox, "FormComboBox");
            Stil(_status, "HinweisText");
            Stil(_modusText, "HinweisText");
            Stil(_name, "FormTextBox");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_versionBox, "Version der Preisliste");

            _versionBox.SelectionChanged += async (_, _) =>
            {
                if (!_auswahlWirdGesetzt && _versionBox.SelectedItem is ComboBoxItem { Tag: PreislisteVersion v })
                    await VersionAnzeigenAsync(v);
            };
            _neuButton.Click += (_, _) => NeueVersion();
            _loeschenButton.Click += async (_, _) => await LoeschenAsync();
            _speichernButton.Click += async (_, _) => await SpeichernAsync();
            _verwerfenButton.Click += async (_, _) => await LadenAsync(_version?.Id);
            _klasseHinzu.Click += (_, _) =>
            {
                decimal bis = (_klassen.Count == 0 ? 0 : _klassen.Max(z => (decimal)Wert(z.BisKg))) + 1000;
                KlasseHinzu(new PreisGewichtsklasse(bis, $"bis {bis.ToString("N0", Deutsch)} kg", 0, 0, 0));
                BeispielRechnen();
            };
            Stil(_klasseHinzu, "DashboardButton");
            _klasseHinzu.HorizontalAlignment = HorizontalAlignment.Left;

            var seite = new StackPanel { Spacing = 18 };

            // Kopfzeile: Version, Knöpfe, Status
            var leiste = new Grid { ColumnSpacing = 12 };
            leiste.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            leiste.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            leiste.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            leiste.Children.Add(_versionBox);
            var knoepfe = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            knoepfe.Children.Add(_neuButton);
            knoepfe.Children.Add(_loeschenButton);
            Grid.SetColumn(knoepfe, 2);
            leiste.Children.Add(knoepfe);
            seite.Children.Add(leiste);
            seite.Children.Add(_modusText);
            seite.Children.Add(_status);

            // Karte Allgemein
            var kopf = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 280, ItemHeight = 76 };
            foreach (FrameworkElement feld in new FrameworkElement[] { _name, _gueltigAb, _mindestpreis, _volumenfaktor, _umwegfaktor, _mwst })
            {
                feld.HorizontalAlignment = HorizontalAlignment.Left;
                feld.Margin = new Thickness(0, 0, 16, 0);
                kopf.Children.Add(feld);
            }
            _inhalt.Children.Add(Karte("Allgemein", "Gilt für jede Sendung. Alle Preise netto in Euro.", kopf));

            // Karte Gewichtsklassen
            var klassen = new StackPanel { Spacing = 8 };
            klassen.Children.Add(Kopfzeile(new[] { "bis kg", "Bezeichnung", "Grundpreis €", "Preis je km €", "Maut je km €", "" },
                KlassenZeile.Spalten));
            klassen.Children.Add(_klassenListe);
            klassen.Children.Add(_klasseHinzu);
            _inhalt.Children.Add(Karte("Grundfracht nach Gewichtsklasse",
                "Grundfracht = Grundpreis + km × Preis je km. Es zählt das frachtpflichtige Gewicht (das höhere von Gewicht und Volumengewicht).",
                klassen));

            // Karte Zuschläge
            var zuschlaege = new StackPanel { Spacing = 8 };
            zuschlaege.Children.Add(Kopfzeile(new[] { "Code", "Zuschlag", "Gilt, wenn …", "Wert", "Mindestens €" }, ZuschlagZeile.Spalten));
            zuschlaege.Children.Add(_zuschlagListe);
            _inhalt.Children.Add(Karte("Zuschläge",
                "Wann ein Zuschlag greift, ist fest an ein Feld der Sendung gebunden. Ändern lassen sich Wert und Mindestbetrag.",
                zuschlaege));

            // Karte Beispielrechnung
            _bspKm.Value = 350;
            _bspGewicht.Value = 1200;
            _bspPaletten.Value = 4;
            foreach (NumberBox box in new[] { _bspKm, _bspGewicht, _bspPaletten })
            {
                box.Width = 180;
                box.ValueChanged += (_, _) => BeispielRechnen();
            }
            var bspEingaben = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
            bspEingaben.Children.Add(_bspKm);
            bspEingaben.Children.Add(_bspGewicht);
            bspEingaben.Children.Add(_bspPaletten);
            var bsp = new StackPanel { Spacing = 12 };
            bsp.Children.Add(bspEingaben);
            bsp.Children.Add(_bspErgebnis);
            _inhalt.Children.Add(Karte("Beispielrechnung",
                "Europaletten 1,2 × 0,8 × 1,5 m, Trockengut, Priorität Normal, mit Hebebühne, Avisierung und Palettentausch, ohne Versicherung. Rechnet mit den Werten oben.",
                bsp));

            // Speichern/Verwerfen
            var unten = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            unten.Children.Add(_speichernButton);
            unten.Children.Add(_verwerfenButton);
            _inhalt.Children.Add(unten);

            seite.Children.Add(_inhalt);

            foreach (NumberBox box in new[] { _mindestpreis, _volumenfaktor, _umwegfaktor, _mwst })
                box.ValueChanged += (_, _) => BeispielRechnen();
            return seite;
        }

        // ------------------------------------------------------------------ Laden und Anzeigen

        private async Task LadenAsync(long? auswahlId)
        {
            if (_kontext.IstVorschau)
            {
                _status.Text = "In der Vorschau ohne Anmeldung werden keine Daten geladen.";
                return;
            }
            Beschaeftigt(true, "Preislisten werden geladen …");
            try
            {
                (_versionen, _heute) = await _repository.VersionenLadenAsync();
                _auswahlWirdGesetzt = true;
                _versionBox.Items.Clear();
                foreach (PreislisteVersion v in _versionen)
                    _versionBox.Items.Add(new ComboBoxItem { Content = v.Anzeige(_heute), Tag = v });
                _auswahlWirdGesetzt = false;

                if (_versionen.Count == 0)
                {
                    _inhalt.Visibility = Visibility.Collapsed;
                    Beschaeftigt(false, "Für Ihre Firma ist noch keine Preisliste hinterlegt (Migration 027 legt eine Beispiel-Preisliste an).");
                    return;
                }
                PreislisteVersion ziel = _versionen.FirstOrDefault(v => v.Id == auswahlId)
                    ?? _versionen.FirstOrDefault(v => v.IstAktuell(_heute))
                    ?? _versionen[0];
                await VersionAnzeigenAsync(ziel);
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
            }
            catch (PreislisteFehltException fehler)
            {
                Beschaeftigt(false, fehler.Message);
            }
            catch (Exception)
            {
                Beschaeftigt(false, "Die Preislisten konnten nicht geladen werden. Bitte prüfen Sie die Verbindung.");
            }
        }

        private async Task VersionAnzeigenAsync(PreislisteVersion version)
        {
            Beschaeftigt(true, "Preisliste wird geladen …");
            try
            {
                Preisliste werte = await _repository.VersionLadenAsync(version.Id);
                _version = version;
                AuswahlSetzen(version);
                FormularFuellen(version.Name, version.GueltigAb, werte);
                Modus(version.IstGeplant(_heute) && _darfAendern, version);
                _inhalt.Visibility = Visibility.Visible;
                Beschaeftigt(false, "");
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
            }
            catch (ArgumentException fehler)
            {
                Beschaeftigt(false, fehler.Message);
            }
            catch (Exception)
            {
                Beschaeftigt(false, "Die Preisliste konnte nicht geladen werden. Bitte prüfen Sie die Verbindung.");
            }
        }

        private void AuswahlSetzen(PreislisteVersion? version)
        {
            _auswahlWirdGesetzt = true;
            _versionBox.SelectedItem = version is null
                ? null
                : _versionBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is PreislisteVersion v && v.Id == version.Id);
            _auswahlWirdGesetzt = false;
        }

        private void FormularFuellen(string name, DateOnly gueltigAb, Preisliste werte)
        {
            _name.Text = name;
            _gueltigAb.Date = new DateTimeOffset(gueltigAb.ToDateTime(TimeOnly.MinValue));
            _mindestpreis.Value = (double)werte.Mindestpreis;
            _volumenfaktor.Value = (double)werte.VolumenfaktorKgJeM3;
            _umwegfaktor.Value = (double)werte.Umwegfaktor;
            _mwst.Value = (double)(werte.MwstSatz * 100);

            _klassen.Clear();
            _klassenListe.Children.Clear();
            foreach (PreisGewichtsklasse k in werte.Klassen.OrderBy(k => k.BisKg))
                KlasseHinzu(k);

            _zuschlaege.Clear();
            _zuschlagListe.Children.Clear();
            foreach (PreisZuschlag z in werte.Zuschlaege.Values.OrderBy(z => z.Code))
            {
                var zeile = new ZuschlagZeile(z, BeispielRechnen);
                _zuschlaege.Add(zeile);
                _zuschlagListe.Children.Add(zeile.Element);
            }
            BeispielRechnen();
        }

        private void KlasseHinzu(PreisGewichtsklasse k)
        {
            KlassenZeile? zeile = null;
            zeile = new KlassenZeile(k, BeispielRechnen, () =>
            {
                _klassen.Remove(zeile!);
                _klassenListe.Children.Remove(zeile!.Element);
                BeispielRechnen();
            });
            zeile.Bearbeitbar(_bearbeitbar);
            _klassen.Add(zeile);
            _klassenListe.Children.Add(zeile.Element);
        }

        // Ansehen oder bearbeiten. Bearbeiten nur für den Inhaber und nur geplante Versionen oder einen neuen Entwurf.
        private void Modus(bool bearbeitbar, PreislisteVersion? version)
        {
            _bearbeitbar = bearbeitbar;
            foreach (Control feld in new Control[] { _name, _gueltigAb, _mindestpreis, _volumenfaktor, _umwegfaktor, _mwst })
                feld.IsEnabled = bearbeitbar;
            foreach (KlassenZeile k in _klassen)
                k.Bearbeitbar(bearbeitbar);
            foreach (ZuschlagZeile z in _zuschlaege)
                z.Bearbeitbar(bearbeitbar);
            _klasseHinzu.Visibility = Sichtbar(bearbeitbar);
            _speichernButton.Visibility = Sichtbar(bearbeitbar);
            _verwerfenButton.Visibility = Sichtbar(bearbeitbar);
            _neuButton.Visibility = Sichtbar(_darfAendern);
            _loeschenButton.Visibility = Sichtbar(_darfAendern && version is not null && version.IstGeplant(_heute));

            _modusText.Text = (version, bearbeitbar) switch
            {
                (null, _) => "Neuer Entwurf: Werte anpassen, Datum wählen und speichern. Ab diesem Tag rechnet Disposio mit der neuen Liste.",
                (_, true) => "Geplante Version: Sie kann bis zum Stichtag noch geändert oder gelöscht werden.",
                _ when !_darfAendern => "Nur zum Ansehen. Preise legt die Geschäftsführung fest.",
                _ when version!.IstAktuell(_heute) => "Diese Version gilt jetzt und kann nicht mehr geändert werden. Für neue Preise „Neue Version …“ wählen.",
                _ => "Frühere Version, nur zum Ansehen. So waren die Preise in diesem Zeitraum."
            };
        }

        // Kopiert die angezeigten Werte in einen neuen Entwurf (ab morgen bzw. ab dem 1. des nächsten Monats).
        private void NeueVersion()
        {
            if (!_darfAendern || _arbeitet)
                return;
            DateOnly vorschlag = new DateOnly(_heute.Year, _heute.Month, 1).AddMonths(1);
            while (_versionen.Any(v => v.GueltigAb == vorschlag))
                vorschlag = vorschlag.AddMonths(1);
            _version = null;
            AuswahlSetzen(null);
            _name.Text = "Standard";
            _gueltigAb.Date = new DateTimeOffset(vorschlag.ToDateTime(TimeOnly.MinValue));
            Modus(true, null);
            _status.Text = "Die Werte der angezeigten Version wurden übernommen.";
            BeispielRechnen();
        }

        // ------------------------------------------------------------------ Speichern / Löschen

        private async Task SpeichernAsync()
        {
            if (!_bearbeitbar || _arbeitet)
                return;
            Preisliste werte;
            DateOnly gueltigAb;
            try
            {
                werte = FormularLesen();
                gueltigAb = _gueltigAb.Date is DateTimeOffset d
                    ? DateOnly.FromDateTime(d.Date)
                    : throw new ArgumentException("Bitte „Gültig ab“ wählen.");
                PreislisteRegeln.Pruefen(_name.Text, gueltigAb, _heute, werte);
            }
            catch (ArgumentException fehler)
            {
                _status.Text = fehler.Message;
                return;
            }

            Beschaeftigt(true, "Preisliste wird gespeichert …");
            try
            {
                long id = await _repository.SpeichernAsync(_version?.Id, _name.Text, gueltigAb, werte);
                await LadenAsync(id);
                _status.Text = $"Gespeichert. Die Preisliste gilt ab {gueltigAb.ToString("dd.MM.yyyy", Deutsch)} für neue Sendungen.";
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
            }
            catch (ArgumentException fehler)
            {
                Beschaeftigt(false, fehler.Message);
            }
            catch (Exception)
            {
                Beschaeftigt(false, "Speichern hat nicht geklappt. Bitte prüfen Sie die Verbindung und versuchen Sie es erneut.");
            }
        }

        private async Task LoeschenAsync()
        {
            if (_version is not { } version || !version.IstGeplant(_heute) || _arbeitet)
                return;
            var frage = new ContentDialog
            {
                Title = "Geplante Preisliste löschen?",
                Content = $"Die Version „{version.Name}“ ab {version.GueltigAb.ToString("dd.MM.yyyy", Deutsch)} wird gelöscht. Das lässt sich nicht rückgängig machen.",
                PrimaryButtonText = "Löschen",
                CloseButtonText = "Abbrechen",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };
            if (await frage.ShowAsync() != ContentDialogResult.Primary)
                return;

            Beschaeftigt(true, "Version wird gelöscht …");
            try
            {
                await _repository.LoeschenAsync(version.Id);
                await LadenAsync(null);
                _status.Text = "Die geplante Version wurde gelöscht.";
            }
            catch (UnauthorizedAccessException)
            {
                _kontext.ZugriffBeenden();
            }
            catch (ArgumentException fehler)
            {
                Beschaeftigt(false, fehler.Message);
            }
            catch (Exception)
            {
                Beschaeftigt(false, "Löschen hat nicht geklappt. Bitte prüfen Sie die Verbindung.");
            }
        }

        // Liest das Formular. Leere Zahlenfelder → ArgumentException.
        private Preisliste FormularLesen()
        {
            var klassen = _klassen.Select(z => z.Lesen()).ToArray();
            var zuschlaege = _zuschlaege.Select(z => z.Lesen()).ToDictionary(z => z.Code);
            return new Preisliste(_version?.Id ?? 0,
                Dezimal(_mindestpreis, "Mindestpreis"), Dezimal(_volumenfaktor, "Volumenfaktor"),
                Dezimal(_umwegfaktor, "Umwegfaktor"), Dezimal(_mwst, "Mehrwertsteuer") / 100m,
                klassen, zuschlaege);
        }

        // ------------------------------------------------------------------ Beispielrechnung

        private void BeispielRechnen()
        {
            _bspErgebnis.Children.Clear();
            try
            {
                Preisliste liste = FormularLesen();
                int paletten = (int)Math.Round(Wert(_bspPaletten));
                var sendung = new SendungEntwurf(
                    "BEISPIEL", null, null, null, "Abholung", _heute, new TimeOnly(8, 0), new TimeOnly(12, 0),
                    "Zustellung", _heute.AddDays(1).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? _heute.AddDays(3) : _heute.AddDays(1),
                    new TimeOnly(8, 0), new TimeOnly(16, 0), "", true, "Trockengut", SendungWerte.Europalette,
                    paletten, (decimal)Wert(_bspGewicht), 1.2m, 0.8m, 1.5m, null, null, 0m,
                    true, true, false, false, true, false, "Hebebühne", SendungWerte.PrioritaetStandard, SendungWerte.StatusOffen);
                PreisErgebnis p = PreisRechner.Berechnen(liste, sendung, (decimal)Wert(_bspKm), false);
                foreach (PreisPosten posten in p.Posten)
                    _bspErgebnis.Children.Add(Zeile(posten.Code == "GF" ? posten.Bezeichnung : $"{posten.Code} {posten.Bezeichnung}", posten.Betrag, false));
                if (p.MindestpreisAngewendet)
                    _bspErgebnis.Children.Add(Zeile("Mindestpreis angewendet", p.Netto - p.SummeVorMindestpreis, false));
                _bspErgebnis.Children.Add(Zeile("Preis netto", p.Netto, true));
                _bspErgebnis.Children.Add(Zeile("Preis brutto", p.Brutto, true));
            }
            catch (ArgumentException fehler)
            {
                _bspErgebnis.Children.Add(new TextBlock { Text = fehler.Message, Style = Stil("HinweisText"), TextWrapping = TextWrapping.Wrap });
            }
        }

        private static Grid Zeile(string text, decimal betrag, bool fett)
        {
            var zeile = new Grid { ColumnSpacing = 16, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
            zeile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            zeile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            var links = new TextBlock { Text = text, Style = Stil(fett ? "NormalText" : "HinweisText"), TextWrapping = TextWrapping.Wrap };
            var rechts = new TextBlock { Text = betrag.ToString("C", Deutsch), Style = Stil("NormalText"), HorizontalAlignment = HorizontalAlignment.Right };
            if (fett)
            {
                links.FontWeight = FontWeights.SemiBold;
                rechts.FontWeight = FontWeights.SemiBold;
            }
            Grid.SetColumn(rechts, 1);
            zeile.Children.Add(links);
            zeile.Children.Add(rechts);
            return zeile;
        }

        // ------------------------------------------------------------------ Zeilen der Tabellen

        private sealed class KlassenZeile
        {
            public static readonly double[] Spalten = { 110, 200, 130, 130, 130, 44 };

            public readonly NumberBox BisKg = Zahl(null, 1, 60000, 100);
            private readonly TextBox _bezeichnung = new() { MaxLength = 60 };
            private readonly NumberBox _grundpreis = Zahl(null, 0, 100000, 1);
            private readonly NumberBox _jeKm = Zahl(null, 0, 100, 0.01);
            private readonly NumberBox _maut = Zahl(null, 0, 10, 0.01);
            private readonly Button _entfernen = new() { Content = new FontIcon { Glyph = "\uE74D", FontSize = 14 }, Padding = new Thickness(8) };
            public Grid Element { get; }

            public KlassenZeile(PreisGewichtsklasse k, Action geaendert, Action entfernen)
            {
                BisKg.Value = (double)k.BisKg;
                _bezeichnung.Text = k.Bezeichnung;
                _grundpreis.Value = (double)k.Grundpreis;
                _jeKm.Value = (double)k.PreisJeKm;
                _maut.Value = (double)k.MautJeKm;
                Stil(_bezeichnung, "FormTextBox");
                Stil(_entfernen, "DashboardButton");
                ToolTipService.SetToolTip(_entfernen, "Gewichtsklasse entfernen");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_entfernen, "Gewichtsklasse entfernen");
                foreach (NumberBox box in new[] { BisKg, _grundpreis, _jeKm, _maut })
                    box.ValueChanged += (_, _) => geaendert();
                _entfernen.Click += (_, _) => entfernen();
                Element = Reihe(Spalten, BisKg, _bezeichnung, _grundpreis, _jeKm, _maut, _entfernen);
            }

            public void Bearbeitbar(bool ja)
            {
                foreach (Control c in new Control[] { BisKg, _bezeichnung, _grundpreis, _jeKm, _maut })
                    c.IsEnabled = ja;
                _entfernen.Visibility = Sichtbar(ja);
            }

            public PreisGewichtsklasse Lesen() => new(
                Dezimal(BisKg, "bis kg"), _bezeichnung.Text.Trim(), Dezimal(_grundpreis, "Grundpreis"),
                Dezimal(_jeKm, "Preis je km"), Dezimal(_maut, "Maut je km"));
        }

        private sealed class ZuschlagZeile
        {
            public static readonly double[] Spalten = { 50, 200, 280, 140, 120 };

            private readonly PreisZuschlag _zuschlag;
            private readonly NumberBox _wert;
            private readonly NumberBox _minimum = Zahl(null, 0, 10000, 1);
            public Grid Element { get; }

            public ZuschlagZeile(PreisZuschlag z, Action geaendert)
            {
                _zuschlag = z;
                // Prozent-Zuschläge in Prozent zeigen (0,08 → 8), Beträge in Euro.
                _wert = z.IstProzent ? Zahl(null, -100, 500, 1) : Zahl(null, 0, 10000, 0.5);
                _wert.Value = (double)(z.IstProzent ? z.Wert * 100 : z.Wert);
                _wert.Header = null;
                _wert.PlaceholderText = z.IstProzent ? "%" : "€";
                if (z.Mindestbetrag is decimal min)
                    _minimum.Value = (double)min;
                else
                    _minimum.Value = double.NaN;
                _minimum.PlaceholderText = "–";
                _wert.ValueChanged += (_, _) => geaendert();
                _minimum.ValueChanged += (_, _) => geaendert();

                string einheit = z.Art switch
                {
                    "prozent_grundfracht" => "% auf Grundfracht",
                    "prozent_zwischensumme" => "% auf Grundfracht + Z01–Z07",
                    "prozent_warenwert" => "% vom Warenwert",
                    "je_packstueck" => "€ je Packstück",
                    _ => "€ pauschal"
                };
                var wert = new StackPanel { Spacing = 2 };
                wert.Children.Add(_wert);
                wert.Children.Add(new TextBlock { Text = einheit, Style = Stil("HinweisText"), FontSize = 11 });

                Element = Reihe(Spalten,
                    Text(z.Code, false), Text(z.Bezeichnung, true), Text(z.Bedingung, false), wert, _minimum);
            }

            public void Bearbeitbar(bool ja)
            {
                _wert.IsEnabled = ja;
                _minimum.IsEnabled = ja;
            }

            public PreisZuschlag Lesen()
            {
                decimal wert = Dezimal(_wert, $"{_zuschlag.Code} {_zuschlag.Bezeichnung}");
                decimal? minimum = double.IsNaN(_minimum.Value) ? null : (decimal)_minimum.Value;
                return _zuschlag with { Wert = _zuschlag.IstProzent ? wert / 100m : wert, Mindestbetrag = minimum };
            }

            private static TextBlock Text(string text, bool normal) => new()
            {
                Text = text,
                Style = Stil(normal ? "NormalText" : "HinweisText"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        // ------------------------------------------------------------------ Hilfen

        private static Grid Reihe(double[] breiten, params FrameworkElement[] zellen)
        {
            var grid = new Grid { ColumnSpacing = 10 };
            foreach (double b in breiten)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(b) });
            for (int i = 0; i < zellen.Length; i++)
            {
                zellen[i].VerticalAlignment = VerticalAlignment.Center;
                if (zellen[i] is Control c and not Button)
                    c.HorizontalAlignment = HorizontalAlignment.Stretch;
                Grid.SetColumn(zellen[i], i);
                grid.Children.Add(zellen[i]);
            }
            return grid;
        }

        private static Grid Kopfzeile(string[] titel, double[] breiten) =>
            Reihe(breiten, titel.Select(t => (FrameworkElement)new TextBlock { Text = t, Style = Stil("FeldLabel") }).ToArray());

        private static Border Karte(string titel, string hinweis, UIElement inhalt)
        {
            var stapel = new StackPanel { Spacing = 12 };
            stapel.Children.Add(new TextBlock { Text = titel, Style = Stil("UeberschriftText") });
            stapel.Children.Add(new TextBlock { Text = hinweis, Style = Stil("HinweisText"), TextWrapping = TextWrapping.Wrap });
            stapel.Children.Add(new ScrollViewer
            {
                Content = inhalt,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Auto,
                VerticalScrollMode = ScrollMode.Disabled
            });
            return new Border { Style = Stil("KarteStyle"), Child = stapel };
        }

        private static NumberBox Zahl(string? header, double min, double max, double schritt) => new()
        {
            Header = header,
            Minimum = min,
            Maximum = max,
            SmallChange = schritt,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
            NumberFormatter = new Windows.Globalization.NumberFormatting.DecimalFormatter(new[] { "de-DE" }, "DE")
            {
                FractionDigits = 0,
                IsGrouped = true,
                NumberRounder = new Windows.Globalization.NumberFormatting.IncrementNumberRounder
                {
                    Increment = 0.0001,
                    RoundingAlgorithm = Windows.Globalization.NumberFormatting.RoundingAlgorithm.RoundHalfUp
                }
            },
            MinWidth = 100
        };

        private static double Wert(NumberBox box) => double.IsNaN(box.Value) ? 0 : box.Value;

        private static decimal Dezimal(NumberBox box, string feld) => double.IsNaN(box.Value)
            ? throw new ArgumentException($"Bitte „{feld}“ ausfüllen.")
            : Math.Round((decimal)box.Value, 4);

        private void Beschaeftigt(bool ja, string text)
        {
            _arbeitet = ja;
            _status.Text = text;
            _versionBox.IsEnabled = !ja;
            _neuButton.IsEnabled = !ja;
            _loeschenButton.IsEnabled = !ja;
            _speichernButton.IsEnabled = !ja;
            _verwerfenButton.IsEnabled = !ja;
        }

        private static Visibility Sichtbar(bool ja) => ja ? Visibility.Visible : Visibility.Collapsed;

        private static Style Stil(string schluessel) => (Style)Application.Current.Resources[schluessel];

        private static void Stil(FrameworkElement element, string schluessel) => element.Style = Stil(schluessel);
    }
}
