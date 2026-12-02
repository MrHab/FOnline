# Проверка анимаций существ

12 сборок, 89 клипов, 16 маршрутов атак.
Проверены восемь игровых боевых видов, небоевой Крысюк и три новых
отдельных кандидата: Складень, корова-Фонарник, Выжженный без одежды.

## Результаты

| Сборка | Клипов | Приёмов | Unity |
|---|---:|---:|---|
| Выжженный | 7 | 1 | [PASS](burned-unity.json) |
| Складень | 8 | 2 | [PASS](fold-unity.json) |
| Гарь | 7 | 1 | [PASS](gari-unity.json) |
| Рыхляк | 9 | 2 | [PASS](rykhlyak-unity.json) |
| Слухач | 7 | 1 | [PASS](listener-unity.json) |
| Плакальщик | 8 | 2 | [PASS](mourner-unity.json) |
| Фонарник | 7 | 1 | [PASS](lantern-unity.json) |
| Пыльник | 8 | 2 | [PASS](dustling-unity.json) |
| Крысюк | 6 | 0 | [PASS](rat-unity.json) |
| Новый Складень | 8 | 2 | [PASS](fold-reference-unity.json) |
| Корова-Фонарник | 7 | 1 | [PASS](lantern-cow-unity.json) |
| Выжженный без одежды | 7 | 1 | [PASS](burned-bare-unity.json) |

[Все фазы desktop](desktop-poses.png) · [Все фазы mobile landscape](mobile-poses.png)

Это кадры работающей постановочной сцены Unity Play Mode: настоящий
GLTFast, Legacy Animation и runtime-плеер RoaEnemies. Между фазами
пропускается игровой кадр, чтобы GPU обновил скелет; изображения не являются
концептами или Blender-рендерами. Проверяются реальные деформированные
вершины, одноразовые атаки, смерть и момент контакта при поздних пакетах.

Отдельные Node-проверки воспроизводят GLB и проверяют уникальное движение
нужных суставов, направление тяжёлого удара и заднего защитного удара.
Сетевой сценарий подтверждает авторские attackId и окна замаха на настоящем
изолированном сервере, включая /health и Socket.IO.

## Воспроизведение

```powershell
node tools/check-creature-combat-animations.js
```

Меню Unity: **Realm of Ashes → Checks → Creature combat animations in Play Mode**.
Для адресного прогона можно перечислить ID сборок в
`unity-client/Library/creature-animation-selection.json`; отсутствие файла
означает все сборки. После проверок:

```powershell
node tools/finalize-creature-animation-review.js
```

## Границы проверки

Новые три внешности анимированы как отдельные ассеты и пока не подменяют
игровые модели. Их одежда/оборудование и публикация в мире этим этапом
не принимаются. Бой 100 игроков и физическое мобильное устройство
не проверялись; mobile landscape — камера Unity на 896×414.
