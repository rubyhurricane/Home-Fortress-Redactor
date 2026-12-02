"""Generates docs/Modules/_catalog_*.md and docs/Review/Metrics.md from the C# sources.

Run from anywhere:  python -I docs/Meta/gen_docs.py
Overwrites ONLY the generated files; hand-written notes are never touched.
"""
import collections
import os
import pathlib
import re

OUT = pathlib.Path(__file__).resolve().parent.parent
ROOT = OUT.parent / "VRMP" / "VRMP" / "Assets" / "GAME" / "Scripts"

BAR = "\\|"  # an escaped pipe, safe inside a markdown table cell

decl = re.compile(
    r'^\s*(?:public |internal |private |protected |sealed |static |abstract |partial )*'
    r'(?:class|struct|enum|interface)\s+([A-Za-z_]\w*)', re.M)
tok = re.compile(r'\b[A-Za-z_]\w*\b')

files = sorted(p for p in ROOT.rglob("*.cs"))
src = {p: p.read_text(encoding="utf-8-sig", errors="replace") for p in files}
rel = lambda p: p.relative_to(ROOT).as_posix()
mod = lambda p: rel(p).split("/")[0] if "/" in rel(p) else "(root)"

types = {}
for p, t in src.items():
    for m in decl.finditer(t):
        types.setdefault(m.group(1), p)


def header(t):
    out = []
    for line in t.splitlines()[:25]:
        s = line.strip()
        if s.startswith("//"):
            s = s.lstrip("/").strip()
            if not s or re.match(r'^[\w/]+\.cs$', s) or set(s) <= set("-=_*"):
                continue
            out.append(s)
            if len(" ".join(out)) > 170:
                break
        elif out or s.startswith(("using", "namespace")):
            break
    h = " ".join(out)
    return (h[:200] + "…") if len(h) > 200 else h


fan_out = collections.defaultdict(set)
fan_in = collections.defaultdict(set)
for p, t in src.items():
    own = {n for n, q in types.items() if q == p}
    for n in set(tok.findall(re.sub(r'//.*', '', t))):
        q = types.get(n)
        if q and q != p and n not in own:
            fan_out[p].add(q)
            fan_in[q].add(p)

info = [dict(path=rel(p), mod=mod(p), lines=src[p].count("\n") + 1,
             types=[m.group(1) for m in decl.finditer(src[p])],
             head=header(src[p]), fout=len(fan_out[p]), fin=len(fan_in[p]))
        for p in files]

bymod = collections.defaultdict(list)
for i in info:
    bymod[i["mod"]].append(i)

(OUT / "Modules").mkdir(exist_ok=True)
(OUT / "Review").mkdir(exist_ok=True)

for m, items in sorted(bymod.items()):
    tot = sum(i["lines"] for i in items)
    L = ["---", "tags: [module, generated]", f"module: {m}", f"files: {len(items)}",
         f"lines: {tot}", "---", "", f"# Каталог `{m}`", "",
         "> [!info] Автогенеровано",
         f"> {len(items)} файлів, {tot} рядків. Таблицю створено `Meta/gen_docs.py` із "
         "шапок-коментарів у коді; не редагуй руками. Опис і рішення — в "
         "[[Architecture/Modules map]].", "",
         "| Файл | Рядків | Типи | Призначення (з шапки файлу) |", "|---|---:|---|---|"]
    for i in items:
        L.append(f"| `{i['path']}` | {i['lines']} | {', '.join(i['types'][:3])} | "
                 f"{i['head'].replace('|', BAR)} |")
    (OUT / "Modules" / f"_catalog_{m}.md").write_text("\n".join(L) + "\n", encoding="utf-8")

by = lambda key, n: sorted(info, key=lambda i: -i[key])[:n]
M = ["---", "tags: [metrics, generated]", "---", "", "# Метрики коду (автогенеровано)", "",
     "`fan-out` — від скількох інших файлів проєкту залежить файл; `fan-in` — скільки "
     "файлів залежать від нього (за збігом імен типів, груба оцінка).", "",
     "## Розмір модулів", "", "| Модуль | Файлів | Рядків |", "|---|---:|---:|"]
for m, items in sorted(bymod.items(), key=lambda kv: -sum(i["lines"] for i in kv[1])):
    M.append(f"| [[Modules/_catalog_{m}{BAR}{m}]] | {len(items)} | {sum(i['lines'] for i in items)} |")
M += ["", "## Найбільші файли", "", "| Файл | Рядків | fan-out | fan-in |", "|---|---:|---:|---:|"]
M += [f"| `{i['path']}` | {i['lines']} | {i['fout']} | {i['fin']} |" for i in by("lines", 20)]
M += ["", "## Найбільш залежні (fan-out)", "", "| Файл | fan-out | Рядків |", "|---|---:|---:|"]
M += [f"| `{i['path']}` | {i['fout']} | {i['lines']} |" for i in by("fout", 15)]
M += ["", "## Найбільш використовувані (fan-in)", "", "| Файл | fan-in |", "|---|---:|"]
M += [f"| `{i['path']}` | {i['fin']} |" for i in by("fin", 15)]
(OUT / "Review" / "Metrics.md").write_text("\n".join(M) + "\n", encoding="utf-8")

print(f"ok: {len(files)} files, {len(bymod)} modules")
