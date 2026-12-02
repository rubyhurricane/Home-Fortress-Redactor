---
tags: [architecture, dependencies]
---

# Реальні залежності між модулями

Підраховано як кількість згадок `VRMP.<Модуль>` у файлах модуля-споживача (grep по `.cs`, 2026-10-20). Це груба, але чесна оцінка зв'язності.

| Споживач → Залежність | Згадок | Коментар |
|---|---:|---|
| Build → Core | 105 | норма |
| Build → Modes | 36 | **цикл з наступним** |
| Modes → Build | 34 | **цикл** |
| Ceiling → Build | 7 | стеля залежить від стін — логічно |
| Floor → Build | 5 | |
| Build → Net | 15 | через `XRRigReference` і `HandSide` |
| Core → Build / Modes | 5 / 6 | **інверсія шарів** |
| Build → Navigation | 8 | будівництво знає про навігацію |
| Game → Build / Navigation | 6 / 6 | норма |

## Порушення, які варто виправити
1. **Цикл Build ↔ Modes.** `Modes` (`CancelOrDeleteController`, `SelectionManipulator`, `RoomPositioner`) знають конкретні типи `ParallelepipedBuilder`, `GrabHand`, `ResizeController`; `Build` читає `InteractionModeManager`. Нема місця, де це можна було б розрізати на збірки.
2. **`Core` залежить від верхніх шарів.** Файли: `ButtonExitToMain`, `ButtonPause`, `ButtonRoomPositioning`, `ToolModeButtonGate`, `UndoButton`, `WorldPivot`. Це UI-кнопки та шлюз, що лежать у «ядрі» — їх місце в `UI/` або `Modes/`.
3. **Платформа як хаб.** `HandSide` (40 файлів), `ControllerInputListener` (fan-in 40) і `XRRigReference` (25) — найпоширеніші типи проєкту, але розкидані по `Debug` і `Net`.
4. **Контролери-«боги».** Найбільший fan-out: `ResizeController` 30, `CancelOrDeleteController` 25, `ControlContextResolver` 23, `CeilingController` 21, `GrabHand` 20, `OpeningController` 20, `RoomSaveManager` 19.

## Чому без `.asmdef` це важливо
Усе в `Assembly-CSharp`, тож компілятор не заборонить жодну залежність, а будь-яка зміна перекомпілює 49 тис. рядків. Поставити `.asmdef` зараз неможливо — цикл Build↔Modes завадить. Порядок розрізання описано в [[Review/Refactoring roadmap]].

## Цільова схема
```
Platform(Input, XRRig)  ←  Core  ←  Modes(state only)  ←  Features(Build, Floor, Ceiling, Navigation)  ←  Game
                                         ↑
                                  UI / UITutorial (читають стан, нічого не знають про фічі)
```
Фічі *реєструють* себе в Core (як `IToolMode`/`GameRegistry`), а не навпаки.
