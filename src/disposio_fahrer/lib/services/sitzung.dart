import 'package:flutter/foundation.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';

/// Haelt das Anmelde-Token sicher auf dem Geraet (Android Keystore)
/// und merkt sich die letzte Kennung, E-Mail und Sprache fuer den Login.
class Sitzung {
  static const _speicher = FlutterSecureStorage();

  /// true = angemeldet, false = Login zeigen, null = wird noch geladen.
  static final angemeldet = ValueNotifier<bool?>(null);

  static String? _token;
  static String? get token => _token;

  /// true = der Fahrer hat sich selbst abgemeldet (Profil). false = automatisch abgemeldet,
  /// z. B. Token abgelaufen (401): dann bleiben nicht gesendete Eintraege fuer den naechsten Login erhalten.
  static bool manuellAbgemeldet = false;

  /// true = beim letzten Login hat sich ein anderes Konto angemeldet als vorher auf diesem Geraet.
  /// Dann gehoeren alte, nicht gesendete Eintraege dem vorigen Konto und werden verworfen.
  static bool kontoGewechselt = false;

  static Future<void> laden() async {
    _token = await _speicher.read(key: 'token');
    angemeldet.value = _token != null;
  }

  /// [konto] identifiziert den Fahrer (Kennung und E-Mail), damit die Warteschlange weiss,
  /// ob sie nach einer automatischen Abmeldung demselben Fahrer gehoert.
  static Future<void> anmelden(String token, String konto) async {
    final vorher = await _speicher.read(key: 'konto');
    kontoGewechselt = vorher != null && vorher != konto;
    _token = token;
    await _speicher.write(key: 'token', value: token);
    await _speicher.write(key: 'konto', value: konto);
    angemeldet.value = true;
  }

  /// Loescht das Token. Kennung, E-Mail und Sprache bleiben fuer den naechsten Login.
  /// [manuell] = der Fahrer meldet sich selbst ab; nur dann werden nicht gesendete Eintraege geloescht.
  static Future<void> abmelden({bool manuell = false}) async {
    manuellAbgemeldet = manuell;
    _token = null;
    await _speicher.delete(key: 'token');
    if (manuell) await _speicher.delete(key: 'konto');
    angemeldet.value = false;
  }

  static Future<void> letzteEingabenMerken(String kennung, String email, String sprache) async {
    await _speicher.write(key: 'kennung', value: kennung);
    await _speicher.write(key: 'email', value: email);
    await spracheMerken(sprache);
  }

  static Future<void> spracheMerken(String sprache) => _speicher.write(key: 'sprache', value: sprache);

  static Future<String?> lesen(String schluessel) => _speicher.read(key: schluessel);
}
