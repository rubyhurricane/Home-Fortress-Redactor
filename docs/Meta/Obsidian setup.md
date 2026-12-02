---
tags: [meta]
---

# Підключення до Obsidian

## Де сховище
`VR_BASE_GAME/docs/` — окрема тека поза `Assets/`. Всередині `Assets/` Unity створює `.meta` для кожного `.md`, а `Library/` у корені репозиторію зробив би сховище непридатно великим.

## Відкрити
Obsidian → **Open folder as vault** → `D:\My_Unity\VRGAME\VR_BASE_GAME\docs` → довірити плагіни не потрібно (використані лише вбудовані: вікі-посилання, callouts, frontmatter, граф).

## Рекомендовані (необов'язкові) налаштування
- *Files & Links* → *Use wikilinks* — увімкнено (замовчування).
- *Core plugins* → Graph view, Backlinks, Outline, Tags.
- Community: **Dataview** — таблиця знахідок за `status/тегами`; **Obsidian Git** — автокоміт нотаток.

## Структура
```
docs/
├─ Home.md                  ← MOC, почни тут
├─ Architecture/            ← ручні нотатки
├─ Modules/                 ← ручні нотатки + _catalog_* (генеровані)
├─ Review/                  ← Findings, Optimization, Roadmap, Doc drift, Metrics
├─ Meta/                    ← цей файл
└─ agent-tasks/             ← раніше існувало, не чіпав
```

## Оновлення генерованого
`Modules/_catalog_*.md` та `Review/Metrics.md` створює скрипт аналізу (парсить шапки `.cs` і рахує залежності між файлами). Скрипт збережено як `docs/Meta/gen_docs.py`; запуск:

```bash
python -I docs/Meta/gen_docs.py
```
Генероване **перезаписується**; ручні нотатки (`Architecture/`, `Modules/<Name>.md`, `Review/Findings.md`…) — ні.

## Правила
- Ручна нотатка = *чому* і *що не так*; факти «що в файлі» — у каталогах.
- Кожна знахідка має ID `F<n>`, на нього посилаються з модулів.
- Нічого з `docs/` не збирається в Unity — тека поза проєктом.
