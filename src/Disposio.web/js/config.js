// Einstellungen der Webseite. Hier stehen KEINE Geheimnisse (keine Passwörter, keine Datenbank-Zugangsdaten),
// denn alles in diesem Ordner kann jeder Besucher im Browser lesen.
const DISPOSIO_CONFIG = {
  // Download-Seite mit Zertifikat, App und Anleitung (tools/Downloadseite.html).
  // Leer = Download noch nicht verfügbar.
  downloadUrl: "https://disposio-download.netlify.app/",

  // Adresse der Neon Function, die neue Sendungen annimmt (neon-function/functions/sendung.ts).
  // Leer = Demo-Modus: Das Formular schickt nichts ab, sondern zeigt nur an, was gesendet würde.
  // Nach dem Deploy mit "neon functions get sendung" prüfen (gleiches Muster wie konto in BenutzerKontoDienst.cs).
  sendungApiUrl: "https://br-shy-darkness-b21twd96-sendung.compute.c-6.eu-central-1.aws.neon.tech/",
};
