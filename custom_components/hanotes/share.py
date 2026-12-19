"""Teilen-Menü der HA-App → neue Notiz in HaNotes.

Die Companion-Apps (Android und iOS) stehen im Teilen-Menü jeder App und lösen beim Teilen das Ereignis
`mobile_app.share` aus (Android: subject, text, url, caller, device_id; iOS: text, url, entered, sourceDeviceID …).
Daraus wird eine private Notiz der Person, der das Gerät gehört; das Gerät bekommt eine kurze Bestätigung.
"""

from __future__ import annotations

import logging
from typing import Any

from homeassistant.config_entries import ConfigEntry
from homeassistant.core import Event, HomeAssistant, callback
from homeassistant.util import slugify

from .api import HaNotesError
from .coordinator import HaNotesCoordinator

_LOGGER = logging.getLogger(__name__)
EVENT = "mobile_app.share"


def _device_entry(hass: HomeAssistant, data: dict[str, Any]) -> ConfigEntry | None:
    """Die mobile_app-Einrichtung des teilenden Geräts (für Benutzer und Benachrichtigung)."""
    ids = {str(v) for k in ("device_id", "sourceDeviceID", "sourceDevicePermanentID") if (v := data.get(k))}
    for entry in hass.config_entries.async_entries("mobile_app"):
        if ids & {str(entry.data.get("device_id", "")), str(entry.data.get("webhook_id", "")), entry.entry_id}:
            return entry
    return None


@callback
def async_setup_share(hass: HomeAssistant, coordinator: HaNotesCoordinator) -> callable:
    async def _handle(event: Event) -> None:
        data = dict(event.data)
        device = _device_entry(hass, data)
        # Gerät zuerst (dessen Besitzer hat geteilt), sonst der Benutzer aus dem Ereignis-Kontext
        user_id = (device.data.get("user_id") if device else None) or event.context.user_id
        if not user_id:
            _LOGGER.warning("Geteilter Inhalt ohne zuordenbaren Benutzer ignoriert")
            return
        try:
            result = await coordinator.api.share(
                user_id,
                subject=data.get("subject"),
                text=data.get("text"),
                url=data.get("url"),
                entered=data.get("entered"),
            )
            message = f"In HaNotes gespeichert: {result.get('title') or 'Notiz'}"
        except HaNotesError as err:
            _LOGGER.warning("Teilen nach HaNotes fehlgeschlagen: %s", err)
            message = f"HaNotes: Speichern fehlgeschlagen ({err})"
        await _notify(hass, device, message)

    return hass.bus.async_listen(EVENT, _handle)


async def _notify(hass: HomeAssistant, device: ConfigEntry | None, message: str) -> None:
    if device is None:
        return
    service = "mobile_app_" + slugify(device.data.get("device_name", ""))
    if not hass.services.has_service("notify", service):
        return
    try:
        await hass.services.async_call(
            "notify", service, {"message": message, "data": {"tag": "hanotes-share", "group": "hanotes"}}, blocking=False
        )
    except Exception:  # noqa: BLE001 – Bestätigung ist nur Komfort
        _LOGGER.debug("Bestätigung an %s nicht möglich", service, exc_info=True)
