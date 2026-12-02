---
tags: [architecture]
---

# Огляд архітектури

## Одним абзацом
Одна сцена (`Assets/GAME/1_Game.unity`), ~249 скриптів. Менеджери (`UndoManager`, `InteractionModeManager`, `FloorSystem`, `CeilingSystem`, `NavigationSystem`…) реєструються в статичному сервіс-локаторі [[Modules/Core|GameContext]]; UI і контролери на префабі гравця беруть їх звідти. Рука гравця — це промінь ([[Architecture/Input and hand ray|HandRay]]), який різні *контролери* (`ParallelepipedBuilder`, `FloorController`, `CeilingController`…) трактують залежно від режиму. Усі зміни стану, які можна скасувати, йдуть командами через `UndoManager`. Кімната серіалізується у JSON секціями (блоки, підлога, стеля, nav, air).

## Шари (задумані)
```
          ┌────────────────────────────────────────────┐
 Game     │ Nexus · Spawner · NavAgent · AirAgent      │  споживає навігацію
          ├────────────────────────────────────────────┤
 Features │ Build · Floor · Ceiling · Navigation       │  інструменти редактора
          ├────────────────────────────────────────────┤
 Modes/UI │ Modes · UITutorial · UI                    │  стан гравця, підказки
          ├────────────────────────────────────────────┤
 Core     │ GameContext · Undo · InputGate · ToolMode* │  інфраструктура
          ├────────────────────────────────────────────┤
 Platform │ Net (XRRigReference, Fusion) · Avatar      │  рука/голова/мережа
          └────────────────────────────────────────────┘
```
Реальні залежності **не** відповідають цій схемі — див. [[Architecture/Layers and dependencies]].

## Типова послідовність дії (побудова стіни)
1. `ControllerInputListener` (по одному на руку) читає `InputActionReference`.
2. `HandRay` кидає промінь; перевіряє `HandReach.RayBlocked` та `HandUI.RayBlocked`.
3. `ParallelepipedBuilder`/`WallBuilder` дивиться на `BuildManager.IsBuilding` і тригер.
4. Створює `PlaceBlockCommand` → `UndoManager.Execute`.
5. `WallOpenings`, `WallJointRegistry`, `WallTopPoints` реагують на зміну стіни (двері/вікна, стики, прив'язка стелі).
6. `RoomSaveManager.Save` збирає все в `RoomData`.

## Ключові рішення, що працюють добре
- **Команди + Undo** з `IsValid` для «мертвих» команд ([[Modules/Core]]).
- **Тихий відмовник**: відсутній менеджер = «без обмежень», а не мертві кнопки (`ToolModeRules.Request`).
- **Реєстри з очищенням на `SubsystemRegistration`** (захист від play-mode без domain reload).
- **Append-only enum'и** для серіалізованих у сцену значень.
- **Документація «чому»** у шапках файлів — рідкісна якість; каталоги в `Modules/_catalog_*` будуються саме з них.

## Ключові рішення, що болять
Дивись [[Review/Findings]].
