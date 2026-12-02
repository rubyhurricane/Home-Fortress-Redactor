---
tags: [architecture, input]
---

# Введення і промінь руки

## Ланцюг
```
InputActionReference (XRI Default Input Actions)
  → ControllerInputListener  (по одному на руку; значення + C# події)
  → HandRay.Cast(hand, mask, dist)   ── перевіряє ──►  HandReach.RayBlocked(hand)   (рука може хапати дотиком)
                                                    └►  HandUI.RayBlocked(hand)      (рука цілиться в меню)
  → контролер інструмента (builder / FloorController / CeilingController / Selection…)
```
Поза хіб-ланцюгом: `HandUIClicker` (клік по world-space UI без Event Camera), `GrabHand` (хапання дотиком), `XRRigReference.Instance` (де голова і руки).

## Принцип «один промінь — один намір»
Дві статичні служби **заглушають** промінь руки, щоб дві системи не діяли на один і той самий тригер:
- `HandReach` — промінь, що стартує всередині колайдера, повертає те, що *за* ним.
- `HandUI` — без цього будівництво йшло б *крізь* панель меню.

Обидві мають штамп кадру, щоб споживач, який виконується раніше в порядку Update, все одно бачив стан. **Будь-яка нова система з променем від руки зобов'язана питати `HandRay.Blocked`.**

## Слабкі місця
- `HandUIClicker.Update` двічі на кадр (по руці) викликає `FindObjectsByType<Selectable>` та `FindObjectsByType<Graphic>` — **повне сканування сцени щокадру**. [[Review/Findings]] F1.
- Знайти слухач руки — 22 копії однакового `FindObjectsByType<ControllerInputListener>` + `if (l.Hand == _hand)`. F2.
- `HandSide` оголошений у `Debug/ControllerInputListener.cs`.
- Вібро: єдиний `HandHaptics` у `Build/Physical`, але виклики розкидані.

Деталі прив'язок — [[Modules/UITutorial]] і `Scripts/README_Controls.md`.
