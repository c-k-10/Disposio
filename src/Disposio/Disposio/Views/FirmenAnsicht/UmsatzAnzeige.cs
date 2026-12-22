using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Disposio.Models;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace Disposio.Views
{
    /// <summary>
    /// Füllt die Karte „Umsatz“ in G02 und L05 (US-36 #287). Nur Summen, keine einzelnen Sendungspreise.
    /// <list type="bullet">
    /// <item>Oben: Umsatz netto (mit Veränderung zum Vorzeitraum), Sendungen mit Preis, Durchschnitt.</item>
    /// <item>Grafik A: Liniendiagramm des Umsatzes im Verlauf, gestrichelt der Vorzeitraum zum Vergleich
    /// (je Tag, Woche oder Monat, je nach Länge des Zeitraums).</item>
    /// <item>Grafik B: Ring der Umsatzanteile nach Kunde (die 4 größten, Rest „Sonstige“), Summe in der Mitte.</item>
    /// <item>Nur G02: Balken nach Abteilung.</item>
    /// </list>
    /// Gezeichnet mit Linien, Kreisbögen und Rechtecken (keine Diagramm-Bibliothek).
    /// </summary>
    internal static class UmsatzAnzeige
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        // Feste Farben für die Kundenanteile (gut lesbar in hell und dunkel), „Sonstige“ grau.
        private static readonly Color[] KundenFarben =
        {
            ColorHelper.FromArgb(255, 0x25, 0x7D, 0xE0), ColorHelper.FromArgb(255, 0xF4, 0x72, 0x30),
            ColorHelper.FromArgb(255, 0x00, 0xB8, 0x94), ColorHelper.FromArgb(255, 0xF2, 0xA6, 0x00)
        };
        private static readonly Color Grau = ColorHelper.FromArgb(255, 0x9E, 0x9E, 0x9E);

        public static void Hinweis(StackPanel ziel, string text, bool fehler = false)
        {
            ziel.Children.Clear();
            ziel.Children.Add(new TextBlock { Text = text, Style = Stil(fehler ? "FehlerText" : "HinweisText"), TextWrapping = TextWrapping.Wrap });
        }

        public static void Fuellen(StackPanel ziel, UmsatzAuswertung u)
        {
            ziel.Children.Clear();
            var kopf = new Grid { ColumnSpacing = 24 };
            for (int i = 0; i < 3; i++)
                kopf.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Kennzahl(kopf, 0, u.SummeNetto.ToString("C", Deutsch), "Umsatz netto", Veraenderung(u));
            Kennzahl(kopf, 1, u.MitPreis.ToString("N0", Deutsch), u.MitPreis == 1 ? "Sendung mit Preis" : "Sendungen mit Preis", null);
            Kennzahl(kopf, 2, u.DurchschnittNetto.ToString("C", Deutsch), "Durchschnitt je Sendung", null);
            ziel.Children.Add(kopf);

            if (u.OhnePreis > 0)
                ziel.Children.Add(new TextBlock
                {
                    Text = u.OhnePreis == 1
                        ? "1 Sendung im Zeitraum hat keinen Preis (z. B. vor Einführung der Preisliste angelegt) und fehlt in der Summe."
                        : $"{u.OhnePreis} Sendungen im Zeitraum haben keinen Preis (z. B. vor Einführung der Preisliste angelegt) und fehlen in der Summe.",
                    Style = Stil("HinweisText"),
                    TextWrapping = TextWrapping.Wrap
                });

            if (u.MitPreis == 0 && (u.Vorher?.MitPreis ?? 0) == 0)
            {
                ziel.Children.Add(new TextBlock { Text = "Im Zeitraum gibt es keine Sendungen mit Preis.", Style = Stil("HinweisText") });
                return;
            }

            LinienVergleich(ziel, u);
            if (u.MitPreis > 0)
                KundenRing(ziel, u);
            if (u.NachAbteilung.Count > 0)
                Tabelle(ziel, "Nach Abteilung", u.NachAbteilung, u.SummeNetto);
        }

        // „+8 % zum Vormonat“ (grün) bzw. „−4 % …“ (rot). Null ohne Vergleich.
        private static (string Text, bool Gut)? Veraenderung(UmsatzAuswertung u)
        {
            if (u.Vorher is not { SummeNetto: > 0 } vorher)
                return null;
            decimal prozent = (u.SummeNetto - vorher.SummeNetto) / vorher.SummeNetto;
            string zeichen = prozent >= 0 ? "+" : "−";
            return ($"{zeichen}{Math.Abs(prozent).ToString("P0", Deutsch)} zu {Name(vorher.Von, vorher.Bis)}", prozent >= 0);
        }

        private static void Kennzahl(Grid kopf, int spalte, string wert, string text, (string Text, bool Gut)? zusatz)
        {
            var stapel = new StackPanel { Spacing = 2 };
            stapel.Children.Add(new TextBlock { Text = wert, FontSize = 24, FontWeight = FontWeights.SemiBold, Style = Stil("NormalText") });
            stapel.Children.Add(new TextBlock { Text = text, Style = Stil("HinweisText") });
            if (zusatz is { } z)
                stapel.Children.Add(new TextBlock
                {
                    Text = z.Text,
                    FontSize = 12,
                    Foreground = z.Gut ? WartungsAmpelFarben.Pinsel(WartungsAmpel.Geplant) : WartungsAmpelFarben.Pinsel(WartungsAmpel.Ueberfaellig),
                    TextWrapping = TextWrapping.Wrap
                });
            Grid.SetColumn(stapel, spalte);
            kopf.Children.Add(stapel);
        }

        // „Dezember 2026“ für einen ganzen Monat, sonst „01.11.–30.11.2026“.
        private static string Name(DateOnly von, DateOnly bis) =>
            von.Day == 1 && bis == von.AddMonths(1).AddDays(-1)
                ? von.ToString("MMMM yyyy", Deutsch)
                : $"{von.ToString("dd.MM.", Deutsch)}–{bis.ToString("dd.MM.yyyy", Deutsch)}";

        // ---------------------------------------------------------------- Grafik A: Linie mit Vorzeitraum

        private const double DiagrammHoehe = 200;

        private static void LinienVergleich(StackPanel ziel, UmsatzAuswertung u)
        {
            int tage = u.Bis.DayNumber - u.Von.DayNumber + 1;
            string einheit = tage <= 31 ? "Tag" : tage <= 26 * 7 ? "Woche" : "Monat";
            List<(DateOnly Start, decimal Netto)> jetzt = Punkte(u, einheit);
            List<(DateOnly Start, decimal Netto)>? vorher = u.Vorher is { } v ? Punkte(v, einheit) : null;

            ziel.Children.Add(new TextBlock { Text = $"Umsatz netto je {einheit}", Style = Stil("FeldLabel"), Margin = new Thickness(0, 8, 0, 0) });

            // Legende über dem Diagramm: Linie = aktueller Zeitraum, gestrichelt = Vorzeitraum.
            var legende = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
            legende.Children.Add(Legende(Pinsel("AccentBrush"), false, $"{Name(u.Von, u.Bis)} · {u.SummeNetto.ToString("C", Deutsch)}"));
            if (u.Vorher is { } vor)
                legende.Children.Add(Legende(new SolidColorBrush(Grau), true, $"{Name(vor.Von, vor.Bis)} · {vor.SummeNetto.ToString("C", Deutsch)}"));
            ziel.Children.Add(legende);

            var flaeche = new Canvas { Height = DiagrammHoehe, HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties_Setzen(flaeche, $"Liniendiagramm Umsatz je {einheit}: {Name(u.Von, u.Bis)} {u.SummeNetto.ToString("C", Deutsch)}"
                + (u.Vorher is { } x ? $", zum Vergleich {Name(x.Von, x.Bis)} {x.SummeNetto.ToString("C", Deutsch)}" : ""));
            flaeche.SizeChanged += (_, e) =>
            {
                if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5)
                    LinienZeichnen(flaeche, e.NewSize.Width, jetzt, vorher, einheit);
            };
            ziel.Children.Add(flaeche);
        }

        // Werte je Tag/Woche/Monat des Zeitraums, leere Abschnitte als 0.
        private static List<(DateOnly Start, decimal Netto)> Punkte(UmsatzAuswertung u, string einheit)
        {
            var summen = u.NachTag.GroupBy(eintrag => Gruppe(eintrag.Tag, einheit))
                .ToDictionary(g => g.Key, g => g.Sum(eintrag => eintrag.Netto));
            var punkte = new List<(DateOnly, decimal)>();
            for (DateOnly zeitpunkt = Gruppe(u.Von, einheit); zeitpunkt <= u.Bis; zeitpunkt = Naechste(zeitpunkt, einheit))
                punkte.Add((zeitpunkt, summen.GetValueOrDefault(zeitpunkt)));
            return punkte;
        }

        private static DateOnly Gruppe(DateOnly tag, string einheit) => einheit switch
        {
            "Tag" => tag,
            "Woche" => tag.AddDays(-(((int)tag.DayOfWeek + 6) % 7)),
            _ => new DateOnly(tag.Year, tag.Month, 1)
        };

        private static DateOnly Naechste(DateOnly tag, string einheit) =>
            einheit switch { "Tag" => tag.AddDays(1), "Woche" => tag.AddDays(7), _ => tag.AddMonths(1) };

        private static string Beschriftung(DateOnly tag, string einheit) => einheit switch
        {
            "Tag" => tag.ToString("dd.MM.", Deutsch),
            "Woche" => $"KW {ISOWeek.GetWeekOfYear(tag.ToDateTime(TimeOnly.MinValue))}",
            _ => tag.ToString("MMM yy", Deutsch)
        };

        private static void LinienZeichnen(Canvas flaeche, double breite, List<(DateOnly Start, decimal Netto)> jetzt,
            List<(DateOnly Start, decimal Netto)>? vorher, string einheit)
        {
            flaeche.Children.Clear();
            const double links = 70, rechts = 10, oben = 8, unten = 24;
            double plotBreite = Math.Max(breite - links - rechts, 50), plotHoehe = DiagrammHoehe - oben - unten;
            int anzahl = Math.Max(jetzt.Count, vorher?.Count ?? 0);
            decimal hoechster = Math.Max(jetzt.Max(p => p.Netto), vorher?.Max(p => p.Netto) ?? 0);
            double skala = (double)SchoeneObergrenze(hoechster);

            double X(int i) => links + (anzahl <= 1 ? plotBreite / 2 : i * plotBreite / (anzahl - 1));
            double Y(decimal wert) => oben + plotHoehe - (double)wert / skala * plotHoehe;

            // Hilfslinien mit Beschriftung (0, ½, max).
            for (int k = 0; k <= 2; k++)
            {
                double wert = skala * k / 2;
                double y = oben + plotHoehe - plotHoehe * k / 2;
                flaeche.Children.Add(new Line
                {
                    X1 = links, X2 = links + plotBreite, Y1 = y, Y2 = y,
                    Stroke = Pinsel("BorderBrush"), StrokeThickness = 1
                });
                var text = new TextBlock { Text = Kurz((decimal)wert), Style = Stil("HinweisText"), FontSize = 11, Width = links - 8, TextAlignment = TextAlignment.Right };
                Canvas.SetLeft(text, 0);
                Canvas.SetTop(text, y - 8);
                flaeche.Children.Add(text);
            }

            // Vorzeitraum: grau gestrichelt, darüber der aktuelle Zeitraum in der Akzentfarbe mit Punkten.
            if (vorher is { Count: > 0 })
                flaeche.Children.Add(Linie(vorher.Select((p, i) => new Point(X(i), Y(p.Netto))), new SolidColorBrush(Grau), gestrichelt: true));
            flaeche.Children.Add(Linie(jetzt.Select((p, i) => new Point(X(i), Y(p.Netto))), Pinsel("AccentBrush"), gestrichelt: false));

            bool punkteZeigen = jetzt.Count <= 31;
            int jedeNte = anzahl <= 8 ? 1 : anzahl <= 16 ? 2 : anzahl <= 31 ? 5 : 4;
            for (int i = 0; i < jetzt.Count; i++)
            {
                (DateOnly start, decimal netto) = jetzt[i];
                string tipp = $"{Beschriftung(start, einheit)}: {netto.ToString("C", Deutsch)}";
                if (vorher is not null && i < vorher.Count)
                    tipp += $" (davor {vorher[i].Netto.ToString("C", Deutsch)})";

                if (punkteZeigen)
                {
                    var punkt = new Ellipse
                    {
                        Width = 8, Height = 8, Fill = Pinsel("AccentBrush"),
                        Stroke = Pinsel("SurfaceBrush"), StrokeThickness = 2
                    };
                    Canvas.SetLeft(punkt, X(i) - 4);
                    Canvas.SetTop(punkt, Y(netto) - 4);
                    ToolTipService.SetToolTip(punkt, tipp);
                    flaeche.Children.Add(punkt);
                }

                if (i % jedeNte == 0 || i == jetzt.Count - 1)
                {
                    var marke = new TextBlock { Text = Beschriftung(start, einheit), Style = Stil("HinweisText"), FontSize = 11 };
                    marke.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Canvas.SetLeft(marke, Math.Max(links - 10, Math.Min(X(i) - marke.DesiredSize.Width / 2, breite - marke.DesiredSize.Width)));
                    Canvas.SetTop(marke, oben + plotHoehe + 6);
                    flaeche.Children.Add(marke);
                }
            }
        }

        private static Polyline Linie(IEnumerable<Point> punkte, Brush farbe, bool gestrichelt)
        {
            var linie = new Polyline
            {
                Stroke = farbe,
                StrokeThickness = 2,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            if (gestrichelt)
                linie.StrokeDashArray = new DoubleCollection { 2, 2 };
            foreach (Point p in punkte)
                linie.Points.Add(p);
            return linie;
        }

        private static StackPanel Legende(Brush farbe, bool gestrichelt, string text)
        {
            var eintrag = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var strich = new Line { X1 = 0, X2 = 18, Y1 = 8, Y2 = 8, Stroke = farbe, StrokeThickness = 2, VerticalAlignment = VerticalAlignment.Center };
            if (gestrichelt)
                strich.StrokeDashArray = new DoubleCollection { 2, 2 };
            eintrag.Children.Add(strich);
            eintrag.Children.Add(new TextBlock { Text = text, Style = Stil("HinweisText"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            return eintrag;
        }

        // Runde Obergrenze für die Achse: 1, 2, 2,5 oder 5 × 10^n über dem höchsten Wert.
        private static decimal SchoeneObergrenze(decimal wert)
        {
            if (wert <= 0)
                return 100;
            double groessenordnung = Math.Pow(10, Math.Floor(Math.Log10((double)wert)));
            foreach (double faktor in new[] { 1, 2, 2.5, 5, 10 })
                if (faktor * groessenordnung >= (double)wert)
                    return (decimal)(faktor * groessenordnung);
            return (decimal)(10 * groessenordnung);
        }

        // ---------------------------------------------------------------- Grafik B: Ring nach Kunde

        private static void KundenRing(StackPanel ziel, UmsatzAuswertung u)
        {
            ziel.Children.Add(new TextBlock { Text = "Anteil am Umsatz nach Kunde", Style = Stil("FeldLabel"), Margin = new Thickness(0, 8, 0, 0) });

            // Die 4 größten Kunden einzeln, alles andere (auch Kunden außerhalb der Top 5) als „Sonstige“.
            var teile = u.NachKunde.Take(4).Select((k, i) => (k.Name, k.Netto, Farbe: KundenFarben[i])).ToList();
            decimal rest = u.SummeNetto - teile.Sum(t => t.Netto);
            if (rest > 0.005m)
                teile.Add(("Sonstige", rest, Grau));

            const double groesse = 170, dicke = 26;
            double radius = (groesse - dicke) / 2, mitte = groesse / 2;
            var ring = new Canvas { Width = groesse, Height = groesse };
            AutomationProperties_Setzen(ring, "Ringdiagramm Umsatz nach Kunde: " + string.Join(", ",
                teile.Select(t => $"{t.Name} {Anteil(t.Netto, u.SummeNetto)}")));

            double winkel = -90;
            foreach (var (name, netto, farbe) in teile)
            {
                double spanne = u.SummeNetto == 0 ? 0 : (double)(netto / u.SummeNetto) * 360;
                Shape stueck;
                if (spanne >= 359.9)
                {
                    stueck = new Ellipse { Width = radius * 2, Height = radius * 2, Stroke = new SolidColorBrush(farbe), StrokeThickness = dicke };
                    Canvas.SetLeft(stueck, mitte - radius);
                    Canvas.SetTop(stueck, mitte - radius);
                }
                else
                {
                    // Kleine Lücke zwischen den Stücken, damit man sie unterscheidet.
                    double luecke = spanne > 4 ? 1.2 : 0;
                    stueck = Bogen(mitte, radius, winkel + luecke, winkel + spanne - luecke, farbe, dicke);
                }
                ToolTipService.SetToolTip(stueck, $"{name}: {netto.ToString("C", Deutsch)} ({Anteil(netto, u.SummeNetto)})");
                ring.Children.Add(stueck);
                winkel += spanne;
            }

            // Summe in der Mitte.
            var summe = new StackPanel { Width = groesse, VerticalAlignment = VerticalAlignment.Center };
            summe.Children.Add(new TextBlock { Text = Kurz(u.SummeNetto), FontSize = 18, FontWeight = FontWeights.SemiBold, Style = Stil("NormalText"), HorizontalAlignment = HorizontalAlignment.Center });
            summe.Children.Add(new TextBlock { Text = "netto", Style = Stil("HinweisText"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center });
            Canvas.SetTop(summe, mitte - 22);
            ring.Children.Add(summe);

            // Legende rechts: Farbe, Kunde, Anteil, Betrag.
            var liste = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            foreach (var (name, netto, farbe) in teile)
            {
                var zeile = new Grid { ColumnSpacing = 10 };
                zeile.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                zeile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                zeile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
                zeile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                var quadrat = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(farbe), VerticalAlignment = VerticalAlignment.Center };
                zeile.Children.Add(quadrat);
                Zelle(zeile, 1, name, HorizontalAlignment.Left, true);
                Zelle(zeile, 2, Anteil(netto, u.SummeNetto), HorizontalAlignment.Right, false);
                Zelle(zeile, 3, netto.ToString("C", Deutsch), HorizontalAlignment.Right, true);
                liste.Children.Add(zeile);
            }

            var bereich = new Grid { ColumnSpacing = 28 };
            bereich.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bereich.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bereich.Children.Add(ring);
            Grid.SetColumn(liste, 1);
            bereich.Children.Add(liste);
            ziel.Children.Add(bereich);
        }

        // Kreisbogen als dicke Linie von Winkel a bis b (Grad, 0 = rechts, im Uhrzeigersinn).
        private static Path Bogen(double mitte, double radius, double a, double b, Color farbe, double dicke)
        {
            Point Punkt(double grad) => new(mitte + radius * Math.Cos(grad * Math.PI / 180), mitte + radius * Math.Sin(grad * Math.PI / 180));
            var figur = new PathFigure { StartPoint = Punkt(a), IsClosed = false, IsFilled = false };
            figur.Segments.Add(new ArcSegment
            {
                Point = Punkt(b),
                Size = new Size(radius, radius),
                IsLargeArc = b - a > 180,
                SweepDirection = SweepDirection.Clockwise
            });
            var geometrie = new PathGeometry();
            geometrie.Figures.Add(figur);
            return new Path { Data = geometrie, Stroke = new SolidColorBrush(farbe), StrokeThickness = dicke };
        }

        private static string Anteil(decimal teil, decimal summe) => (summe == 0 ? 0 : teil / summe).ToString("P0", Deutsch);

        // ---------------------------------------------------------------- Balken nach Abteilung (nur G02)

        private static void Tabelle(StackPanel ziel, string titel, IReadOnlyList<UmsatzPosten> posten, decimal summe)
        {
            ziel.Children.Add(new TextBlock { Text = titel, Style = Stil("FeldLabel"), Margin = new Thickness(0, 8, 0, 0) });
            foreach (UmsatzPosten p in posten)
            {
                var zeile = new Grid { ColumnSpacing = 16, Padding = new Thickness(0, 6, 0, 6) };
                zeile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
                zeile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                zeile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
                zeile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                decimal anteil = summe == 0 ? 0 : p.Netto / summe;
                Zelle(zeile, 0, p.Name, HorizontalAlignment.Left, true);

                var balken = new Grid { VerticalAlignment = VerticalAlignment.Center, Height = 14 };
                balken.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength((double)Math.Max(anteil, 0.002m), GridUnitType.Star) });
                balken.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength((double)Math.Max(1 - anteil, 0m), GridUnitType.Star) });
                balken.Children.Add(new Border { Background = Pinsel("AccentBrush"), CornerRadius = new CornerRadius(3) });
                ToolTipService.SetToolTip(balken, p.Sendungen == 1 ? "1 Sendung" : $"{p.Sendungen} Sendungen");
                Grid.SetColumn(balken, 1);
                zeile.Children.Add(balken);

                Zelle(zeile, 2, anteil.ToString("P0", Deutsch), HorizontalAlignment.Right, false);
                Zelle(zeile, 3, p.Netto.ToString("C", Deutsch), HorizontalAlignment.Right, true);
                ziel.Children.Add(new Border { BorderBrush = Pinsel("BorderBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Child = zeile });
            }
        }

        // ---------------------------------------------------------------- Hilfen

        private static void Zelle(Grid zeile, int spalte, string text, HorizontalAlignment ausrichtung, bool normal)
        {
            var block = new TextBlock
            {
                Text = text,
                Style = Stil(normal ? "NormalText" : "HinweisText"),
                HorizontalAlignment = ausrichtung,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(block, spalte);
            zeile.Children.Add(block);
        }

        // 1234 → „1,2 Tsd. €“, kleine Beträge ganz.
        private static string Kurz(decimal betrag) => betrag >= 1000
            ? $"{(betrag / 1000).ToString("0.#", Deutsch)} Tsd. €"
            : $"{betrag.ToString("N0", Deutsch)} €";

        private static void AutomationProperties_Setzen(UIElement element, string name) =>
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);

        private static Brush Pinsel(string schluessel) => (Brush)Application.Current.Resources[schluessel];

        private static Style Stil(string schluessel) => (Style)Application.Current.Resources[schluessel];
    }
}
