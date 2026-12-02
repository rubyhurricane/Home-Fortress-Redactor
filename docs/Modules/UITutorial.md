---
tags: [module]
module: UITutorial
---

# UITutorial

Каталог: [[Modules/_catalog_UITutorial]]. Керування: `Scripts/README_Controls.md` (єдине джерело; 383 р.).

## Ідея
Підказки на руці залежно від **контексту**: `ControlContextResolver` зводить стан гри (режим, інструмент, чи тримає рука, чи триває дія) в `ControlContext` → `ControlHints` дає текст → `InputHintsController`/`HintsLayoutController` малюють; `HintLanguage`/`ButtonHintLanguage` — мова.

## Правила
Новий біндинг ⇒ оновити `README_Controls.md` **і** `ControlHints.cs`. Новий контекст ⇒ значення в `ControlContext` (append-only) + гілка в резолвері. Розбіжність підказок і гри ⇒ правити підказки/док, а не геймплей.

## Проблеми
- `ControlContextResolver` (240 р., fan-out 23) знає про `GrabHand`, `ParallelepipedBuilder` та ін. напряму; новий інструмент ⇒ правка резолвера. → кожен інструмент мав би *повідомляти* свій контекст.
- Підказки й README синхронізуються вручну — кандидат на автоперевірку.
- Скан сцени кожну секунду, доки не знайдено руки/будівельників.
