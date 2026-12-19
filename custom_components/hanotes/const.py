"""Konstanten der HaNotes-Erweiterung."""

from datetime import timedelta

DOMAIN = "hanotes"
CONF_TOKEN = "token"
DEFAULT_PORT = 8099

# Wie oft die Listen aus dem Add-on gelesen werden (Änderungen aus HA selbst wirken sofort).
SCAN_INTERVAL = timedelta(seconds=20)

# Notizarten mit Einträgen (→ To-do-Entität); Text/Zähler nur als Dashboard-Karte
LIST_TYPES = ("list", "shopping")
CARD_URL = "/hanotes_static/hanotes-card.js"
