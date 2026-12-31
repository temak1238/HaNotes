# HaNotes

Notizen, Listen, Einkaufsliste und Zähler für **Home Assistant** – ähnlich wie Google Keep, aber bei dir zu Hause.
Privat oder mit der Familie geteilt, angemeldet wird über Home Assistant selbst (kein extra Login).

## Funktionen

- **Notizen** mit Farben, Labels, Anheften und Archiv
- **Listen** mit Unterpunkten (wie in Keep) und eigenen Gruppierungen (z. B. Filme / Serien / Bücher)
- **Einkaufsliste** mit Mengenfeld („Mehl 400 g“, gleiche Artikel werden addiert), Sortierung nach Gruppen (Bereiche im Laden oder eure Läden, die Zuordnung wird gelernt), Vorschlägen und einer Hauptliste für alle
- **Zähler** (Strichlisten) mit Verlauf
- **Anhänge**: Bilder und PDFs – Fotos werden vor dem Hochladen verkleinert
- **Freigabe** je Notiz: privat, Familie oder bestimmte Personen; Änderungen erscheinen sofort auf allen Geräten
- **Optik aus deinem HA-Theme** (Farben, Rundungen, Schrift, Hintergrundbild)
- **Sync nach OpenTodo** (optional): Listen als Projekte, Gruppen als Abschnitte, Abhaken in beide Richtungen

Mit der Integration „HaNotes“ zusätzlich:

- **Sprachbefehle über Assist**: „Setz 2 Milch auf die Einkaufsliste“, „Hake Milch ab“, „Was steht auf der Einkaufsliste?“
- **To-do-Listen** in Home Assistant (für die To-do-Ansicht und Automationen)
- **Dashboard-Karte** `custom:hanotes-card` für Notizen, Listen, Einkaufsliste und Zähler
- **Teilen-Menü der HA-App** (Android und iOS): geteilte Links und Texte landen als Notiz in HaNotes

## Installation

HaNotes besteht aus zwei Teilen aus diesem Repository: dem **Add-on** (die App mit den Daten) und der
**Integration** (Sprachbefehle, To-do-Listen, Dashboard-Karte, Teilen). Das Add-on läuft auch allein.

### 1. Add-on

1. **Einstellungen → Apps (früher Add-ons) → Store → ⋮ → Repositories**
2. `https://github.com/temak1238/HaNotes` hinzufügen
3. **HaNotes** installieren und starten – es erscheint als **Notizen** in der Seitenleiste

### 2. Integration (optional)

1. **Einstellungen → Marketplace → Eigene Repositories**: `temak1238/HaNotes`, Typ **Integration**
2. **HaNotes** installieren und Home Assistant neu starten
3. Home Assistant findet das Add-on von selbst: **Einstellungen → Geräte & Dienste → HaNotes einrichten**

Welche Notizen Home Assistant sieht (To-do-Listen, Dashboard-Karte), legst du in HaNotes fest:
**Zahnrad → Home Assistant · Sprache & Dashboard**. Die Einkaufsliste ist immer dabei.

### Voraussetzungen

- Home Assistant OS oder Supervised (für Add-ons), Home Assistant **2026.11** oder neuer (Marketplace)
- amd64 oder aarch64 (z. B. Raspberry Pi 4/5)

## Daten und Datenschutz

- Alle Daten liegen im Add-on (`/data`): Datenbank und Anhänge. Sie sind in den Home-Assistant-Backups enthalten.
- Das Add-on ist nur über die Seitenleiste erreichbar (Ingress) und öffnet keinen eigenen Port nach außen.
- Was du für Home Assistant freigibst, sieht jeder, der das Dashboard bzw. die To-do-Liste sieht.
- Der OpenTodo-Sync ist aus, bis du ihn einrichtest.

## Entwicklung

- Backend: ASP.NET Core (.NET 10), SQLite; Oberfläche: JavaScript-Module ohne Build-Schritt
- `src/HaNotes` – App, `tests/` – Tests (xUnit), `hanotes/` – Add-on, `custom_components/hanotes` – Integration
- `dotnet test` – alle Tests; `tools/Deploy-Local.ps1` – Entwicklungsstand als lokales Add-on auf ein HA spielen
- Release: Version in `HaNotes.csproj`, `hanotes/config.yaml` und `manifest.json` hochzählen, `hanotes/CHANGELOG.md`
  ergänzen, Tag `v<Version>` pushen – GitHub Actions baut das Image und den Release.

Plan und Hintergründe: [docs/PLAN.md](docs/PLAN.md)

## Lizenz

[MIT](LICENSE)
