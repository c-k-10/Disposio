// Team-Passwort vor der ganzen Website (Netlify Edge Function, läuft vor jeder Datei).
//
// Das Passwort steht NICHT hier, sondern nur bei Netlify als Umgebungsvariable WEBSITE_PW
// (Manage > Keys and secrets). Dieses Repository ist öffentlich.
// Fehlt das Passwort oder ist es kürzer als 12 Zeichen, bleibt die Seite zu.
// Nach einer Änderung muss die Seite neu hochgeladen werden, siehe README.md.

const MIN_LAENGE = 12;

// Vergleicht über Prüfsummen, damit die Antwortzeit nichts über das Passwort verrät.
async function gleich(a, b) {
  const summe = async (t) =>
    new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(t)));
  const [x, y] = await Promise.all([summe(a), summe(b)]);
  let unterschied = 0;
  for (let i = 0; i < x.length; i++) unterschied |= x[i] ^ y[i];
  return unterschied === 0;
}

// "Basic <base64 von name:passwort>" → passwort. Der Benutzername ist egal.
function passwortAus(header) {
  const treffer = /^Basic ([A-Za-z0-9+/=]+)$/i.exec(header ?? "");
  if (!treffer) return null;
  try {
    const bytes = Uint8Array.from(atob(treffer[1]), (z) => z.charCodeAt(0));
    const text = new TextDecoder().decode(bytes);
    const trenner = text.indexOf(":");
    return trenner < 0 ? null : text.slice(trenner + 1);
  } catch {
    return null;
  }
}

function antwort(status, text, weitere = {}) {
  return new Response(text, {
    status,
    headers: { "content-type": "text/plain; charset=utf-8", "cache-control": "no-store", ...weitere },
  });
}

export default async (request, context) => {
  const passwort = Netlify.env.get("WEBSITE_PW") ?? "";
  if (passwort.length < MIN_LAENGE) return antwort(503, "Die Website ist noch nicht freigeschaltet.");

  const eingabe = passwortAus(request.headers.get("authorization"));
  if (eingabe === null || !(await gleich(eingabe, passwort)))
    return antwort(401, "Bitte das Team-Passwort eingeben.", {
      "www-authenticate": 'Basic realm="Disposio Team", charset="UTF-8"',
    });

  return context.next();
};

// onError "fail": Stürzt die Funktion ab, kommt eine Fehlerseite und nicht die ungeschützte Website.
export const config = { path: "/*", onError: "fail" };
