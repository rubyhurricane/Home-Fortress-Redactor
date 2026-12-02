---
tags: [module, generated]
module: Debug
files: 3
lines: 294
---

# Каталог `Debug`

> [!info] Автогенеровано
> 3 файлів, 294 рядків. Таблицю створено `Meta/gen_docs.py` із шапок-коментарів у коді; не редагуй руками. Опис і рішення — в [[Architecture/Modules map]].

| Файл | Рядків | Типи | Призначення (з шапки файлу) |
|---|---:|---|---|
| `Debug/ControllerDebugDisplay.cs` | 86 | ControllerDebugDisplay | Shows live input data for ONE chosen hand on a debug canvas (TextMeshPro). Put this on the debug canvas attached to a hand. Assign: - the ControllerInputListener for the hand you want to show |
| `Debug/ControllerInputListener.cs` | 113 | HandSide, ControllerInputListener | Listens to one controller's XRI input actions and exposes both live values and C# events for each manipulation (buttons, thumbstick, trigger, grip). Put ONE of these per hand in the scene. Assign the … |
| `Debug/Editor/ControllerInputListenerEditor.cs` | 95 | ControllerInputListenerEditor | Adds an "Auto-Fill References For <Hand>" button to the ControllerInputListener inspector. It locates the XRI Default Input Actions asset and assigns the InputActionReference sub-assets matching the s… |
