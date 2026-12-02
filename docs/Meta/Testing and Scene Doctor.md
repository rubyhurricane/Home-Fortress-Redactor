---
tags: [meta, testing]
---

# Тести й Scene Doctor

## Де лежить
- Тести: `Assets/GAME/Tests/Editor/` (105 шт.). Компілюються в `Assembly-CSharp-Editor`, тому бачать увесь ігровий код без `.asmdef`. Це **тимчасове рішення**: збірка тестів не може посилатися на `Assembly-CSharp`. Коли з'являться `.asmdef` (Фаза 3), тести переїдуть у власну збірку.
- Golden-файли: `Tests/Editor/Golden/`: `legacy_room_v1_blocks_only.json` (рукописний) і `room_full_v1.json` (генерований).
- Scene Doctor: `Assets/GAME/Scripts/Core/Editor/SceneDoctor.cs`, baseline: `SceneDoctor.baseline.txt` поруч.

## Що покрито
| Файл | Що перевіряє |
|---|---|
| `GameContextTests` | реєстр сервісів, `ToolModes`, **append-only** значення `ToolModeId` і `InteractionMode` |
| `UndoManagerTests` | порядок undo/redo, мертві команди, ліміт історії, антидребезг, `CompositeCommand` |
| `FloorGeometryTests` | площа, відсутність перекриттів, орієнтація, повнота сусідніх зв'язків після вставок вершин і росту диска |
| `FloorCodecTests` | круговий прохід, канонічність, старий формат (skirt-слот), відмова на пошкоджених даних без часткового застосування |
| `NavCodecTests` (+`AirCodecTests`) | те саме для навігаційних сіток; кванти; зв'язки Air |
| `RoomDataGoldenTests` | старі кімнати вантажаться; нові файли перекодовуються **байт у байт**; формат не змінився випадково |
| `SceneDoctorTests` | що сам валідатор справді ловить помилки |

Результат на 2026-10-21: 105 тестів, 99 пройшло, 0 впало, 6 `[Ignore]`. П'ять із них описують мертвий код ножа (`EdgeInsertion`), шостий дрібницю в `RebuildNeighbours` (F14).

## Запуск
У редакторі: *Window ▸ General ▸ Test Runner ▸ EditMode*. З командного рядка (Editor має бути закритий):

```bash
"C:/Program Files/Unity/Hub/Editor/6000.0.67f1/Editor/Unity.exe" -batchmode -projectPath "<repo>/VRMP/VRMP" -runTests -testPlatform EditMode -testResults results.xml -logFile tests.log
```
Код виходу 0 = усе зелене. Прогін займає близько хвилини.

Scene Doctor: меню *VRMP ▸ Scene Doctor* або

```bash
"C:/Program Files/Unity/Hub/Editor/6000.0.67f1/Editor/Unity.exe" -batchmode -projectPath "<repo>/VRMP/VRMP" -executeMethod VRMP.Core.EditorTools.SceneDoctor.RunBatch -logFile doctor.log
```
Код 1 = з'явилися **нові** помилки (не з baseline). Звіт: `VRMP/VRMP/Logs/SceneDoctorReport.txt`.

## Правила
1. **Перед** перенесенням чи перейменуванням класу, зміною namespace або додаванням `.asmdef` запустити Scene Doctor. Він ловить обрив `UnityEvent` (тип зберігається рядком).
2. Тест із `[Ignore("F14 …")]` не «вимкнений», а запис про стан мертвого коду ножа ([[Review/Findings-Phase0]]). Нічого не виправляємо; якщо код ножа видалять, ці тести видаляються разом із ним.
3. Зміна формату збереження навмисна ⇒ меню *VRMP ▸ Tests ▸ Regenerate golden room files* і пояснення в коміті. Ненавмисна ⇒ зламано всі збережені кімнати.
4. Новий серіалізований `enum` лише додавати в кінець; тести `*_ValuesAreAppendOnly` стережуть `ToolModeId` та `InteractionMode` (для `ControlContext` і `FloorTool` додати за потреби).
5. Baseline: «відомі й прийняті» проблеми, не «правильні». Видалити рядок з baseline = знову вважати проблему новою.

## Що Scene Doctor показав на старті (163 відомі)
- ~135 `NullReference`: порожні поля, переважно в UI/підказках; потребують ручної розсортовки (додати «optional» у `[Tooltip]` або заповнити).
- `ZeroButDefaultIsNonZero`: числа/bool/рядки, нульові в сцені при ненульовому C#-дефолті (підозра на «додано після збереження сцени»).
- 9 «помилок» `EnumOutOfRange` виявилися свідомо лишеними значеннями прибраних інструментів (F15) та значеннями `-1` в об'єктах `ARCameraManager`. Після звуження перевірки лишилися лише перші. Також 2 попередження `EventTarget` («Button ROOM LAYOUT» без функції).
