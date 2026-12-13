# Работа с «Кромкой» через Codex

- Репозиторий проекта: <https://github.com/MrHab/FOnline>
- Основная ветка: `main`
- Публичная игра: <https://rangir.ru>

## Codex Cloud: работа с любого компьютера

Codex Cloud удобнее всего для перехода между компьютерами: исходники, ветки и
результаты работы хранятся в GitHub, а выполнение происходит в отдельной
облачной среде.

Один раз в настройках Codex:

1. Подключите GitHub-аккаунт `MrHab`.
2. Создайте облачную среду для репозитория `MrHab/FOnline`.
3. Выберите Node.js 22.
4. Укажите setup-команду `npm ci`.
5. Для обновления кешированной среды используйте maintenance-команду `npm ci`.

После этого на любом компьютере достаточно войти в тот же аккаунт, открыть
Codex, выбрать `MrHab/FOnline`, нужную ветку и режим **Cloud**. Корневой
`AGENTS.md` автоматически сообщает Codex структуру проекта и обязательные
проверки.

Не добавляйте в облачную среду production-пароли или содержимое
`/var/lib/realm-of-ashes`. Для обычной разработки проекту секреты не нужны.

## Локальная работа на новом компьютере

Установите Git и Node.js 22, затем выполните:

```bash
git clone https://github.com/MrHab/FOnline.git
cd FOnline
npm ci
npm start
```

Откройте клонированную папку `FOnline` как проект Codex. Локальный сервер будет
доступен по адресу <http://127.0.0.1:3000>.

Перед началом новой задачи:

```bash
git switch main
git pull --ff-only origin main
git switch -c agent/short-description
```

После изменений запустите проверки только затронутых систем. Выбирайте
узкий `npm run check:*` или отдельный поведенческий сценарий, если команда
охватывает много постороннего. Повторять уже пройденную проверку нужно только
после правки, которая влияет на её результат. Полный `npm run check` нужен
для релизной проверки, явного запроса или обязательного CI-гейта.

После целевых проверок:

```bash
git status
git add <нужные-файлы>
git commit -m "Краткое описание"
git push -u origin HEAD
```

После этого создайте pull request в `main`. Не работайте с одной незапушенной
веткой попеременно на нескольких компьютерах: сначала отправьте изменения в
GitHub, затем получите их на другом устройстве.

## Проверки перед публикацией

В pull request GitHub запускает четыре группы параллельно на отдельных машинах.
Итоговый статус `check` требует успешного результата каждой группы. При сбое
инфраструктуры можно перезапустить только упавшие группы через **Re-run failed jobs**.
Для исправления ошибки в коде отправьте новый коммит. Не дублируйте на рабочем ПК
уже пройденную проверку того же кода.

Группы собираются из `npm run check`, проверок сетевого транспорта, двоичных
кадров и снимка SPECIAL. Одинаковые команды выполняются один раз. Варианты
запуска с разными аргументами считаются отдельными проверками. Список можно
посмотреть без запуска тестов.

```bash
npm run check:release -- --list
npm run check:release -- --group gameplay --list
```

Для локального воспроизведения запустите `npm ci` в чистой рабочей копии с
Git LFS и подготовьте модели командой `npm run build:models-lite`. Затем выполните
`npm run check:release -- --group zones` для нужной группы (`gameplay`, `zones`,
`sites` или `simulation`). Без `--group` команда выполняет весь набор последовательно.
В журнале указаны время и точная команда каждого сценария.

Проверки GitHub не собирают клиент Unity. Если менялись только инструменты
проверки, пересобирать WebGL из-за них не требуется. Для изменений клиента
сохраняются проверки компиляции, пробы Unity и проверка соответствия данных.
После изменений визуала или управления проверьте ту же сборку WebGL на ПК
и в мобильном альбомном режиме. Если при загрузке оборвалась связь, перед
повтором сверьте коммит и контрольные суммы уже проверенного пакета.

## Локальная проверка новой WebGL-сборки

Для просмотра новой сборки без замены `public/unity` используйте отдельный
пункт Unity **Realm of Ashes → Build staged WebGL review** или batch-команду:

```powershell
& '<путь к Unity.exe версии 6000.5.8f1>' -batchmode -quit `
  -projectPath 'D:\FOnline\unity-client' -buildTarget WebGL `
  -executeMethod RealmOfAshes.EditorTools.RoaWebGlStagingBuild.Build `
  -logFile 'D:\FOnline\unity-client\Logs\staged-webgl-build.log'
```

Готовый клиент находится в `unity-client/Builds/WebGlReview`, результат сборки —
в `unity-client/Logs/staged-webgl-review-build.json`. Эти каталоги игнорируются
Git. Для проверки в браузере запустите **отдельный** сервер с временными
сохранениями и свободным портом; обычный процесс на `3000` продолжит отдавать
`public/unity`:

```powershell
$env:PORT = '3100'
$env:DATA_DIR = Join-Path $env:TEMP ('roa-webgl-review-' + [guid]::NewGuid().ToString('N'))
$env:ROA_UNITY_REVIEW_BUILD_DIR = 'D:\FOnline\unity-client\Builds\WebGlReview'
node server.js
```

Откройте <http://127.0.0.1:3100/>. В этом режиме сервер слушает только
`127.0.0.1`, а `/unity` целиком берётся из указанного каталога: отсутствующий
файл не подменяется старым из `public/unity`. Файлы `/unity` в этом режиме
отдаются с `Cache-Control: no-store`, чтобы пересборка не смешивалась с кешем.
Проверка маршрута и соединения:
`node tools/check-webgl-review-mount.js`.

## Что не должно попадать в GitHub

- `.env` и любые секреты;
- `data/users.json`, `data/saves.json`, `data/wasteland-sim.json`, `data/danger-ecology.json`;
- журналы `*.log`;
- `node_modules/`;
- локальные резервные копии;
- production-данные из `/var/lib/realm-of-ashes`.

Эти пути уже исключены правилами `.gitignore`.

## Ручное обновление production-сервера

Обновляйте VPS только после того, как нужные изменения прошли проверки и
попали в `main`.

Подключитесь:

```powershell
ssh root@104.171.132.170
```

На VPS проверьте отсутствие локальных изменений и обновите код:

```bash
runuser -u realm -- git -C /opt/realm-of-ashes status --short
runuser -u realm -- git -C /opt/realm-of-ashes pull --ff-only origin main
runuser -u realm -- env HOME=/var/lib/realm-of-ashes \
  npm --prefix /opt/realm-of-ashes ci --omit=dev
runuser -u realm -- env HOME=/var/lib/realm-of-ashes \
  npm --prefix /opt/realm-of-ashes run check:server
install -m 644 \
  /opt/realm-of-ashes/deploy/nginx/realm-of-ashes.locations.conf \
  /etc/nginx/snippets/realm-of-ashes.locations.conf
nginx -t
systemctl reload nginx
systemctl restart realm-of-ashes
systemctl is-active realm-of-ashes
curl -fsS https://rangir.ru/health
```

Первая команда не должна выводить изменённые файлы. Если вывод есть, остановите
обновление и сначала разберитесь с локальными изменениями на VPS.

Аккаунты, персонажи и симуляция хранятся отдельно:

```text
/var/lib/realm-of-ashes/data
```

Обычный `git pull` их не затрагивает.

В `/etc/realm-of-ashes.env` явно оставляйте production dev-контур закрытым:

```text
NODE_ENV=production
DEV_API_MODE=disabled
```

Штатный Nginx дополнительно возвращает `404` для `/api/dev/*`.
Если для непубличного прямого канала используется token-режим,
`DEV_ADMIN_TOKEN` должен содержать не менее 32 UTF-8 байт. Не добавляйте его в
репозиторий или команды shell history.

## Email и восстановление пароля

Регистрация требует уникальный email. Ссылки восстановления отправляются через SMTP,
настроенный только на production-сервере. Добавьте в окружение systemd-службы:

```text
PUBLIC_GAME_URL=https://rangir.ru
SMTP_URL=smtps://SMTP_USER:URL_ENCODED_PASSWORD@smtp.example.com:465
MAIL_FROM=Realm of Ashes <noreply@example.com>
```

После изменения окружения выполните:

```bash
systemctl daemon-reload
systemctl restart realm-of-ashes
```

Для старого аккаунта без email или при утерянном пароле администратор может назначить
email и пароль непосредственно на VPS, не помещая пароль в историю команд:

```bash
read -rsp "Новый пароль: " REALM_NEW_PASSWORD
echo
export REALM_NEW_PASSWORD
runuser -u realm -- env HOME=/var/lib/realm-of-ashes \
  DATA_DIR=/var/lib/realm-of-ashes/data \
  REALM_NEW_PASSWORD="$REALM_NEW_PASSWORD" \
  npm --prefix /opt/realm-of-ashes run admin:account -- \
  --login MrHab --email owner@example.com
unset REALM_NEW_PASSWORD
systemctl restart realm-of-ashes
```
