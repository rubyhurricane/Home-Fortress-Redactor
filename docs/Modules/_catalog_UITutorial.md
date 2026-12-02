---
tags: [module, generated]
module: UITutorial
files: 8
lines: 1180
---

# Каталог `UITutorial`

> [!info] Автогенеровано
> 8 файлів, 1180 рядків. Таблицю створено `Meta/gen_docs.py` із шапок-коментарів у коді; не редагуй руками. Опис і рішення — в [[Architecture/Modules map]].

| Файл | Рядків | Типи | Призначення (з шапки файлу) |
|---|---:|---|---|
| `UITutorial/ButtonHintLanguage.cs` | 40 | ButtonHintLanguage | UI button that switches the controller hints between Ukrainian and English. Optional label shows the language you would switch TO. |
| `UITutorial/ControlContext.cs` | 65 | ControlContext, HintControl, HintHand | What the player is doing right now, as far as the controller hints care. InteractionMode alone is too coarse: "nothing selected", "a block picked from the build menu", "drawing a wall" and "something … |
| `UITutorial/ControlContextResolver.cs` | 240 | ControlContextResolver | Works out the current ControlState (context + the conditions hints depend on) and announces when it changes. Polls rather than listens: only the mode has an event (OnModeChanged); selection, |
| `UITutorial/ControlHints.cs` | 360 | ControlHints | The short controller hints, per context × hand × control, in both languages. THE SOURCE OF TRUTH FOR WHAT THE BUTTONS DO IS README_Controls.md (next to the Scripts folder). This table is the in-game c… |
| `UITutorial/ControlState.cs` | 62 | StateFlags | A snapshot of everything the controller hints depend on: the context plus the few conditions that decide whether a button really does something right now (is there an axis, are terraces on, which hand… |
| `UITutorial/HintLanguage.cs` | 63 | HintLang, HintLanguage | Which language the controller hints are shown in. Not a localization system — just the two columns of ControlHints. Remembered between sessions in PlayerPrefs. |
| `UITutorial/HintsLayoutController.cs` | 84 | HintsLayoutController, HintControllerEntry |  |
| `UITutorial/InputHintsController.cs` | 266 | InputHintsController, HintSet, HintData |  |
