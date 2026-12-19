"""WebSocket-Befehle für die Dashboard-Karte „HaNotes“ (läuft über die normale HA-Anmeldung des Frontends)."""

from __future__ import annotations

from typing import Any

import voluptuous as vol

from homeassistant.components import websocket_api
from homeassistant.config_entries import ConfigEntryState
from homeassistant.core import HomeAssistant, callback

from .api import HaNotesError
from .const import DOMAIN
from .coordinator import HaNotesCoordinator


def _coordinator(hass: HomeAssistant) -> HaNotesCoordinator | None:
    for entry in hass.config_entries.async_entries(DOMAIN):
        if entry.state is ConfigEntryState.LOADED:
            return entry.runtime_data
    return None


def _payload(coordinator: HaNotesCoordinator) -> dict[str, Any]:
    return {"notes": list((coordinator.data or {}).values()), "available": coordinator.last_update_success}


@callback
def async_register(hass: HomeAssistant) -> None:
    websocket_api.async_register_command(hass, ws_subscribe)
    websocket_api.async_register_command(hass, ws_item_add)
    websocket_api.async_register_command(hass, ws_item_update)
    websocket_api.async_register_command(hass, ws_item_delete)
    websocket_api.async_register_command(hass, ws_count)


@websocket_api.websocket_command({vol.Required("type"): "hanotes/subscribe"})
@callback
def ws_subscribe(hass: HomeAssistant, connection: websocket_api.ActiveConnection, msg: dict[str, Any]) -> None:
    """Freigegebene Notizen + jede Änderung (alle 20 s abgefragt, nach Aktionen sofort)."""
    coordinator = _coordinator(hass)
    if coordinator is None:
        connection.send_error(msg["id"], "not_loaded", "HaNotes ist nicht eingerichtet.")
        return

    @callback
    def _send() -> None:
        connection.send_message(websocket_api.event_message(msg["id"], _payload(coordinator)))

    connection.subscriptions[msg["id"]] = coordinator.async_add_listener(_send)
    connection.send_result(msg["id"])
    _send()


async def _run(hass: HomeAssistant, connection: websocket_api.ActiveConnection, msg: dict[str, Any], action) -> None:
    coordinator = _coordinator(hass)
    if coordinator is None:
        connection.send_error(msg["id"], "not_loaded", "HaNotes ist nicht eingerichtet.")
        return
    try:
        result = await action(coordinator.api)
    except HaNotesError as err:
        connection.send_error(msg["id"], "hanotes_error", str(err))
        return
    connection.send_result(msg["id"], result)
    await coordinator.async_refresh()  # alle offenen Karten bekommen den neuen Stand


@websocket_api.websocket_command(
    {vol.Required("type"): "hanotes/item/add", vol.Required("note_id"): int, vol.Required("text"): str}
)
@websocket_api.async_response
async def ws_item_add(hass, connection, msg) -> None:
    await _run(hass, connection, msg, lambda api: api.add_item(msg["note_id"], msg["text"]))


@websocket_api.websocket_command(
    {
        vol.Required("type"): "hanotes/item/update",
        vol.Required("note_id"): int,
        vol.Required("item_id"): int,
        vol.Optional("text"): str,
        vol.Optional("done"): bool,
    }
)
@websocket_api.async_response
async def ws_item_update(hass, connection, msg) -> None:
    await _run(hass, connection, msg,
               lambda api: api.update_item(msg["note_id"], msg["item_id"], text=msg.get("text"), done=msg.get("done")))


@websocket_api.websocket_command(
    {vol.Required("type"): "hanotes/item/delete", vol.Required("note_id"): int, vol.Required("item_id"): int}
)
@websocket_api.async_response
async def ws_item_delete(hass, connection, msg) -> None:
    await _run(hass, connection, msg, lambda api: api.delete_item(msg["note_id"], msg["item_id"]))


@websocket_api.websocket_command(
    {
        vol.Required("type"): "hanotes/count",
        vol.Required("note_id"): int,
        vol.Required("counter_id"): int,
        vol.Required("delta"): vol.All(int, vol.Range(min=-100, max=100)),
    }
)
@websocket_api.async_response
async def ws_count(hass, connection, msg) -> None:
    await _run(hass, connection, msg, lambda api: api.count(msg["note_id"], msg["counter_id"], msg["delta"]))
