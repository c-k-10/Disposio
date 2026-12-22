using System;
using System.Collections.Generic;
using Disposio.Models;

namespace Disposio.Views
{
    /// <summary>
    /// Das bekommt jede Firmenansicht vom Rahmen (FirmenAnsicht): welche Ansicht sie ist, mit welchen
    /// Rollen gearbeitet wird, einen optionalen Startwert und die Möglichkeit, andere Ansichten zu öffnen.
    /// </summary>
    public sealed class FirmenAnsichtKontext
    {
        private readonly Action<string, object?> _oeffnen;
        private readonly Action _zugriffBeenden;
        private readonly Action? _zurueck;

        public FirmenAnsichtKontext(AnsichtInfo ansicht, IReadOnlyList<FirmenRolle> rollen, bool istVorschau,
            object? parameter, Action<string, object?> oeffnen, Action zugriffBeenden,
            Action? zurueck = null, AnsichtInfo? herkunft = null)
        {
            Ansicht = ansicht;
            Rollen = rollen;
            IstVorschau = istVorschau;
            Parameter = parameter;
            _oeffnen = oeffnen;
            _zugriffBeenden = zugriffBeenden;
            _zurueck = zurueck;
            Herkunft = herkunft;
        }

        /// <summary>
        /// Die Ansicht, aus der diese Unteransicht geöffnet wurde (zum Beispiel F10, wenn F07 dort geöffnet wurde).
        /// Null bei Menüansichten und wenn die Herkunft unbekannt ist; dann führt „Zurück“ zur Oberansicht.
        /// </summary>
        public AnsichtInfo? Herkunft { get; }

        /// <summary>Gibt es ein Ziel für „Zurück“? Ja bei jeder Unteransicht (Herkunft oder Oberansicht).</summary>
        public bool HatZurueck => Herkunft is not null || Ansicht.Oberansicht is not null;

        /// <summary>Titel des Ziels von „Zurück“, zum Beispiel „Fuhrparkübersicht“.</summary>
        public string ZurueckZiel =>
            (Herkunft ?? (Ansicht.Oberansicht is string ober ? AnsichtenKatalog.Finden(ober) : null))?.Titel
            ?? "vorherige Ansicht";

        /// <summary>
        /// Optional von der Ansicht gesetzt: false verhindert „Zurück“ im Rahmen, z. B. solange gespeichert wird.
        /// </summary>
        public Func<bool>? ZurueckErlaubt { get; set; }

        /// <summary>
        /// Geht zurück dorthin, wo man herkam (mit dem damaligen Startwert). Ohne bekannte Herkunft zur Oberansicht.
        /// </summary>
        public void Zurueck()
        {
            if (_zurueck is not null)
                _zurueck();
            else if (Ansicht.Oberansicht is string ober)
                _oeffnen(ober, null);
        }

        public AnsichtInfo Ansicht { get; }

        /// <summary>Die Rollen, mit denen die Firmenansicht gerade bedient wird.</summary>
        public IReadOnlyList<FirmenRolle> Rollen { get; }

        /// <summary>
        /// Debug-Vorschau ohne Anmeldung: Es gibt keine Firma, also werden auch keine Firmendaten geladen.
        /// Ansichten zeigen dann einen Hinweis statt einer Fehlermeldung.
        /// </summary>
        public bool IstVorschau { get; }

        /// <summary>Optionaler Startwert, zum Beispiel die Fahrzeug-Id, wenn F01 die Ansicht F02 öffnet.</summary>
        public object? Parameter { get; }

        /// <summary>Öffnet eine andere Ansicht, zum Beispiel <c>Oeffnen("F02", fahrzeugId)</c>.</summary>
        public void Oeffnen(string id, object? parameter = null) => _oeffnen(id, parameter);

        /// <summary>
        /// Aufrufen, wenn <c>AuthService.FirmenZugriffPruefenAsync</c> eine UnauthorizedAccessException wirft:
        /// Die Sitzung endet und die Anmeldung erscheint.
        /// </summary>
        public void ZugriffBeenden() => _zugriffBeenden();
    }
}
