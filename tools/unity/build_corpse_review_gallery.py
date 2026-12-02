"""Render the selected native acceptance report as a local review gallery."""

import argparse
import hashlib
import html
import json
import os
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
REVIEW = ROOT / "art/reviews/creature-ragdoll"
LABELS = dict(burned="Выжженный", fold="Складень", rykhlyak="Рыхляк",
              listener="Слухач", mourner="Плакальщик", lantern="Фонарник",
              dustling="Пыльник", rat="Крыса")
TERRAIN = dict(ground="Земля", slope="Склон", stairs="Лестница", wall="Стена")


def esc(value):
    return html.escape(str(value), quote=True)


def href(path):
    absolute = (ROOT / path).resolve()
    if not absolute.is_relative_to(ROOT / "art/reviews"):
        raise ValueError("Gallery path leaves reviews: " + path)
    return Path(os.path.relpath(absolute, REVIEW)).as_posix()


def case_card(case):
    scene = TERRAIN.get(case["scenario"], case["scenario"])
    title = scene + (" · стресс" if case["stress"] else " · естественное падение")
    messages = list(case.get("issues") or [])
    if case.get("error"):
        messages.append(case["error"])
    figures = []
    for image in case.get("images", []):
        target = esc(href(image["path"]))
        figures.append(f'<figure><a href="{target}"><img loading="lazy" src="{target}" '
                       f'alt="{esc(title + " · " + image["kind"])}"></a>'
                       f'<figcaption>{esc(image["kind"])} · SHA-256 {esc(image["sha256"][:12])}</figcaption></figure>')
    return (f'<article><h3>{esc(title)} <span class="{esc(case["status"].lower())}">{esc(case["status"])}</span></h3>'
            f'<p>{esc(" · ".join(messages))}</p><div class="pictures">{"".join(figures)}</div></article>')


def species_section(item):
    species = item["species"]
    label = LABELS.get(species, species)
    report = item.get("selectedReport")
    report_link = (f'<a href="{esc(href(report))}">Выбранный native-отчёт</a>' if report else "Отчёт ещё не выбран")
    notes = list(item.get("issues", []))
    if item.get("mixedRunSelection"):
        notes.append("Восемь случаев выделены из общего запуска с FAIL по другим видам")
    if not item.get("wholeRecipeHashMatchesNow", True):
        notes.append("Общий хэш рецепта изменился после native-запуска")
    if not item.get("wholeCatalogHashMatchesNow", True):
        notes.append("Общий хэш каталога изменился после native-запуска")
    cards = "".join(case_card(case) for case in item.get("cases", []))
    return (f'<section id="{esc(species)}"><h2>{esc(label)} · {esc(item["status"])} '
            f'<small>{item["passCount"]}/8 случаев</small></h2><p>{report_link}</p>'
            f'<p class="notes">{esc(" · ".join(notes))}</p><div class="grid">{cards}</div></section>')


def human_figure(relative, caption):
    path = ROOT / relative
    if not path.is_file():
        return ""
    target = esc(href(relative))
    image_sha = hashlib.sha256(path.read_bytes()).hexdigest()[:12]
    return (f'<figure><a href="{target}"><img loading="lazy" src="{target}" alt="{esc(caption)}"></a>'
            f'<figcaption>{esc(caption)} · SHA-256 {image_sha}</figcaption></figure>')


def human_actor_card(pass_index, sex, scene, recapture):
    base = f'art/reviews/human-equipment-ragdoll/pass-{pass_index}'
    title = f'{"Мужчина" if sex == "male" else "Женщина"} · {TERRAIN[scene]}'
    pictures = []
    for variant, caption in (("desktop", "Desktop 1600×900"),
                             ("mobile", "Mobile 844×390"), ("stress", "Угловая нагрузка")):
        filename = f'{sex}-{scene}-{variant}.png'
        preferred = f'{base}/wall-recapture/{filename}' if recapture and scene == "wall" else None
        selected = preferred if preferred and (ROOT / preferred).is_file() else f'{base}/{filename}'
        picture = human_figure(selected, title + " · " + caption)
        if picture:
            pictures.append(picture)
    return f'<article><h3>{esc(title)}</h3><div class="pictures">{"".join(pictures)}</div></article>'


def valid_wall_recapture(pass_index):
    path = ROOT / f'art/reviews/human-equipment-ragdoll/pass-{pass_index}/wall-recapture/report.json'
    if not path.is_file():
        return None
    report = json.loads(path.read_text(encoding="utf-8-sig"))
    if (report.get("status") == "PASS" and report.get("equipmentPass") == pass_index and
            report.get("scenarioFilter") == "wall" and report.get("expectedActorCount") == 2 and
            len(report.get("actors", [])) == 2):
        return path
    return None


def race_section():
    base = 'art/reviews/human-equipment-ragdoll/race'
    path = ROOT / base / 'report.json'
    if not path.is_file():
        return '<details><summary>Смерть во время загрузки экипировки · отчёт пока отсутствует</summary></details>'
    report = json.loads(path.read_text(encoding="utf-8-sig"))
    race = report.get('equipmentRace') or {}
    race_pass = (report.get('status') == 'PASS' and race.get('actualAsyncLoad') is True and
                 race.get('pendingFrameObserved') is True and race.get('revivalRestoredOriginalSkins') is True)
    captions = [('male-ground-desktop.png', 'Мужчина · desktop'),
                ('male-ground-mobile.png', 'Мужчина · mobile'),
                ('male-ground-stress.png', 'Мужчина · стресс'),
                ('ground-during-fall.png', 'Падение при загрузке'),
                ('female-ground-desktop.png', 'Женщина · desktop'),
                ('female-ground-mobile.png', 'Женщина · mobile')]
    pictures = ''.join(human_figure(f'{base}/{name}', caption) for name, caption in captions)
    link = esc(href(f'{base}/report.json'))
    return (f'<details><summary>Смерть во время асинхронной загрузки · '
            f'{"PASS" if race_pass else "НЕ ПОДТВЕРЖДЕНО"}</summary>'
            f'<p><a href="{link}">Отдельный native race report</a>. '
            f'Реальный ожидающий кадр: {esc(race.get("pendingFrameObserved"))}; '
            f'повторно связаны {esc(race.get("reboundSkinCount", "—"))} скина; '
            f'восстановление после оживления: {esc(race.get("revivalRestoredOriginalSkins"))}.</p>'
            f'<div class="pictures">{pictures}</div></details>')


def human_section(human):
    rows = []
    details = []
    for item in human["passes"]:
        pass_index = item["pass"]
        report = href(item["report"])
        rows.append(f'<tr><td>{pass_index}</td><td>{esc(item["status"])}</td>'
                    f'<td>{esc(item.get("actorCount", "—"))}/8</td>'
                    f'<td>{esc(item.get("observedCandidateCount", "—"))}</td>'
                    f'<td><a href="{esc(report)}">native report</a></td>'
                    f'<td>{esc(" · ".join(item.get("issues", [])))}</td></tr>')
        recapture = valid_wall_recapture(pass_index) if pass_index in (0, 1) else None
        cards = ''.join(human_actor_card(pass_index, sex, scene, recapture)
                        for scene in TERRAIN for sex in ('male', 'female'))
        recapture_link = (f' · <a href="{esc(href(recapture.relative_to(ROOT).as_posix()))}">'
                          'дополнительная проверка стены</a>' if recapture else '')
        details.append(f'<details><summary>Pass {pass_index} · {esc(item["status"])} · '
                       f'{esc(item.get("actorCount", "—"))}/8 актёров</summary>'
                       f'<p><a href="{esc(report)}">Полный native report</a>{recapture_link}. '
                       'Стена в первых двух проходах показана по отдельной повторной съёмке, '
                       'когда она завершена.</p><div class="grid">'
                       f'{cards}</div></details>')
    return (f'<section id="human"><h2>Человеческие экипировки · {esc(human["status"])}</h2>'
            f'<p>Уникальных подтверждённых активных ключей: {human["observedUnionCount"]}/42. '
            'Строки с FAIL не входят в объединённое покрытие.</p><div class="table-wrap"><table>'
            '<thead><tr><th>Pass</th><th>Статус</th><th>Актёры</th><th>Ключи</th><th>Отчёт</th><th>Пробелы</th></tr></thead>'
            f'<tbody>{"".join(rows)}</tbody></table></div><p class="notes">'
            f'{esc(" · ".join(human.get("issues", [])))}</p>{"".join(details)}{race_section()}</section>')


def build(report):
    nav = "".join(f'<a href="#{esc(key)}">{esc(label)}</a>' for key, label in LABELS.items())
    nav += '<a href="#human">Экипировки</a>'
    sections = "".join(species_section(item) for item in report["creatures"]) + human_section(report["human"])
    coverage = report["creatureCoverage"]
    return f'''<!doctype html><html lang="ru"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Кромка — native acceptance тел</title><style>
*{{box-sizing:border-box}}body{{margin:0;background:#151b1f;color:#e9e6dd;font:16px system-ui}}header,main{{max-width:1500px;margin:auto;padding:24px}}h1{{margin:0 0 12px}}nav{{display:flex;gap:8px;flex-wrap:wrap;position:sticky;top:0;background:#1b2428f2;padding:12px;z-index:1}}a{{color:#e2c582}}nav a{{padding:8px;text-decoration:none}}section{{scroll-margin-top:70px;margin-bottom:46px}}small{{font-size:16px;font-weight:400;color:#a6b7ba}}.grid{{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:18px}}article{{background:#222b2f;padding:14px;border:1px solid #3d4b50}}h3{{margin:0}}span{{float:right}}.pass{{color:#9fd3a3}}.incomplete,.fail,.missing{{color:#efa799}}.pictures{{display:grid;grid-template-columns:repeat(auto-fit,minmax(180px,1fr));gap:8px}}figure{{margin:12px 0 0}}img{{display:block;width:100%;height:auto}}figcaption{{font-size:12px;color:#9dabb0;margin-top:5px}}p{{line-height:1.5}}.notes{{color:#d5bba2}}table{{border-collapse:collapse;width:100%}}th,td{{border:1px solid #3d4b50;padding:8px;text-align:left;vertical-align:top}}.table-wrap{{overflow:auto}}details{{margin:16px 0;padding:12px;background:#1e282c;border:1px solid #3d4b50}}summary{{cursor:pointer;font-weight:650}}details .grid{{margin-top:12px}}@media(max-width:800px){{.grid{{grid-template-columns:1fr}}header,main{{padding:12px}}}}
</style><header><h1>Native acceptance тел</h1><p>Состояние: <strong>{esc(report['status'])}</strong>. Виды: {coverage['passedSpecies']}/8, проверки: {coverage['passedCases']}/64. Человеческие активные экипировки: {report['human']['observedUnionCount']}/42.</p>
<p>Случаи взяты из выбранных реальных Unity-отчётов. Кадры — существующие файлы с указанным хэшем; связь кадра с run ID не подтверждена криптографически. <a href="acceptance-report.json">Машинный отчёт</a>.</p></header><nav>{nav}</nav><main>{sections}</main></html>'''


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--report", type=Path, default=REVIEW / "acceptance-report.json")
    parser.add_argument("--output", type=Path, default=REVIEW / "index.html")
    args = parser.parse_args()
    report = json.loads(args.report.read_text(encoding="utf-8-sig"))
    args.output.write_text(build(report), encoding="utf-8")
    print(f"Gallery: {report['status']}; {report['creatureCoverage']['passedSpecies']}/8 species")


if __name__ == "__main__":
    main()
