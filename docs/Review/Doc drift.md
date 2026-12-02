---
tags: [review, docs]
---

# Де документація розійшлася з кодом

Перевірено 2026-10-20 порівнянням `CLAUDE.md`, пам'яті проєкту і коду.

| Де | Каже | Насправді |
|---|---|---|
| `CLAUDE.md` · Конвенції | `InteractionMode` — лише `Main, Pause, RoomPositioning, OrthoSetup` | + `Floor, Ceiling, Navigation, DollhouseView` (9 значень, `Build` deprecated) |
| `CLAUDE.md` · Конвенції | «Не додавайте нових режимів» | чотири додано; правило не діє — [[Review/Findings]] F7 |
| `CLAUDE.md` · Code architecture | «~100 custom scripts» | 249 `.cs`, ~49 тис. рядків |
| `CLAUDE.md` · дерево | немає `Floor/`, `Ceiling/`, `Navigation/`, `Game/`, `Avatar/`, `UITutorial/` | усі існують (≈ 26 тис. рядків) |
| `CLAUDE.md` · імена | «currently `v_0.0.84`» | останній у репо `v_0.0.300`; приклад збірки `0.0.85` |
| `CLAUDE.md` · Source control | поточна гілка `Avatar` | гілка `NavMesh` |
| `InteractionModeManager.cs` (коментар enum) | `Navigation` — «bake and inspect the Unity NavMesh» | Unity NavMesh прибрано, власна сітка |
| Назви `NavMeshOverlay`, гілка `NavMesh` | NavMesh | власна розріджена сітка |
| Пам'ять: `navmesh-baking-is-in-builtin-module`, `navmesh-voxel-size-must-be-overridden`, `navmesh-thin-walls-need-3-voxels`, `navmesh-is-read-only-use-heightmesh` | поточні правила навігації | **історичні** — пояснюють, чому відмовились від NavMesh; позначити як архів |
| Пам'ять: `navigation-mode-architecture` | світові вершини навмеша, оверлей | частково застаріло |
| `RoomData.floorHeight` | поле збереження | мертве, лишене заради серіалізованої розкладки |
| `RoomData.cs` коментарі | `floor/ceiling/nav/air` «null у старих кімнатах» | `JsonUtility` дає порожній об'єкт, не null; завантаження перевіряє порожнечу |
| `README_Floor.md` | CDT-вставку (`EdgeInsertion`, `VertexInsertion`) «перевіряє тестовий набір» | у репозиторії тестів не було до Фази 0, а ніж прибрано остаточно: код мертвий (F14) |
| `CLAUDE.md` · Tests | «no tests exist» | тепер є `Assets/GAME/Tests/Editor` (105 тестів): оновити |

## Дія
1. Оновити `CLAUDE.md` (таблицю вище → правки) — **окремий коміт**.
2. Прогнати skill `consolidate-memory` по `memory/`: об'єднати/архівувати NavMesh-записи.
3. Додати у `Home.md` дату останнього звірення.
