using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Disposio.Models;
using Disposio.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Disposio.Views
{
    /// <summary>
    /// #195: Dialog „Dokument verlängern“, gemeinsam für F07 und F10. Fragt das neue Ablaufdatum ab (vorbelegt mit
    /// einem Jahr nach dem bisherigen bzw. nach heute, falls schon abgelaufen) und optional einen neuen Nachweis
    /// (PDF/JPG/PNG), der die bisherige Datei ersetzt. Gespeichert wird beim Klick auf „Verlängern“; Fehler bleiben
    /// im Dialog sichtbar, damit nichts verloren geht.
    /// </summary>
    public static class DokumentVerlaengernDialog
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        /// <summary>
        /// Zeigt den Dialog. Liefert das neue Ablaufdatum, wenn gespeichert wurde, sonst null (abgebrochen).
        /// </summary>
        /// <exception cref="UnauthorizedAccessException">Die Sitzung ist abgelaufen oder die Rolle fehlt.</exception>
        public static async Task<DateOnly?> ZeigenAsync(XamlRoot xamlRoot, Fahrzeugdokument dokument, string kennzeichen,
            FahrzeugdokumentRepository repository)
        {
            if (dokument.Ablaufdatum is not DateOnly bisher)
                return null;

            DateOnly heute = DateOnly.FromDateTime(DateTime.Today);
            DateOnly vorschlag = (bisher < heute ? heute : bisher).AddYears(1);
            FahrzeugdokumentDatei? neueDatei = null;
            DateOnly? gespeichert = null;
            bool zugriffVerloren = false;

            // ---- Inhalt ----
            var datumPicker = new CalendarDatePicker
            {
                Date = new DateTimeOffset(vorschlag.ToDateTime(TimeOnly.MinValue)),
                MinDate = new DateTimeOffset(heute.ToDateTime(TimeOnly.MinValue)),
                MaxDate = new DateTimeOffset(new DateTime(2100, 12, 31)),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                PlaceholderText = "Datum wählen"
            };
            AutomationPropertiesName(datumPicker, "Neu gültig bis");

            var dateiText = new TextBlock
            {
                Text = dokument.HatDatei
                    ? $"Bisher: {dokument.Dateiname}. Ohne neue Datei bleibt sie erhalten."
                    : "Bisher ist keine Datei hinterlegt.",
                TextWrapping = TextWrapping.Wrap
            };
            Stil(dateiText, "HinweisText");

            var dateiButton = new Button { Content = "Neuen Nachweis wählen …" };
            Stil(dateiButton, "DashboardButton");
            var dateiWegButton = new Button { Content = "Auswahl entfernen", Visibility = Visibility.Collapsed };
            Stil(dateiWegButton, "DashboardButton");

            var fehlerText = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            Stil(fehlerText, "FehlerText");

            var kopf = new TextBlock
            {
                Text = $"{dokument.Art} „{dokument.Nummer}“ · {kennzeichen}",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            Stil(kopf, "NormalText");
            var bisherText = new TextBlock
            {
                Text = $"Bisher gültig bis {bisher.ToString("dd.MM.yyyy", Deutsch)}" +
                       (bisher < heute ? " (abgelaufen)" : ""),
                TextWrapping = TextWrapping.Wrap
            };
            Stil(bisherText, "HinweisText");

            var datumLabel = new TextBlock { Text = "Neu gültig bis *" };
            Stil(datumLabel, "FeldLabel");
            var dateiLabel = new TextBlock { Text = "Neuer Nachweis (optional, PDF/JPG/PNG, max. 10 MB)" };
            Stil(dateiLabel, "FeldLabel");

            var inhalt = new StackPanel { Spacing = 10, MinWidth = 380 };
            inhalt.Children.Add(kopf);
            inhalt.Children.Add(bisherText);
            inhalt.Children.Add(new StackPanel { Spacing = 4, Children = { datumLabel, datumPicker } });
            inhalt.Children.Add(new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    dateiLabel,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { dateiButton, dateiWegButton } },
                    dateiText
                }
            });
            inhalt.Children.Add(fehlerText);

            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = "Dokument verlängern",
                Content = inhalt,
                PrimaryButtonText = "Verlängern",
                CloseButtonText = "Abbrechen",
                DefaultButton = ContentDialogButton.Primary
            };

            void Fehler(string? text)
            {
                fehlerText.Text = text ?? "";
                fehlerText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
                datumPicker.ClearValue(Control.BorderBrushProperty);
            }

            void DateiAnzeigen()
            {
                if (neueDatei is not null)
                {
                    dateiText.Text = dokument.HatDatei
                        ? $"Neu: {neueDatei.Name}. Ersetzt {dokument.Dateiname}."
                        : $"Neu: {neueDatei.Name}.";
                    dateiButton.Content = "Andere Datei wählen …";
                    dateiWegButton.Visibility = Visibility.Visible;
                }
                else
                {
                    dateiText.Text = dokument.HatDatei
                        ? $"Bisher: {dokument.Dateiname}. Ohne neue Datei bleibt sie erhalten."
                        : "Bisher ist keine Datei hinterlegt.";
                    dateiButton.Content = "Neuen Nachweis wählen …";
                    dateiWegButton.Visibility = Visibility.Collapsed;
                }
            }

            datumPicker.DateChanged += (_, _) => Fehler(null);
            dateiWegButton.Click += (_, _) =>
            {
                neueDatei = null;
                DateiAnzeigen();
            };
            dateiButton.Click += async (_, _) =>
            {
                Windows.Storage.StorageFile? datei;
                try
                {
                    var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                    foreach (string endung in new[] { ".pdf", ".jpg", ".jpeg", ".png" })
                        picker.FileTypeFilter.Add(endung);
                    IntPtr fenster = Win32Interop.GetWindowFromWindowId(xamlRoot.ContentIslandEnvironment.AppWindowId);
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, fenster);
                    datei = await picker.PickSingleFileAsync();
                }
                catch (Exception)
                {
                    Fehler("Die Dateiauswahl konnte nicht geöffnet werden.");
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
                    neueDatei = gewaehlt;
                    Fehler(null);
                }
                catch (ArgumentException fehler)
                {
                    Fehler($"{datei.Name}: {fehler.Message}");
                }
                catch (Exception)
                {
                    Fehler($"{datei.Name} konnte nicht gelesen werden.");
                }
                DateiAnzeigen();
            };

            // Speichern im Dialog: bei Fehlern bleibt er offen und zeigt die Meldung.
            dialog.PrimaryButtonClick += async (_, args) =>
            {
                var deferral = args.GetDeferral();
                try
                {
                    if (datumPicker.Date is not DateTimeOffset gewaehlt)
                    {
                        Fehler("Bitte das neue Ablaufdatum wählen.");
                        if (Application.Current.Resources.TryGetValue("ErrorBrush", out object rot) && rot is Microsoft.UI.Xaml.Media.Brush pinsel)
                            datumPicker.BorderBrush = pinsel;
                        args.Cancel = true;
                        return;
                    }
                    DateOnly neu = DateOnly.FromDateTime(gewaehlt.Date);
                    FahrzeugdokumentRepository.VerlaengerungPruefen(bisher, neu, DateOnly.FromDateTime(DateTime.Today));

                    dialog.IsPrimaryButtonEnabled = false;
                    dialog.PrimaryButtonText = "Wird gespeichert …";
                    await repository.VerlaengernAsync(dokument.Id, bisher, neu, neueDatei);
                    gespeichert = neu;
                }
                catch (UnauthorizedAccessException)
                {
                    zugriffVerloren = true;
                }
                catch (ArgumentException fehler)
                {
                    Fehler(fehler.Message);
                    args.Cancel = true;
                }
                catch (Exception)
                {
                    Fehler("Die Verlängerung konnte nicht gespeichert werden. Bitte prüfen Sie die Verbindung und versuchen Sie es erneut.");
                    args.Cancel = true;
                }
                finally
                {
                    dialog.IsPrimaryButtonEnabled = true;
                    dialog.PrimaryButtonText = "Verlängern";
                    deferral.Complete();
                }
            };

            await dialog.ShowAsync();
            if (zugriffVerloren)
                throw new UnauthorizedAccessException();
            return gespeichert;
        }

        private static void Stil(FrameworkElement element, string schluessel)
        {
            if (Application.Current.Resources.TryGetValue(schluessel, out object stil) && stil is Style s)
                element.Style = s;
        }

        private static void AutomationPropertiesName(DependencyObject element, string name) =>
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);
    }
}
