# HaNotes

Notizen, Listen, Einkaufsliste und Zähler – privat oder mit der Familie geteilt.

Die Anmeldung läuft komplett über Home Assistant. Jeder HA-Benutzer sieht seine eigenen Notizen,
ein zusätzliches Login gibt es nicht. Das Add-on ist nur über die Seitenleiste (Ingress) erreichbar
und öffnet keinen eigenen Port.

## Erste Schritte

1. Add-on starten und in der Seitenleiste **Notizen** öffnen.
2. Als Admin im **Zahnrad → Familie** festlegen, wer zur Familie gehört. Technische Konten (Wand-Tablets,
   Geräte) abwählen, sonst erscheinen sie beim Teilen.
3. Optional die Integration **HaNotes** aus dem Marketplace installieren (`temak1238/HaNotes`, Typ Integration).
   Danach bietet Home Assistant die Einrichtung unter **Geräte & Dienste** von selbst an. Damit gibt es
   Sprachbefehle über Assist, To-do-Listen, die Dashboard-Karte und das Speichern über das Teilen-Menü der HA-App.

## Daten

Datenbank (`/data/hanotes.db`) und Anhänge (`/data/attachments/`) liegen im Add-on und sind in den
Home-Assistant-Backups enthalten.

Mehr: https://github.com/temak1238/HaNotes
