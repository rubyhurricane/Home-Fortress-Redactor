---
tags: [review, findings]
status: reconciled-with-game
date: 2026-10-21
---

# Знахідки Фази 0 (F14–F16 і доповнення до F8)

Продовження [[Review/Findings]]. Знайдено тестами й Scene Doctor ([[Meta/Testing and Scene Doctor]]), потім **звірено з тим, що реально працює в грі**. Рішення автора: ніж прибрано остаточно, працююче не чіпаємо. Тому нижче це опис і довідка, а не завдання.

## F14 · Мертвий код ножа
Що це: `EdgeInsertion` (1102 р.) і `VertexInsertion` (516 р.) були кодом ножа. У проєкті на них немає жодного виклику (`VertexInsertion` викликає лише `EdgeInsertion`). Живі в `Geometry/`: `FloorMeshData`, `FloorMeshBuilder`, `FloorWireBuilder`, `PointLocation`, `GeoPredicates`.

Що тести про нього кажуть (на гру це не впливає, бо код недосяжний):
- розріз по діагоналі через кілька трикутників і розріз уздовж наявних ребер повертають `Failed` (відкат при цьому правильний, площа зберігається);
- на підрозділеній сітці розріз залишає два трикутники без сусідніх зв'язків (`Validate()` цього не бачить);
- на голому квадраті розріз працює.

Ці п'ять тестів `EdgeInsertion` позначено `[Ignore("F14 …")]`. Це не «дефекти для виправлення», а запис про стан мертвого коду на випадок, якщо його колись захочуть відновити. Видалення ~1600 рядків можливе, але лише за рішенням автора.

**Окрема дрібниця в живому коді.** `FloorMeshData.RebuildNeighbours` видаляє ребро зі свого списку після двох трикутників, тож не помічає третього на тому ж ребрі. `FloorCodec.Decode` через це не відмовиться вантажити *пошкоджений* запис, як сказано в його коментарі. На нормальних збереженнях не проявляється; шостий `[Ignore]`-тест (`Decode_NonManifoldEdge_IsRefused`) це фіксує. Ризик низький, без дії.

## F15 · Кнопки зі значеннями прибраних enum'ів: так задумано
Scene Doctor позначив як помилку `EnumOutOfRange`: кнопки `[FLOOR Tool] (3)` (`ButtonFloorTool._tool = 3`) та `[FloorStorey] AddBelow` (`ButtonFloorStorey._action = 1`). З коду видно, що це свідомо лишені значення: `FloorTool` має `Brush = 0`, `Void = 2` (1 = ніж, 3 = редагування ліній прибрано), а `ButtonFloorStorey.Action` має `AddAtPlayer = 0`, `SelectUp = 2`, `SelectDown = 3` (старі дві «add» замінено на `AddAtPlayer`). Значення не перенумеровані, щоб не перенацілити інші кнопки. Задокументовано в коді й у `README_Floor.md`.

Що ці кнопки роблять при натисканні й чи видимі гравцеві, я не перевіряв. Вони записані в baseline Scene Doctor як відомі, тому не заважають.

## F16 · Відкрите питання: `_maxHeight` двічі
Unity при відкритті сцени пише `The same field name is serialized multiple times ... _maxHeight`. `WallBuilder : ParallelepipedBuilder`, і обидва оголошують `[SerializeField] private float _maxHeight` (10 у базовому, 6 у `WallBuilder`). Unity зберігає лише одне, а яке діє для стін, я не з'ясовував. Поки все працює, нічого не робимо; це лише запис, чому виникає попередження.

## Доповнення до F8 (збереження)
`RoomData` коментує, що `floor/ceiling/nav/air` «null у старих кімнатах». Це неправда: `JsonUtility` ніколи не повертає null для `[Serializable]`-поля, а створює порожній об'єкт. Завантаження працює, бо кожен `ApplySave` перевіряє *порожнечу* (`levels.Count == 0`, `grid == ""`). Тест `Legacy_RoomWithoutNewerSections_LoadsWithEmptySections` це фіксує. Побічно: завантаження старої кімнати **очищає** nav-сітку (`Grid.Clear()`).

## Інше, що показав Scene Doctor
- 163 відомі записи в baseline (понад 130 порожніх полів `NullReference`, решта `ZeroButDefaultIsNonZero` та 2 `EventTarget` без функції у «Button ROOM LAYOUT»). Це черга на ручну розсортовку, а не вирок.
- `VRMP/VRMP/Logs/` не ігнорується `.gitignore` (правила записані відносно кореня Unity-проєкту, а не репозиторію).
