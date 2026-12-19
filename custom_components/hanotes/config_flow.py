"""Einrichtung: automatisch über die Supervisor-Discovery des Add-ons, sonst von Hand (Host, Port, Token)."""

from __future__ import annotations

from typing import Any

import voluptuous as vol

from homeassistant.config_entries import ConfigFlow, ConfigFlowResult
from homeassistant.const import CONF_HOST, CONF_PORT
from homeassistant.helpers.aiohttp_client import async_get_clientsession

try:  # neuere HA-Versionen
    from homeassistant.helpers.service_info.hassio import HassioServiceInfo
except ImportError:  # pragma: no cover
    from homeassistant.components.hassio import HassioServiceInfo

from .api import HaNotesApi, HaNotesAuthError, HaNotesError
from .const import CONF_TOKEN, DEFAULT_PORT, DOMAIN


class HaNotesConfigFlow(ConfigFlow, domain=DOMAIN):
    VERSION = 1

    def __init__(self) -> None:
        self._discovered: dict[str, Any] | None = None

    async def _test(self, data: dict[str, Any]) -> str | None:
        api = HaNotesApi(async_get_clientsession(self.hass), data[CONF_HOST], data[CONF_PORT], data[CONF_TOKEN])
        try:
            await api.lists()
        except HaNotesAuthError:
            return "invalid_auth"
        except HaNotesError:
            return "cannot_connect"
        return None

    async def async_step_hassio(self, discovery_info: HassioServiceInfo) -> ConfigFlowResult:
        """Das Add-on hat sich gemeldet (Adresse + Token)."""
        data = {
            CONF_HOST: discovery_info.config["host"],
            CONF_PORT: int(discovery_info.config.get("port", DEFAULT_PORT)),
            CONF_TOKEN: discovery_info.config["token"],
        }
        await self.async_set_unique_id(DOMAIN)
        self._abort_if_unique_id_configured(updates=data)  # neue Adresse/Token übernehmen, falls schon eingerichtet
        self._discovered = data
        return await self.async_step_hassio_confirm()

    async def async_step_hassio_confirm(self, user_input: dict[str, Any] | None = None) -> ConfigFlowResult:
        assert self._discovered is not None
        errors: dict[str, str] = {}
        if user_input is not None:
            if (error := await self._test(self._discovered)) is None:
                return self.async_create_entry(title="HaNotes", data=self._discovered)
            errors["base"] = error
        return self.async_show_form(step_id="hassio_confirm", errors=errors)

    async def async_step_user(self, user_input: dict[str, Any] | None = None) -> ConfigFlowResult:
        """Von Hand (z. B. eigenständige Docker-Version später)."""
        errors: dict[str, str] = {}
        if user_input is not None:
            await self.async_set_unique_id(DOMAIN)
            self._abort_if_unique_id_configured()
            if (error := await self._test(user_input)) is None:
                return self.async_create_entry(title="HaNotes", data=user_input)
            errors["base"] = error
        schema = vol.Schema(
            {
                vol.Required(CONF_HOST, default="local-hanotes"): str,
                vol.Required(CONF_PORT, default=DEFAULT_PORT): int,
                vol.Required(CONF_TOKEN): str,
            }
        )
        return self.async_show_form(step_id="user", data_schema=schema, errors=errors)
