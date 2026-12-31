# Changelog

## 0.10.0

- **Eigenes Mengenfeld auf der Einkaufsliste:** Der Artikel steht vorne, die Menge dezent daneben („Mehl  400 g“). Antippen
  ändert sie; möglich sind Stückzahlen, Gewichte, Liter und Packungen wie „2 Dosen“
- **Mengen werden addiert:** Kommt zu 400 g Mehl noch 200 g dazu, stehen dort 600 g, ab 1000 g in kg. Was sich nicht
  zusammenrechnen lässt, steht nebeneinander („400 g + 1 Packung“)
- Küchenmaße wie EL, TL oder Prise fallen weg – auf der Liste steht nur der Artikel
- Eintippen wie bisher: „Milch“, „3 Milch“, „500 g Hack“, neu auch „Hack 500 g“ und „6x 1,5 l Wasser“
- Vorhandene Einträge und Vorschläge werden beim Update automatisch umgestellt
- Dashboard-Karte zeigt die Menge ebenfalls getrennt (Integration mit aktualisieren)

## 0.9.20

- Rezept-Apps (z. B. Cook Mode auf dem Küchen-Tablet) übergeben Menge und Artikel jetzt getrennt: „400 g Mehl“ kommt ohne
  Kochhinweise wie „wer mag, kann Vollkornmehl verwenden“ auf die Einkaufsliste
- To-do-Listen in Home Assistant haben dafür ein Beschreibungsfeld; andere Beschreibungen werden an den Eintrag angehängt
- Braucht App **und** Integration in Version 0.9.20

## 0.9.19

- Einkaufsliste versteht Mengen aus Rezepten: „400 Gramm Mehl“ wird zu „400 g Mehl“ statt „400× Gramm Mehl“, ebenso
  Kilogramm, Liter, Milliliter und Zentiliter
- Küchenmaße wie EL, TL, Prise, Zehe oder Tasse sowie Brüche („1 ½ TL Zimt“) bleiben Text und zählen nicht als Stückzahl
- Hinweise nach einem Komma („Mehl, zum Bestäuben“) stören die Zuordnung zum Ladenbereich nicht mehr

## 0.9.18

- Theme-Übernahme robuster: Ob helle oder dunkle Notizfarben passen, entscheidet jetzt die Textfarbe des HA-Themes. Bei
  dunklen Themes ohne eigene Hell/Dunkel-Angabe standen sonst helle Texte auf hellen Notizen
- Themes mit halbdurchsichtigem Hintergrund wirken nicht mehr grau

## 0.9.17

- Einkaufsliste: Vorschläge früherer Artikel erscheinen erst ab dem ersten Buchstaben – vorher sahen sie beim Öffnen aus
  wie Einträge der Liste
- Vorschläge lassen sich mit ✕ löschen (z. B. Tippfehler); trägt man den Artikel wieder ein, wird er wieder gemerkt
- Nach dem Antippen eines Vorschlags ist das Eingabefeld leer

## 0.9.16

- Auch normale Listen mit Gruppen zeigen „Ohne Gruppe“ jetzt ganz oben – im Editor, in der Übersicht und auf der
  Dashboard-Karte

## 0.9.15

- Einkaufslisten: „Ohne Zuordnung“ steht jetzt ganz oben, vor dem ersten Laden – im Editor, in der Übersicht und auf der
  Dashboard-Karte

## 0.9.14

- Gruppen in Einkaufslisten und gruppierten Listen (z. B. Läden) lassen sich mit Tipp auf die Überschrift einklappen;
  eingeklappt steht dort die Anzahl der offenen Einträge. Gespeichert pro Person und Liste, gilt auf allen Geräten

## 0.9.13

- Übersicht als echtes Masonry-Raster wie in Keep: Karten werden zeilenweise links → rechts verteilt. Vorher füllten
  CSS-Spalten erst die linke Spalte, sodass auf dem Handy (besonders iPhone) lange Karten untereinander standen und die
  rechte Spalte leer blieb.

## 0.9.12

- Neuer persönlicher Schalter unter Zahnrad → Bedienung: „Tastatur beim Öffnen einer Notiz“. Aus: Notizen und Listen
  öffnen sich zum Anschauen, die Tastatur kommt erst beim Antippen eines Feldes. Neue Notizen starten weiter mit Tastatur.

## 0.9.11

- Gruppen ohne Emoji (z. B. Läden) bekommen ein farbiges Kürzel-Abzeichen: Anfangsbuchstabe oder ein eigenes Kürzel
  im Symbolfeld (z. B. „AL“, „dm“) – in der App und auf der Dashboard-Karte
- Beim Öffnen einer Notiz steht der Cursor dort, wo man weiterschreibt: Listen in der Zeile „hinzufügen“,
  Textnotizen am Ende des Textes – nicht mehr im Titel

## 0.9.10

- Neutrale Texte für die Einkaufsliste, damit sie zu Ladenbereichen wie zu Läden passen: „Ohne Zuordnung“,
  „Artikel hinzufügen – wird zugeordnet“, Zahnrad-Abschnitt „Einkaufslisten · Gruppen“

## 0.9.9

- Ziehen in eine andere Gruppe klappt jetzt auch, wenn die Gruppe leer ist: auf die Überschrift, den leeren Platz
  oder die Eingabezeile der Gruppe ziehen

## 0.9.8

- Einkaufsliste wählt ihre Gruppierung selbst (Knopf „Gruppieren nach …“ im Editor): Ladenbereiche oder eine
  eigene wie „Läden“. Bei eigenen Gruppierungen lernt HaNotes die Zuordnung (Milch einmal zu Aldi → immer Aldi)
- Griffe zum Sortieren auch in der gruppierten Einkaufsliste: innerhalb einer Gruppe, in eine andere Gruppe ziehen
  und einrücken

## 0.9.7

- Neu im Zahnrad → Einkaufslisten: „Einkaufsliste nach Ladenbereichen sortieren“ – persönlich, Standard an.
  Aus: einfache Liste wie in Keep (selbst sortieren per Ziehen, einrücken mit Tab oder nach rechts ziehen),
  Mengen, Vorschläge und Duplikatschutz bleiben. Wer die Bereiche an hat, sieht Unterpunkte unter ihrem Oberpunkt.

## 0.9.6

- Einkaufsliste und gruppierte Listen: Die allgemeine Zeile „Artikel hinzufügen“ (mit Vorschlägen) steht oben
  unter dem Titel – kein Scrollen mehr an allen Bereichen vorbei. Normale Listen behalten sie unten.

## 0.9.5

- Einkaufsliste zeigt alle Ladenbereiche, auch leere, jeder mit eigener Eingabezeile (Artikel direkt ins „Kühlregal“;
  die Zuordnung wird gelernt) – wie bei gruppierten Listen
- Add-on-Option „Protokoll-Stufe“; ihre Beschreibung verweist auf die übrigen Einstellungen
  (Geräte & Dienste → HaNotes → Konfigurieren bzw. Zahnrad in HaNotes)

## 0.9.3

- Familie, Freigaben für Home Assistant und die OpenTodo-Verbindung werden in Home Assistant eingestellt:
  Einstellungen → Geräte & Dienste → HaNotes → Konfigurieren (nur Admins). Ladenbereiche, Gruppierungen
  und der Sync je Liste bleiben in HaNotes; ohne Integration geht alles weiter in der App
- In der HA-Konfiguration stehen nur geteilte Notizen zur Freigabe (keine privaten)

## 0.9.2

- Symbol für das Add-on (App-Store) und die Integration (Geräte & Dienste, ab HA 2026.3 aus `brand/`)

## 0.9.1

Erste öffentliche Version.

- Notizen, Listen mit Unterpunkten, Einkaufsliste mit Mengen und Ladenbereichen, Zähler (Strichlisten)
- Privat, für die Familie oder für bestimmte Personen freigeben; Anmeldung komplett über Home Assistant (Ingress)
- Eigene Gruppierungen für Listen, Labels, Farben, Archiv, Live-Abgleich zwischen allen Geräten
- Anhänge: Bilder und PDFs (Fotos werden im Browser verkleinert, Vollbild mit PDF-Vorschau)
- Optik aus dem aktiven HA-Theme (auch Glas-Themes mit Hintergrundbild), schneller Start
- Sync nach OpenTodo (optional): Listen als Projekte, Gruppen als Abschnitte, Abhaken in beide Richtungen
- Mit der Integration „HaNotes“ (Marketplace): Listen als To-do-Entitäten, Sprachbefehle über Assist,
  Dashboard-Karte, Teilen-Menü der HA-App speichert Text und Links als Notiz
