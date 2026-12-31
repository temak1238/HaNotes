"""Schlanker Client für die Integrations-Endpunkte des HaNotes-Add-ons (/api/integration)."""

from __future__ import annotations

from typing import Any

import json as jsonlib

import aiohttp


class HaNotesError(Exception):
    """Add-on nicht erreichbar oder Anfrage abgelehnt. `code`: Fehlercode des Add-ons (z. B. invalid_auth), sonst None."""

    def __init__(self, message: str, code: str | None = None) -> None:
        super().__init__(message)
        self.code = code


class HaNotesAuthError(HaNotesError):
    """Token falsch."""


class HaNotesApi:
    """Zugriff auf das Add-on im HA-Netz (nicht über Ingress), mit dem Token aus der Discovery."""

    def __init__(self, session: aiohttp.ClientSession, host: str, port: int, token: str) -> None:
        self._session = session
        self._base = f"http://{host}:{port}/api/integration"
        self._headers = {"Authorization": f"Bearer {token}"}

    async def _request(self, method: str, path: str, json: dict[str, Any] | None = None) -> Any:
        try:
            async with self._session.request(
                method, self._base + path, json=json, headers=self._headers, timeout=aiohttp.ClientTimeout(total=10)
            ) as resp:
                if resp.status == 401:
                    raise HaNotesAuthError("Token abgelehnt")
                if resp.status >= 400:
                    text = await resp.text()
                    code = None
                    try:
                        body = jsonlib.loads(text)
                        code = body.get("error") if isinstance(body, dict) else None
                    except ValueError:
                        pass
                    raise HaNotesError(f"HTTP {resp.status}: {text}", code)
                if resp.status == 204:
                    return None
                return await resp.json()
        except aiohttp.ClientError as err:
            raise HaNotesError(str(err)) from err
        except TimeoutError as err:
            raise HaNotesError("Zeitüberschreitung") from err

    async def lists(self) -> dict[str, Any]:
        """Alle in HA sichtbaren Listen mit Einträgen."""
        return await self._request("GET", "/lists")

    async def add_item(self, list_id: int, text: str, description: str | None = None) -> dict[str, Any]:
        """Eintrag anlegen (Einkaufsliste: Menge, Bereich und Dublettenschutz wie in HaNotes)."""
        body = {"text": text}
        if description:
            body["description"] = description
        return await self._request("POST", f"/lists/{list_id}/items", body)

    async def update_item(
        self, list_id: int, item_id: int, text: str | None = None, done: bool | None = None, description: str | None = None
    ) -> None:
        body: dict[str, Any] = {}
        if text is not None:
            body["text"] = text
        if done is not None:
            body["done"] = done
        if description:
            body["description"] = description
        await self._request("PATCH", f"/lists/{list_id}/items/{item_id}", body)

    async def delete_item(self, list_id: int, item_id: int) -> None:
        await self._request("DELETE", f"/lists/{list_id}/items/{item_id}")

    async def share(self, user_id: str, **content: str | None) -> dict[str, Any]:
        """Geteilten Inhalt (Teilen-Menü der HA-App) als private Notiz der Person speichern."""
        return await self._request("POST", "/share", {"userId": user_id, **content})

    async def count(self, note_id: int, counter_id: int, delta: int) -> dict[str, Any]:
        """Zähler einer Zähler-Notiz ändern (+1/−1 …)."""
        return await self._request("POST", f"/lists/{note_id}/counters/{counter_id}/count", {"delta": delta})


    # ---- Einstellungen (Konfigurieren in HA) ----

    async def settings(self) -> dict[str, Any]:
        """Familie, freigegebene Notizen und OpenTodo-Verbindung."""
        return await self._request("GET", "/settings")

    async def set_family(self, user_ids: list[str] | None) -> None:
        """Familienmitglieder festlegen; None = alle aktiven HA-Benutzer."""
        await self._request("PUT", "/settings/family", {"userIds": user_ids})

    async def set_exposed(self, note_ids: list[int]) -> None:
        """Zusätzlich zur Einkaufsliste in HA sichtbare Notizen."""
        await self._request("PUT", "/settings/exposed", {"noteIds": note_ids})

    async def set_opentodo(self, url: str, token: str | None, interval_hours: int, enabled: bool) -> dict[str, Any]:
        """Verbindung speichern und prüfen; Fehler als HaNotesError mit code (invalid_url, invalid_auth, cannot_connect)."""
        return await self._request(
            "PUT", "/settings/opentodo",
            {"url": url, "token": token or None, "intervalHours": interval_hours, "enabled": enabled},
        )