"""HaNotes: Notizen aus dem HaNotes-Add-on in Home Assistant.

- Listen als To-do-Entitäten (Assist, To-do-Ansicht, Automationen) – todo.py
- Sprachbefehl zum Vorlesen („Was steht auf der Einkaufsliste?“) – intent.py (Intent-Plattform)
- Teilen-Menü der HA-App → neue private Notiz – share.py
- Dashboard-Karte „HaNotes“ (custom:hanotes-card) – frontend/hanotes-card.js + WebSocket-Befehle in ws_api.py
"""

from __future__ import annotations

import json
from pathlib import Path

from homeassistant.components.frontend import add_extra_js_url
from homeassistant.components.http import StaticPathConfig
from homeassistant.config_entries import ConfigEntry
from homeassistant.const import CONF_HOST, CONF_PORT, Platform
from homeassistant.core import HomeAssistant
from homeassistant.helpers import config_validation as cv
from homeassistant.helpers.aiohttp_client import async_get_clientsession
from homeassistant.helpers.typing import ConfigType

from . import ws_api
from .api import HaNotesApi
from .const import CARD_URL, CONF_TOKEN, DOMAIN
from .coordinator import HaNotesCoordinator
from .intent import async_install_sentences
from .share import async_setup_share

PLATFORMS = [Platform.TODO]
CONFIG_SCHEMA = cv.config_entry_only_config_schema(DOMAIN)


async def async_setup(hass: HomeAssistant, config: ConfigType) -> bool:
    """Karte im Frontend anmelden (auf allen Dashboards verfügbar, ohne Ressource von Hand) und WebSocket-Befehle."""
    ws_api.async_register(hass)
    folder = Path(__file__).parent / "frontend"
    await hass.http.async_register_static_paths(
        [StaticPathConfig(CARD_URL.rsplit("/", 1)[0], str(folder), cache_headers=False)]
    )
    version = await hass.async_add_executor_job(
        lambda: json.loads((Path(__file__).parent / "manifest.json").read_text(encoding="utf-8"))["version"]
    )
    add_extra_js_url(hass, f"{CARD_URL}?v={version}")
    return True


async def async_setup_entry(hass: HomeAssistant, entry: ConfigEntry) -> bool:
    api = HaNotesApi(async_get_clientsession(hass), entry.data[CONF_HOST], entry.data[CONF_PORT], entry.data[CONF_TOKEN])
    coordinator = HaNotesCoordinator(hass, entry, api)
    await coordinator.async_config_entry_first_refresh()
    entry.runtime_data = coordinator
    await hass.config_entries.async_forward_entry_setups(entry, PLATFORMS)
    await async_install_sentences(hass)
    # Teilen-Menü der HA-App (mobile_app.share) → neue Notiz
    entry.async_on_unload(async_setup_share(hass, coordinator))
    return True


async def async_unload_entry(hass: HomeAssistant, entry: ConfigEntry) -> bool:
    return await hass.config_entries.async_unload_platforms(entry, PLATFORMS)


async def async_remove_config_entry_device(hass: HomeAssistant, entry: ConfigEntry, device) -> bool:
    """Das alte Gerät „HaNotes“ (bis 0.7.0) darf gelöscht werden."""
    return True
