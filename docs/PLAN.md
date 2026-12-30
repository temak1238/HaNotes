# HaNotes – Plan

Home-Assistant-Add-on für Notizen, Listen, Einkaufsliste und Zähler.
Aufgaben/Kanban laufen in OpenTodo (eigener Docker-Dienst, siehe D:\Claude\OpenTodo-Docker); HaNotes konzentriert sich auf Notizen.
Anmeldung komplett über Home Assistant (Ingress), kein eigenes Login.

## Grundsätze

- **Auth:** Ingress. Der Supervisor liefert pro Anfrage `X-Remote-User-Id`, `X-Remote-User-Name`,
  `X-Remote-User-Display-Name` und `X-Ingress-Path`. Das Add-on nimmt nur Anfragen von
  `172.30.32.2` an und öffnet keinen eigenen Port.
- **Sichtbarkeit:** `panel_admin: false`, damit Nicht-Admins den Seitenleisten-Eintrag sehen.
- **Speicher:** SQLite in `/data` → automatisch in HA-Backups.
- **Live-Abgleich:** WebSocket (bzw. SignalR) über Ingress.
- **Oberfläche:** relative Pfade (Ingress-Präfix), mobil zuerst, Hell/Dunkel nach HA.
- **Technik:** ASP.NET Core (.NET 10) + SQLite, Web-Oberfläche als kleine SPA, Docker für amd64/aarch64.

## Datenmodell (grob)

- `User` – HA-Benutzer-ID, Anzeigename, zuletzt gesehen (lernt Benutzer beim ersten Aufruf).
- Freigabe pro Objekt: privat (nur Besitzer) · alle · ausgewählte Benutzer.
- **Notiz** – Typ: `text` · `list` (Abhakliste) · `shopping` (Einkaufsliste) · `counter` (Strichliste).
  Gemeinsam: Titel, Farbe, angeheftet, Labels, archiviert.
- **Zähler-Notiz** – mehrere Zähler (z. B. pro Person oder Getränk), +1/−1, Verlauf mit Wer/Wann,
  Zurücksetzen (mit Verlauf-Sicherung), optional Summe.
- **Board** – Spalten → Karten → Unteraufgaben, Fälligkeit, Zuständige, Erinnerung.

## Phasen

### 0 – Durchstich (Prototyp)
- Add-on-Repository-Struktur, lokales Add-on über `/addons` auf HA OS.
- Seite zeigt „Hallo, ‹HA-Benutzer›“ + eine speicherbare Notiz.
- Prüfen: Benutzer-Header, Companion-App, Nicht-Admin-Benutzer, Ingress-Pfade, Backup enthält DB.
- Prüfen: Darf das Add-on die HA-Benutzerliste lesen (für gezielte Freigabe)?

**Ergebnis 2026-11-29 (0.0.1):** Durchstich erfolgreich.
- Ingress-Header kommen an (Browser, Companion-App, auch bei OIDC-Anmeldung über Pocket ID):
  `X-Remote-User-Id`, `-Name`, `-Display-Name` und zusätzlich `X-Remote-User-Groups` (z. B. `system-admin`).
- Quelle ist immer `172.30.32.2`; gefälschte Header aus dem Container-Netz werden mit 403 abgewiesen.
- HA-Benutzerliste per `config/auth/list` über `ws://supervisor/core/websocket` lesbar (mit `homeassistant_api: true`).
  Sie enthält auch technische Konten (z. B. für Geräte oder Wand-Dashboards) → in den Add-on-Einstellungen
  festlegen, wer zur „Familie“ gehört bzw. welche Konten ausgeblendet werden.
- Panel-URL im Frontend: `/<slug>` (lokal: `/local_hanotes`), nicht mehr `/hassio/ingress/...`.
- Lokale Add-ons zeigen den Seitenleisten-Eintrag erst nach `ingress_panel: true` (Supervisor-API).
- Offen: Test mit einem Nicht-Admin-Konto.

### 1 – Notizen
- Text- und Listen-Notizen als Kacheln, Farben, Anheften, Labels, Suche, Archiv.
- Privat / geteilt / ausgewählte Benutzer.
- Live-Abgleich zwischen Geräten.

**Stand 2026-11-29 (0.1.1):** umgesetzt und auf der Test-VM.
- Text- und Listen-Notizen als Kacheln (angeheftet/weitere), 10 Farben, Suche, Filter Alle/Meine/Geteilt/Label/Archiv.
- Freigabe privat / Familie / bestimmte Personen; Inhalt bearbeiten dürfen alle Berechtigten,
  Freigabe ändern und löschen nur der Besitzer (Empfänger können eine persönliche Freigabe „für sich entfernen“).
- Angeheftet, Archiv und Labels je Benutzer.
- Listen: abhaken (auch direkt auf der Karte), Ziehen zum Sortieren (Maus + Touch), Erledigte einklappbar und löschbar,
  Text ↔ Liste umwandeln.
- Familie: Admin legt sie in den Einstellungen fest (Banner, solange nicht festgelegt).
- Live-Abgleich per WebSocket, Meldungen nur an Berechtigte; nach Rückkehr aus dem Hintergrund wird neu geladen.
- Design folgt dem HA-Hell/Dunkel-Modus.
- Oberfläche ohne Build-Werkzeug (ES-Module), weil kein Node.js installiert ist.
- Tests: xUnit gegen API und Server. Die Oberflächentests (Playwright mit Edge) sind seit 2026-12-30 entfernt – keinen Browser automatisiert starten.
  `dotnet test` im Repo-Stamm.
- Offen: Test mit echtem Nicht-Admin-Konto in HA, Familie in HA festlegen.

### 2 – Einkaufsliste und Zähler
- Einkaufsliste: Erledigtes nach unten, Vorschläge aus früheren Einträgen, optional Kategorien.
- Zähler (Strichliste): mehrere Zähler pro Notiz, +1/−1 mit großen Knöpfen, Verlauf, Zurücksetzen.

**Stand 2026-11-29 (0.2.0):** umgesetzt und auf der Test-VM.
- Neuer Typ „Einkaufsliste“: Gruppierung nach Ladenbereich (Reihenfolge = Weg durch den Laden),
  Startwörterbuch + gelernte Zuordnung (gilt für alle Listen), keine Duplikate (Mengenangaben wie „2x“ ignoriert),
  abgehakte Artikel werden beim erneuten Eintragen wieder offen, Vorschläge aus früheren Einträgen als Chips,
  „Einkauf abschließen“ löscht den Wagen.
- Neuer Typ „Zähler“: mehrere Zähler, große +/−-Knöpfe, +1 direkt auf der Kachel, schnelles Tippen wird gebündelt,
  Server zählt atomar (nie unter 0), Verlauf wer/wann (zusammengefasst), Zurücksetzen mit Sicherung im Verlauf.
- Typwechsel per Auswahl (Text/Liste/Einkaufsliste); Zähler nicht umwandelbar.
- Einkaufsliste/Zähler werden beim Öffnen angelegt und leer beim Schließen wieder verworfen.
- Tests: 38 (API inkl. Gleichzeitigkeit + 4 Oberflächentests).

**0.2.1 – Mengen auf der Einkaufsliste:** „4x Butter“, „4 Butter“, „Butter x4“ → Butter × 4 (Einheiten wie „500 g“
bleiben Text). −/+ je Artikel (atomar, 1 … 999), Kachel zeigt „4× Butter“. Erneut eintragen mit Menge erhöht sie,
ohne Menge nur Hinweis. Umwandeln in normale Liste schreibt „4× …“ in den Text, zurück wird es wieder gelöst.

**0.2.2 – Ladenbereiche bearbeitbar + Symbole:** Bereiche in Tabelle shop_categories (umbenennen, Symbol, neu,
löschen, umsortieren; Startwörterbuch über seed_key), einheitliche SVG-Linien-Symbole statt Emojis.

**0.2.3 – Unterpunkte (wie Google Keep):** eine Ebene, in normalen Listen. Am Griff nach rechts ziehen = einrücken,
nach links = herausholen, Tab/Shift+Tab am PC. Oberpunkt abhaken → alle Unterpunkte; alle Unterpunkte abgehakt →
Oberpunkt; Oberpunkt nimmt Unterpunkte beim Ziehen mit; Löschen löscht Unterpunkte. Text ↔ Liste über Einrückung
(zwei Leerzeichen/Tab).

**0.2.4:** Editor bleibt bei offener Tastatur bildschirmhoch in der Notizfarbe (nur Inhalt rückt hoch).

**0.3.1 – Feinschliff:** Enter im Gruppen-Menü legt die nächste Gruppe an; 🛒 öffnet die eine Haupt-Einkaufsliste
(serverseitig gesperrt gegen Doppelanlage, im Zahnrad wählbar, Ziel späterer Sprachbefehle); „Neue Liste mit dieser
Gruppierung“ im Zahnrad; Gruppieren im Entwurf rein lokal; Anmeldung/Benutzerverzeichnis hinter Schnittstellen.

### 2b – Zahnrad-Menü und eigene Gruppierungen – umgesetzt in 0.3.0
- Zahnrad für alle Familienmitglieder, aufklappbare Abschnitte: Familie (nur Admins ändern), Einkaufslisten
  (Ladenbereiche), Eigene Gruppierungen, Info.
- Eigene Gruppierungen (z. B. Packliste, Medien) mit eigenen Gruppen; „Ladenbereiche“ ist eine davon
  (mit Startwörterbuch, nicht löschbar).
- Gruppierung **pro Liste wählbar** („gruppieren nach …“), gelernte Zuordnung je Gruppierung.

### 3 – Kanban – umgesetzt in 0.4.0, in 0.5.0 wieder entfernt
Entscheidung 2026-12-19: Aufgaben laufen in OpenTodo. Migration 9 wandelt vorhandene Boards in Listen um
(Spalte = Oberpunkt, Karte = Unterpunkt, letzte Spalte = erledigt; Kartendetails entfallen).

Ursprünglicher Stand:
- Notiztyp „board“ (Freigabe, Farbe, Labels, Anheften, Live wie bei Notizen), Standardspalten
  „Zu erledigen / In Arbeit / Erledigt“; Spalten umbenennen, ergänzen, verschieben (‹ ›), löschen (Karten wandern).
- Karten: Titel, Beschreibung, Fälligkeit (heute/überfällig farbig), Zuständige aus der Familie, Unteraufgaben
  mit Fortschritt; Ziehen am Griff (auch Touch, Rand-Scroll), auf dem Handy auch per Spaltenauswahl im Kartenfenster.
- Kachel: Karten je Spalte + nächste Fälligkeit (letzte Spalte gilt als erledigt). Suche findet Karteninhalte.
- Offen für Phase 4: Erinnerung bei Fälligkeit per HA-Benachrichtigung an die Zuständigen.

Ursprünglicher Plan:
- Boards, Spalten, Karten mit Unteraufgaben, Drag & Drop (auch Touch).
- Fälligkeit, Zuständige, Freigabe wie bei Notizen.
- Listenpunkt → Karte umwandeln.

### 4 – HA-Anbindung (optional)
- Erinnerungen per `notify.mobile_app_*` über die HA-API (`homeassistant_api: true`).
- **Erledigt (0.7.0):** HA-Erweiterung `custom_components/hanotes` (Deploy-Skript kopiert sie, Neustart nur bei Änderung).
  Add-on meldet sich per Supervisor-Discovery (Host `local-hanotes`, Port 8099, eigenes Token) → HA bietet die Einrichtung an.
  Haupt-Einkaufsliste immer, weitere Listen per Zahnrad → „Sprachsteuerung“ als To-do-Entität (Name = Listenname).
  Assist: Hinzufügen/Abhaken über die eingebauten Befehle (Menge + Ladenbereich wie in HaNotes), Vorlesen über eigenen
  Intent `HaNotesListItems` + `custom_sentences/de/hanotes.yaml` (von der Erweiterung verwaltet). Endpunkte `/api/integration/*`
  nur mit Token, am Ingress vorbei.
- **Erledigt (0.8.0):** Dashboard-Karte `custom:hanotes-card` (von der Erweiterung per `add_extra_js_url` geladen, mit Editor):
  Text, Liste (Unterpunkte, nach Gruppen), Einkaufsliste (nach Ladenbereichen), Zähler (+/−), Eingabezeile, Erledigte.
  Daten per WebSocket `hanotes/subscribe` (+ `hanotes/item/*`, `hanotes/count`) über die HA-Anmeldung. Freigabe je Notiz
  im Zahnrad → „Home Assistant“ (alle Typen; To-do-Entitäten nur für Listen).
- **Erledigt (0.8.1):** Teilen-Menü der HA-App (Android + iOS, Bordmittel): Ereignis `mobile_app.share` → private Notiz
  der Person (Gerät → mobile_app-Eintrag → user_id), Label „Geteilt“, Bestätigung per `notify.mobile_app_*`.
  Nur Text/Links – Bilder/Dateien gibt die HA-App nicht weiter.
- **Erledigt (0.9.0):** Anhänge (Bilder JPEG/PNG/WebP/GIF/HEIC, PDFs; Typ per Magic Bytes, max. 25 MB, 50 je Notiz).
  Dateien unter `/data/attachments/<Notiz>/` (in HA-Backups), Tabelle `attachments` (Migration 11). Browser verkleinert
  Fotos > 2560 px / > 4 MB auf JPEG und erzeugt Vorschaubilder (480 px) – keine Bildbibliothek auf dem Server.
  Editor: Büroklammer, Raster über dem Titel, Einfügen (Strg+V) und Ziehen; Vollbild mit Blättern, PDF-Vorschau,
  Herunterladen, Löschen. Karte zeigt das erste Bild oben. Offen: Upload-Grenze des HA-Ingress mit großen Dateien
  prüfen, Anhänge in der Dashboard-Karte, PDF-Vorschau in der Android-App (WebView kann kein PDF → Herunterladen).
- **Übergang Google Home → Keep → HaNotes, nur hinzufügend – eingerichtet 2026-12-20.** Google Assistant schreibt die
  Einkaufsliste nach Google Keep; die Community-Integration „Google Keep Sync“ (watkins-matt, Marketplace, inoffiziell
  über gkeepapi mit Master-Token, den der User selbst erzeugt; Abgleich alle 15 min) macht die Keep-Liste zur To-do-Entität
  `todo.google_keep_meine_einkaufsliste`. Für neue Keep-Einträge feuert sie ein `call_service`-Ereignis
  (`todo.add_item`). Darauf reagiert die HA-Automation `automation.keep_hanotes_einkaufsliste` (id
  `hanotes_keep_uebernahme`, Modus queued): Google-Home-Anhängsel wie „… auf meine Einkaufsliste“ abschneiden,
  `todo.add_item` auf `todo.hanotes_einkaufsliste` (Menge/Gruppe/Dubletten wie bei Assist), danach `todo.remove_item` in
  Keep. Kein Code in HaNotes nötig. Einträge, die schon vor der Automation in Keep standen, bleiben dort.

### 4b – Sync nach OpenTodo – umgesetzt in 0.6.0
- REST-API (`/api/v1`, Bearer-Token Bereich „full“), läuft im HaNotes-Server: alle N Stunden (1–24, Standard 2; seit 0.6.1)
  (`SyncScheduler`) und „Jetzt synchronisieren“. Kein MCP-Umweg.
- Zahnrad → „Sync mit OpenTodo“ (nur Admins): Adresse, Token (wird nie an Browser zurückgegeben), Uhrzeit,
  täglich an/aus, Verbindung testen, Protokoll der letzten Läufe.
- Je Liste/Einkaufsliste: übertragen an/aus, Ziel-Projekt (gewählt / gleichnamig / neu), aufräumen an/aus,
  Fälligkeit „in N Tagen um HH:mm“ (mit Uhrzeit auch Erinnerung). Seit 0.6.1: Abschnitte im Projekt kommen aus HaNotes
  (je Gruppe ein Abschnitt, Name + Reihenfolge, auch leere; vorhandene passende werden übernommen und umbenannt, fremde bleiben).
- Richtung HA → OpenTodo; Erledigt-Status in beide Richtungen (wer sich seit dem letzten Lauf geändert hat, gewinnt;
  beide → erledigt). In OpenTodo gelöschte Aufgabe → Eintrag erledigt. Mengen im Titel („4× Butter“), Änderung zieht nach.
- Dubletten: Zuordnung Eintrag ↔ Aufgabe (`sync_items`) + `Idempotency-Key`. Aufräumen nur nach bestätigter Anlage.
- Live-Test 2026-12-19 gegen OpenTodo 1.24 mit Testprojekt (danach archiviert, Aufgaben im Papierkorb).

### 5 – Eigenständige Docker-Version mit Pocket ID (später, im Aufbau schon berücksichtigt)

Ziel: dasselbe Image läuft auch ohne Home Assistant, Anmeldung über den eigenen OIDC-Anbieter (Pocket ID).

**Schon vorbereitet (ab 0.3.1):**
- Anmeldung hinter `IAuthProvider` (heute `IngressAuthProvider`), Benutzerverzeichnis hinter `IUserDirectory`
  (heute `HaUserDirectory`); alles andere (Notizen, Freigaben, Familie, Live-Abgleich) kennt nur diese Schnittstellen.
- Oberfläche nutzt ausschließlich relative Pfade → läuft unter Ingress-Präfix wie unter eigener Domain.
- Daten in einer SQLite-Datei, Pfad per `HANOTES_DB`; Adresse per `HANOTES_URLS`.
- Zustandsändernde Aufrufe senden immer `X-Client-Id` (eigener Header) → Grundlage für CSRF-Schutz bei Cookie-Anmeldung.

**Umsetzung später:**
- `HANOTES_MODE=standalone` wählt die Umsetzungen: `OidcAuthProvider` (ASP.NET Core OpenID Connect gegen Pocket ID,
  Authorization Code + PKCE, Cookie-Sitzung, Abmelden-Knopf) statt Ingress-Header.
- Konfiguration: `HANOTES_OIDC_AUTHORITY` (Pocket-ID-URL), `HANOTES_OIDC_CLIENT_ID`, Client-Secret als Docker-Secret,
  `HANOTES_PUBLIC_URL` (Redirect-URL), optional `HANOTES_ADMIN_GROUP` / `HANOTES_FAMILY_GROUP` (Gruppen-Claims aus Pocket ID).
- Benutzer: `sub` → ID, `name`/`preferred_username` → Anzeige, Gruppen-Claim → Admin/Familie.
  Verzeichnis: bereits angemeldete Benutzer (wie heute der Fallback), optional Pocket-ID-API mit API-Schlüssel.
- CSRF: Cookie `SameSite=Lax` + Pflicht-Header `X-Client-Id` für POST/PUT/PATCH/DELETE (prüft eine Middleware).
- Betrieb hinter Reverse Proxy (HTTPS), `ForwardedHeaders` aktivieren; Volume für `/data`; Health-Endpunkt.
- HA-Extras (Benachrichtigungen, To-do-Entitäten/Sprachbefehle) im Standalone-Modus aus oder über HA-REST mit Token.
- Gemeinsames Image, getrennte Starts: Add-on (`config.yaml`) und `docker-compose.yml` für standalone.
- Migration Add-on ↔ standalone: Datenbank kopieren; Benutzer-IDs unterscheiden sich (HA-ID vs. OIDC-`sub`) →
  Zuordnungs-Werkzeug nötig.

## Grenzen

- Kein echtes Offline, keine Startbildschirm-Widgets (nur über HA/Companion-App).
- HA kennt keine Benutzergruppen → „Familie“ = alle HA-Benutzer oder Auswahl im Add-on.

## Testumgebung

- HA OS als VM im Proxmox-Homelab: intern `192.168.188.4` (Homelab), extern über eine eigene Domain.
- SSH über Add-on „Terminal & SSH“, Benutzer `root`, Schlüssel `D:\Claude\Auth\hanotes-ha-ssh`
  (Privatschlüssel zusätzlich im zentralen KeePass, Eintrag `hanotes-ha-ssh`).
- SSH-Add-on: „Advanced SSH & Web Terminal“, Port 22, Anmeldung nur per Schlüssel. Windows-OpenSSH braucht
  `-c aes256-gcm@openssh.com` (sonst „Corrupted MAC on input“):
  `ssh -i D:\Claude\Auth\hanotes-ha-ssh -c aes256-gcm@openssh.com root@192.168.188.4`
- Stand 2026-11-29: HA OS 18.4, Core 2026.11.3, Supervisor 2026.11.0, amd64 (qemux86-64), `/addons` leer.
- Test-Benutzer ohne Admin-Rechte in HA für Freigabe-Tests.
