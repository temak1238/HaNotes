"""Liest die Listen regelmäßig aus dem HaNotes-Add-on."""

from __future__ import annotations

import logging
from typing import Any

from homeassistant.config_entries import ConfigEntry
from homeassistant.core import HomeAssistant
from homeassistant.exceptions import ConfigEntryAuthFailed
from homeassistant.helpers.update_coordinator import DataUpdateCoordinator, UpdateFailed

from .api import HaNotesApi, HaNotesAuthError, HaNotesError
from .const import DOMAIN, SCAN_INTERVAL

_LOGGER = logging.getLogger(__name__)


class HaNotesCoordinator(DataUpdateCoordinator[dict[int, dict[str, Any]]]):
    """Daten: Listen-ID → {id, title, type, items:[{id, text, done, parentId}]}."""

    def __init__(self, hass: HomeAssistant, entry: ConfigEntry, api: HaNotesApi) -> None:
        super().__init__(hass, _LOGGER, config_entry=entry, name=DOMAIN, update_interval=SCAN_INTERVAL)
        self.api = api

    async def _async_update_data(self) -> dict[int, dict[str, Any]]:
        try:
            data = await self.api.lists()
        except HaNotesAuthError as err:
            raise ConfigEntryAuthFailed(str(err)) from err
        except HaNotesError as err:
            raise UpdateFailed(str(err)) from err
        return {lst["id"]: lst for lst in data.get("lists", [])}
