"""Einrichtung (automatisch über die Supervisor-Discovery des Add-ons, sonst von Hand) und „Konfigurieren“:
Familie, Freigaben für HA und OpenTodo-Verbindung. Gespeichert wird im Add-on – HA hält davon nichts selbst."""

from __future__ import annotations

from typing import Any

import voluptuous as vol

from homeassistant.config_entries import ConfigEntry, ConfigFlow, ConfigFlowResult, OptionsFlow
from homeassistant.const import CONF_HOST, CONF_PORT
from homeassistant.core import callback
from homeassistant.helpers.aiohttp_client import async_get_clientsession
from homeassistant.helpers.selector import (
    BooleanSelector,
    SelectOptionDict,
    SelectSelector,
    SelectSelectorConfig,
    SelectSelectorMode,
    TextSelector,
    TextSelectorConfig,
    TextSelectorType,
)

try:  # neuere HA-Versionen
    from homeassistant.helpers.service_info.hassio import HassioServiceInfo
except ImportError:  # pragma: no cover
    from homeassistant.components.hassio import HassioServiceInfo

from .api import HaNotesApi, HaNotesAuthError, HaNotesError
from .const import CONF_TOKEN, DEFAULT_PORT, DOMAIN


class HaNotesConfigFlow(ConfigFlow, domain=DOMAIN):
    VERSION = 1

    @staticmethod
    @callback
    def async_get_options_flow(config_entry: ConfigEntry) -> OptionsFlow:
        return HaNotesOptionsFlow()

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


TYPE_LABEL = {"shopping": "Einkaufsliste", "list": "Liste", "counter": "Zähler", "text": "Notiz"}
INTERVALS = [1, 2, 3, 4, 6, 8, 12, 24]


class HaNotesOptionsFlow(OptionsFlow):
    """Einstellungen → Geräte & Dienste → HaNotes → Konfigurieren (nur HA-Admins)."""

    def __init__(self) -> None:
        self._settings: dict[str, Any] | None = None

    @property
    def _api(self) -> HaNotesApi:
        return self.config_entry.runtime_data.api

    async def _load(self) -> dict[str, Any] | None:
        try:
            self._settings = await self._api.settings()
        except HaNotesError:
            self._settings = None
        return self._settings

    async def _done(self) -> ConfigFlowResult:
        # Gespeichert ist im Add-on; Listen/Karten neu laden, damit Freigaben sofort wirken
        await self.config_entry.runtime_data.async_request_refresh()
        return self.async_create_entry(data={})

    async def async_step_init(self, user_input: dict[str, Any] | None = None) -> ConfigFlowResult:
        if self.config_entry.state.name != "LOADED" or await self._load() is None:
            return self.async_abort(reason="cannot_connect")
        return self.async_show_menu(step_id="init", menu_options=["family", "exposed", "opentodo"])

    # ---- Familie ----
    async def async_step_family(self, user_input: dict[str, Any] | None = None) -> ConfigFlowResult:
        fam = self._settings["family"]
        if user_input is not None:
            ids = user_input.get("members") or []
            await self._api.set_family(ids or None)  # nichts gewählt = alle aktiven Benutzer
            return await self._done()
        accounts = fam["accounts"]
        default = fam["configured"] if fam["configured"] is not None else [a["id"] for a in accounts]
        options = [SelectOptionDict(value=a["id"], label=a["name"] + (" (Admin)" if a.get("admin") else "")) for a in accounts]
        schema = vol.Schema({
            vol.Optional("members", default=default): SelectSelector(
                SelectSelectorConfig(options=options, multiple=True, mode=SelectSelectorMode.LIST)
            )
        })
        return self.async_show_form(step_id="family", data_schema=schema)

    # ---- Freigaben für HA (To-do-Listen, Dashboard-Karte) ----
    async def async_step_exposed(self, user_input: dict[str, Any] | None = None) -> ConfigFlowResult:
        exp = self._settings["exposed"]
        if user_input is not None:
            await self._api.set_exposed([int(x) for x in user_input.get("notes") or []])
            return await self._done()
        notes = [n for n in exp["notes"] if n["id"] != exp.get("main")]
        options = [
            SelectOptionDict(value=str(n["id"]), label=f"{n['title'] or 'Ohne Titel'} ({TYPE_LABEL.get(n['type'], n['type'])})")
            for n in notes
        ]
        known = {o["value"] for o in options}
        default = [str(i) for i in exp["extra"] if str(i) in known]
        schema = vol.Schema({
            vol.Optional("notes", default=default): SelectSelector(
                SelectSelectorConfig(options=options, multiple=True, mode=SelectSelectorMode.LIST)
            )
        })
        return self.async_show_form(step_id="exposed", data_schema=schema)

    # ---- OpenTodo-Verbindung ----
    async def async_step_opentodo(self, user_input: dict[str, Any] | None = None) -> ConfigFlowResult:
        ot = self._settings["opentodo"]
        errors: dict[str, str] = {}
        if user_input is not None:
            try:
                await self._api.set_opentodo(
                    user_input.get("url", "").strip(), user_input.get("token"),
                    int(user_input["interval"]), user_input["enabled"],
                )
                return await self._done()
            except HaNotesError as err:
                errors["base"] = err.code if err.code in ("invalid_url", "invalid_auth", "cannot_connect", "invalid_interval") else "unknown"
            ot = {**ot, "url": user_input.get("url", ""), "intervalHours": int(user_input["interval"]), "enabled": user_input["enabled"]}
        schema = vol.Schema({
            vol.Optional("url", default=ot["url"] or ""): TextSelector(TextSelectorConfig(type=TextSelectorType.URL)),
            vol.Optional("token"): TextSelector(TextSelectorConfig(type=TextSelectorType.PASSWORD)),
            vol.Required("interval", default=str(ot["intervalHours"])): SelectSelector(SelectSelectorConfig(
                options=[SelectOptionDict(value=str(h), label="jede Stunde" if h == 1 else f"alle {h} Stunden") for h in INTERVALS],
                mode=SelectSelectorMode.DROPDOWN,
            )),
            vol.Required("enabled", default=ot["enabled"]): BooleanSelector(),
        })
        return self.async_show_form(
            step_id="opentodo", data_schema=schema, errors=errors,
            description_placeholders={"token_state": "gespeichert" if ot.get("hasToken") else "noch keins"},
        )