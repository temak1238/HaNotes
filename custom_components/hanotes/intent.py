"""Sprachbefehl „Was steht auf der Einkaufsliste?“ – HA hat dafür auf Deutsch keinen eingebauten Satz.

Hinzufügen und Abhaken laufen über die eingebauten Assist-Befehle (HassListAddItem / HassListCompleteItem),
die mit jeder To-do-Entität funktionieren. Für das Vorlesen bringt die Erweiterung eigene Sätze
(custom_sentences/de/hanotes.yaml, von hier verwaltet) und diesen Intent mit.
"""

from __future__ import annotations

import logging
from pathlib import Path

import voluptuous as vol

from homeassistant.config_entries import ConfigEntryState
from homeassistant.core import HomeAssistant
from homeassistant.helpers import config_validation as cv, intent

from .const import DOMAIN

_LOGGER = logging.getLogger(__name__)

INTENT_LIST_ITEMS = "HaNotesListItems"
SENTENCES_FILE = "custom_sentences/de/hanotes.yaml"
SENTENCES = """\
# Verwaltet von der Home-Assistant-Erweiterung „HaNotes“ – wird beim Start überschrieben.
language: de
intents:
  HaNotesListItems:
    data:
      - sentences:
          - "(was|welche sachen|welche dinge) (steht|stehen|ist|sind) [denn] [alles|gerade|noch|jetzt] auf [der|meiner|unserer] {name}"
          - "(zeig|lies) [mir|uns] [die|meine|unsere] {name} [vor]"
      - sentences:
          - "was (muss|müssen|soll|sollen) (ich|wir) [noch] (einkaufen|kaufen|besorgen|holen)"
          - "was brauchen wir [noch] [vom einkaufen|aus dem laden]"
lists:
  name:
    wildcard: true
"""

_FILLER = ("die ", "der ", "meine ", "meiner ", "unsere ", "unserer ")


def _norm(text: str) -> str:
    text = text.strip().lower().rstrip("?.! ")
    for f in _FILLER:
        if text.startswith(f):
            text = text[len(f):]
    return text


def _join(items: list[str]) -> str:
    return items[0] if len(items) == 1 else ", ".join(items[:-1]) + " und " + items[-1]


async def async_setup_intents(hass: HomeAssistant) -> None:
    """Von HA aufgerufen (Intent-Plattform der Erweiterung)."""
    intent.async_register(hass, ListItemsIntentHandler())


async def async_install_sentences(hass: HomeAssistant) -> None:
    """Satzdatei schreiben, wenn sie fehlt oder veraltet ist, und Assist neu laden lassen."""
    path = Path(hass.config.path(SENTENCES_FILE))

    def _write() -> bool:
        if path.exists() and path.read_text(encoding="utf-8") == SENTENCES:
            return False
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(SENTENCES, encoding="utf-8")
        return True

    if await hass.async_add_executor_job(_write) and hass.services.has_service("conversation", "reload"):
        await hass.services.async_call("conversation", "reload", {}, blocking=False)


class ListItemsIntentHandler(intent.IntentHandler):
    """Liest die offenen Einträge einer HaNotes-Liste vor (ohne Namen: die Einkaufsliste)."""

    intent_type = INTENT_LIST_ITEMS
    description = "Liest die offenen Einträge einer HaNotes-Liste vor"
    slot_schema = {vol.Optional("name"): cv.string}

    async def async_handle(self, intent_obj: intent.Intent) -> intent.IntentResponse:
        hass = intent_obj.hass
        slots = self.async_validate_slots(intent_obj.slots)
        wanted = _norm(slots.get("name", {}).get("value", "") or "")
        response = intent_obj.create_response()

        entries = [e for e in hass.config_entries.async_entries(DOMAIN) if e.state is ConfigEntryState.LOADED]
        if not entries:
            response.async_set_speech("HaNotes ist gerade nicht erreichbar.")
            return response
        coordinator = entries[0].runtime_data
        await coordinator.async_refresh()
        lists = list((coordinator.data or {}).values())

        target = None
        if wanted:
            target = next((l for l in lists if (l.get("title") or "").strip().lower() == wanted), None)
            if target is None and "einkauf" in wanted:
                target = next((l for l in lists if l.get("type") == "shopping"), None)
        else:
            target = next((l for l in lists if l.get("type") == "shopping"), None)
        if target is None:
            response.async_set_speech(f"Eine Liste „{wanted}“ kenne ich nicht." if wanted else "Ich finde keine Einkaufsliste.")
            return response

        title = target.get("title") or "Liste"
        open_items = [i["text"] for i in target.get("items", []) if not i.get("done") and not i.get("parentId")]
        if not open_items:
            response.async_set_speech(f"Auf der {title} steht gerade nichts.")
        elif len(open_items) == 1:
            response.async_set_speech(f"Auf der {title} steht {open_items[0]}.")
        else:
            response.async_set_speech(f"Auf der {title} stehen {len(open_items)} Sachen: {_join(open_items)}.")
        return response
