"""To-do-Entitäten: je HaNotes-Liste eine (Haupt-Einkaufsliste immer, weitere nach Auswahl im Add-on)."""

from __future__ import annotations

from homeassistant.components.todo import TodoItem, TodoItemStatus, TodoListEntity, TodoListEntityFeature
from homeassistant.config_entries import ConfigEntry
from homeassistant.core import HomeAssistant, callback
from homeassistant.helpers.entity_platform import AddEntitiesCallback
from homeassistant.helpers.update_coordinator import CoordinatorEntity

from .const import DOMAIN, LIST_TYPES
from .coordinator import HaNotesCoordinator


async def async_setup_entry(hass: HomeAssistant, entry: ConfigEntry, async_add_entities: AddEntitiesCallback) -> None:
    coordinator: HaNotesCoordinator = entry.runtime_data
    known: set[int] = set()

    @callback
    def _add_new_lists() -> None:
        # Im Add-on neu freigegebene Listen erscheinen ohne Neustart
        # To-do-Entitäten nur für Listen; Text- und Zähler-Notizen gibt es nur als Dashboard-Karte
        new = [
            HaNotesTodoList(coordinator, list_id)
            for list_id, note in coordinator.data.items()
            if list_id not in known and note.get("type") in LIST_TYPES
        ]
        known.update(entity.list_id for entity in new)
        if new:
            async_add_entities(new)

    _add_new_lists()
    entry.async_on_unload(coordinator.async_add_listener(_add_new_lists))


class HaNotesTodoList(CoordinatorEntity[HaNotesCoordinator], TodoListEntity):
    """Eine HaNotes-Liste. Anlegen, Abhaken, Umbenennen und Löschen gehen direkt an das Add-on."""

    _attr_supported_features = (
        TodoListEntityFeature.CREATE_TODO_ITEM
        | TodoListEntityFeature.UPDATE_TODO_ITEM
        | TodoListEntityFeature.DELETE_TODO_ITEM
        # Menge und Hinweis getrennt vom Artikel (Rezept-Apps) – HaNotes baut daraus einen Text
        | TodoListEntityFeature.SET_DESCRIPTION_ON_ITEM
    )

    # Name = Listenname aus HaNotes, ohne Geräte-Präfix – so heißt die Liste auch für Assist („… auf die Einkaufsliste“)
    _attr_has_entity_name = False

    def __init__(self, coordinator: HaNotesCoordinator, list_id: int) -> None:
        super().__init__(coordinator)
        self.list_id = list_id
        self._attr_unique_id = f"{DOMAIN}_{list_id}"

    @property
    def _list(self) -> dict | None:
        return (self.coordinator.data or {}).get(self.list_id)

    @property
    def available(self) -> bool:
        return super().available and self._list is not None

    @property
    def name(self) -> str:
        lst = self._list
        return (lst.get("title") if lst else None) or f"HaNotes {self.list_id}"

    @property
    def icon(self) -> str:
        lst = self._list
        return "mdi:cart-outline" if lst and lst.get("type") == "shopping" else "mdi:format-list-checks"

    @property
    def todo_items(self) -> list[TodoItem] | None:
        lst = self._list
        if lst is None:
            return None
        return [
            TodoItem(
                uid=str(item["id"]),
                summary=item["text"],
                status=TodoItemStatus.COMPLETED if item.get("done") else TodoItemStatus.NEEDS_ACTION,
            )
            for item in lst.get("items", [])
        ]

    async def async_create_todo_item(self, item: TodoItem) -> None:
        await self.coordinator.api.add_item(self.list_id, item.summary or "", item.description)
        await self.coordinator.async_refresh()  # sofort, nicht gebündelt

    async def async_update_todo_item(self, item: TodoItem) -> None:
        await self.coordinator.api.update_item(
            self.list_id, int(item.uid), text=item.summary, done=item.status == TodoItemStatus.COMPLETED, description=item.description
        )
        await self.coordinator.async_refresh()  # sofort, nicht gebündelt

    async def async_delete_todo_items(self, uids: list[str]) -> None:
        for uid in uids:
            await self.coordinator.api.delete_item(self.list_id, int(uid))
        await self.coordinator.async_refresh()  # sofort, nicht gebündelt
