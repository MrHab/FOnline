# gari — игровой размер логова

![Логово рядом со взрослой особью](scale-three-quarter.png)

Увеличение **×6** разрешено пользователем; размер запечён в геометрию.
Габариты XYZ Blender: **9.16 × 11.35 × 4.14 м**. Существо рядом: **0.47 × 1.90 × 1.10 м**, исходный размер сохранён.

- [gari-lair.glb](gari-lair.glb) — увеличенная модель; узлы имеют масштаб 1.
- [gari-lair.blend](gari-lair.blend) — редактируемая сборка без студии и сравнительного существа.
- [Вид спереди](scale-front.png), [вид сверху](scale-top.png).
- [Измерения](technical-report.json), [проверка готовой сетки](verification.json).

Исходная принятая скульптура и Rodin-исходник не изменены. Рендеры сделаны в Blender, не в игре.
Существо стоит рядом для сравнения: это не проверка пути выхода из логова.
**Подключено в Unity:** Resources `RealmOfAshes/LairModels/gari`, общие серверные боксы, точки выхода и дальнее отсечение. [Приёмка](../../../lair-review/unity-integration/README.md).
Коллизии используют отдельные авторские боксы; manifold-топология арт-сетки этим не утверждается.

Пересборка: `blender --background --threads 6 --python tools/blender/size_lair_candidates.py -- --root D:/FOnline --species gari`.
Проверка: `node tools/check-lair-game-scale.js`. API-кредиты не расходуются.
