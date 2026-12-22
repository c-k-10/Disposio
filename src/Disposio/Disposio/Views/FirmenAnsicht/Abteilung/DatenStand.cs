using System;
using System.Globalization;

namespace Disposio.Views
{
    /// <summary>
    /// Einheitlicher Text, wann Daten zuletzt aus der Datenbank geladen wurden (#218), z. B.
    /// „Zuletzt aktualisiert: heute, 09:37 Uhr“. Genutzt von L01 und L05 (und dem L05-Bericht).
    /// </summary>
    public static class DatenStand
    {
        private static readonly CultureInfo Deutsch = CultureInfo.GetCultureInfo("de-DE");

        /// <summary>„heute, 09:37 Uhr“, „gestern, 17:02 Uhr“ oder „28.11.2026, 08:15 Uhr“.</summary>
        public static string Zeitpunkt(DateTime stand)
        {
            string tag = stand.Date == DateTime.Today ? "heute"
                : stand.Date == DateTime.Today.AddDays(-1) ? "gestern"
                : stand.ToString("dd.MM.yyyy", Deutsch);
            return $"{tag}, {stand.ToString("HH:mm", Deutsch)} Uhr";
        }

        public static string Zuletzt(DateTime stand) => $"Zuletzt aktualisiert: {Zeitpunkt(stand)}";

        /// <summary>Wie lange der Stand her ist, für den Hinweis nach einem Fehler.</summary>
        public static string Alter(DateTime stand)
        {
            TimeSpan alter = DateTime.Now - stand;
            if (alter.TotalMinutes < 1)
                return "gerade eben";
            if (alter.TotalMinutes < 60)
                return $"vor {(int)alter.TotalMinutes} Min.";
            if (alter.TotalHours < 24)
                return $"vor {(int)alter.TotalHours} Std.";
            return $"vor {(int)alter.TotalDays} Tagen";
        }
    }
}
