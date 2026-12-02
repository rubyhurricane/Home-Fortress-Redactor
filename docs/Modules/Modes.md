---
tags: [module]
module: Modes
---

# Modes

Каталог: [[Modules/_catalog_Modes]]. Механіка режимів: [[Architecture/Mode system]].

## Що тут
- `InteractionModeManager` — машина станів; `ModeBehaviour` — база «активний лише в режимах X».
- `ModeTransitionController` — перехід між режимами по кнопках.
- `SelectionController`, `SelectionManipulator`, `Selectable` — виділення та маніпуляція виділеним (рух, масштаб двома руками).
- `CancelOrDeleteController` — контекстна кнопка Secondary (B/Y): скасувати / вийти з будівництва / видалити / зняти виділення; строгий порядок пріоритетів.
- `RoomPositioner` — позиціювання кімнати двома руками.
- `DollhouseViewController` — «лялькова хата»: масштабує `WorldPivot` до макета в руках; блокує редагування; відновлює на `OnModeLeaving`.
- `MenuManager`, `ModeDebugView`.

## Проблеми
- Цикл із `Build` (34/36) — контролери знають конкретні типи інструментів.
- `CancelOrDeleteController` (352 р., fan-out 25) опитує інструменти вручну (`FindObjectsByType<ParallelepipedBuilder>`, `<GrabHand>`) щоразу при натисканні. → інтерфейс `IPendingAction` + реєстр.
- `DollhouseViewController` та `SaveManager` мають жорстку взаємну перевірку (`IsActive`) — крихка заборона «не зберігай, поки зменшено».
