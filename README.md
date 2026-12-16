# OiynQ

OiynQ — Telegram-бот и Mini App для клубов настольных игр и кэмпов. Приложение ведёт каталоги и личные коллекции, помогает создавать сборы и записываться на них, хранит историю партий и предоставляет администраторам управление сообществами.

Проект состоит из одного приложения ASP.NET Core на .NET 10, React Mini App и PostgreSQL. Telegram доставляет объявления, уведомления и принимает голоса за предложенное в клубе время. Управление сообществами, создание сборов и запись участников находятся в Mini App.

## Основные понятия

- `OyinQCommunity` — привязка приложения к Telegram-группе. Поддерживаются режимы `Club` и `Camp`.
- `Participant` и личная коллекция глобальны и не зависят от выбранного сообщества.
- Клуб хранит авторитетную коллекцию; связанные клубы и кэмпы читают её через `SharedCollectionReader`. Личное владение и обещания привезти коробку на кэмп хранятся отдельно. Старые кэмпы без связи продолжают читать свой сохранённый каталог.
- `GameGathering` — единая модель сбора. Будущие сборы показываются в расписании, завершённые и отменённые сохраняются в истории.
- Завершённый сбор учитывается в истории партий, пока нет отметки «Игра не состоялась». Организатор или администратор может уточнить результат и состав.
- BGG — единственный внешний источник данных об играх. Недоступность BGG не должна ломать работу с уже сохранёнными данными.

Карту доменных правил и ссылки на подробные контракты см. в [AGENTS.md](AGENTS.md).

## Как подключить группу

Добавьте бота в Telegram-группу. В чат придёт кнопка «Подключить группу». Владелец или администратор этой группы нажимает её, выбирает клуб или кэмп и подтверждает создание. Получить ссылку ещё раз можно командой `/oiynq` в группе. В личном чате команда `/admin` открывает администрирование. Создатель получает права администратора OiynQ в этой группе. Для кэмпа затем откройте регистрацию в его настройках.

В клубе откройте «Коллекция» → «Импортировать коллекцию» → «Профиль OiynQ». Найдите участника по полному имени или Telegram @username и подтвердите добавление. Игры и подходящие дополнения копируются из сохранённой коллекции один раз. Для следующих добавлений повторите импорт. В связанном клубе коллекцию редактируют в клубе-источнике.

## Структура приложения

- `Program.cs` регистрирует сервисы, применяет миграции и подключает HTTP/Telegram и workers.
- `Features/MiniApp` — аутентифицированные маршруты; `MiniAppEndpointSupport` — общие проверки и ответы об ошибках. Доменные правила находятся в `Features/Collections`, `Catalog`, `Communities`, `Gatherings`, `Notifications` и `Admin`.
- `Integrations` — BGG-клиент и Telegram: команды, ссылки, публикации, доставка и выбор чатов/администраторов. Старые ссылки и callback подтверждения Camp-импорта читаются для совместимости; отдельного Telegram wizard нет.
- `MiniApp/src/app/App.tsx` выбирает сообщество и раздел. Административные коллекции и участники кэмпа находятся в `ClubCollection` и `CampParticipants`; мобильные панели используют `useMobileDialog`.
- PostgreSQL хранит очереди, аренды и результаты фоновой работы. Прогресс BGG-refresh сохраняется отдельно; коллекция и её версия публикуются один раз после завершения.

## Локальный запуск

Понадобятся:

- .NET SDK 10;
- Node.js 24 и npm;
- PostgreSQL;
- Telegram-бот для проверки реальной интеграции.

Минимальная конфигурация:

| Переменная | Хранение и назначение |
|---|---|
| `Database__ConnectionString` | Секрет: подключение PostgreSQL; обязательно |
| `Telegram__Token` | Секрет: токен бота; обязательно |
| `Telegram__WebhookSecret` | Секрет: обязателен в webhook-режиме |
| `Telegram__PublicBaseUrl` | Обычная конфигурация окружения: публичный HTTPS origin; обязателен и для polling, поскольку нужен Mini App |
| `Telegram__WebhookAlerts__ChatId` | Необязательный ID личного чата оператора. Без него уведомления получает единственный настроенный Super Admin |
| `Administration__SuperAdminTelegramUserIds` | Обычная серверная конфигурация: доверенные Telegram ID через запятую; в production укажите владельца |
| `OpenAI__ApiKey` | Необязательный runtime secret для кратких описаний игр |
| `OpenAI__MonthlyBudgetUsd` | Верхняя оценка расхода OiynQ за календарный месяц UTC, до 10 USD |
| `OpenAI__Enabled` | Включает фоновую генерацию. По умолчанию `false` |
| `OpenAI__AllowBggContent` | Разрешение на обработку источника BGG. В production OiynQ включено с разрешения BGG |
| `BoardGameGeek__ApiToken` | Необязательный секрет; без него сохранённые данные доступны, новые запросы BGG отключены |

Модель, ограничения расходов, подготовка источника и примеры объявлений приведены в [настройке описаний игр](docs/game-descriptions.md).

Секреты не должны попадать в Git. В Development бот использует long polling; production должен использовать webhook.

Для локального polling используйте отдельного тестового бота. При запуске polling приложение снимает webhook у бота с указанным токеном. Если личные команды замолчали, проверьте через Telegram `getWebhookInfo`, что адрес соответствует production, а также `pending_update_count` и `last_error_message`. Выводите только результат сравнения адреса — его путь содержит секрет.

В webhook-режиме OiynQ проверяет доставку обновлений и отправляет оператору уведомления о сбое и восстановлении. [Мониторинг Telegram webhook](docs/telegram-webhook-monitoring.md).

`Telegram:UseLongPolling` уже задан в appsettings для Development/Production;
production-переменная для polling не нужна. `CommunityBootstrap:CommunitiesJson`
необязателен и только добавляет отсутствующие сообщества; обычная работа использует БД.
`Gatherings:ScheduleConflictWarningWindowMinutes` имеет стандартное значение 120.
Предпочтения уведомлений и интервал повторного запроса набора игроков хранятся в БД;
периоды опроса workers и лимиты повторов заданы в коде, дополнительных env vars нет.
Единственный старый `Administration:BootstrapTelegramUserIds` сохраняется как
совместимый fallback владельца; новые установки используют `SuperAdminTelegramUserIds`.

Запуск backend:

```powershell
dotnet restore oyinQ.Bot.slnx
dotnet run --project oyinQ.Bot.csproj
```

Для отладки в Visual Studio выберите профиль `http`/`https` или `Container (Dockerfile)`. Для контейнерного профиля нужен запущенный Docker Desktop в режиме Linux containers; проект подключает Microsoft Visual Studio Container Tools как зависимость сборки. При ошибке запуска сначала проверьте `docker version`: должны отображаться Client и Server. PostgreSQL и секреты приложения настраиваются отдельно.

Запуск Mini App в отдельном терминале:

```powershell
Set-Location MiniApp
npm ci
npm run dev
```

Mini App открывается по адресу `http://127.0.0.1:5173/app/`. Сервер разработки
перенаправляет `/api` и `/privacy` на backend `http://127.0.0.1:5267` из профиля
`http`. Аутентификация по подписанным данным Telegram остаётся обязательной.

При старте backend применяет EF Core migrations до запуска HTTP и фоновых обработчиков. Ошибка миграции останавливает приложение.

## Проверка изменений

Перед коммитом выполняются команды, соответствующие затронутым областям. Перед выпуском обязателен полный набор:

```powershell
dotnet restore oyinQ.Bot.slnx
dotnet build oyinQ.Bot.slnx --configuration Release --no-restore
dotnet test oyinQ.Bot.slnx --configuration Release --no-build --no-restore

Set-Location MiniApp
npm ci
npm run check
npm test
npm run build
Set-Location ..

docker build -t oyinq-bot .
```

Дополнительно перед выпуском:

```powershell
./scripts/verify-release-input.ps1
```

Скрипт проверяет, что встроенные release resources существуют, отслеживаются Git и попадут в сборку из подготовленного индекса. Подробные ручные сценарии собраны в [docs/manual-verification.md](docs/manual-verification.md).

Для PostgreSQL-тестов задайте `OYINQ_TEST_POSTGRES` на отдельный локальный сервер
с правом создания БД. Тесты создают и удаляют только базы `oyinq_test_<guid>`.
Без этой переменной интеграционные тесты пропускаются. Для выпуска используйте PostgreSQL 17
и вместо обычного `dotnet test` воспроизведите проверку CI после сборки.

```powershell
$env:OYINQ_REQUIRE_POSTGRES_TESTS = 'true'
$result = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $result | Out-Null
dotnet test oyinQ.Bot.slnx -c Release --no-build --no-restore --list-tests > "$result/discovery.txt"
if ($LASTEXITCODE) { throw 'Не удалось получить список тестов' }
dotnet test oyinQ.Bot.slnx -c Release --no-build --no-restore --logger "trx;LogFileName=tests.trx" --results-directory $result
if ($LASTEXITCODE) { throw 'Тесты завершились с ошибкой' }
python scripts/verify-postgres-tests.py "$result/discovery.txt" "$result/tests.trx"
if ($LASTEXITCODE) { throw 'Нет полного подтверждения PostgreSQL-тестов' }
```

Используйте PowerShell 7 и Python 3.9+. Проверка сверяет с отчётом все найденные
сценарии PostgreSQL, включая отдельные варианты параметризованных тестов.
Для проверки повтора создания сбора после потери ответа сопоставьте
`GatheringDraft.test.tsx` (форма и имитация API с перезагрузкой модулей)
и `ConcurrentCreationOperationCommitsOneGatheringAndReplaysWithoutBgg`
(один сохранённый сбор при конкурентных запросах и чтении через новый контекст).

Frontend typecheck запрещает неиспользуемые импорты и параметры.
Артефакты `output/`, `.playwright-cli/` и индекс `.codegraph/` не входят в сборку.

## Документация

Документы разделены по назначению, чтобы правила не приходилось синхронизировать в нескольких местах:

| Документ | Назначение |
|---|---|
| [AGENTS.md](AGENTS.md) | Канонические архитектурные и процессные правила |
| [CHANGELOG.md](CHANGELOG.md) | Единая история пользовательских изменений; эти данные показывает раздел «Что нового?» |
| [docs/manual-verification.md](docs/manual-verification.md) | Общий чек-лист ручной и интеграционной проверки |
| [docs/camp-participants.md](docs/camp-participants.md) | Таблица участников кэмпа, Excel/CSV и отправка администратору в личный чат |
| [docs/database-rollout.md](docs/database-rollout.md) | Безопасная репетиция миграций и выпуск схемы PostgreSQL |
| [docs/botfather-setup.md](docs/botfather-setup.md) | Ручные настройки профиля бота и Main Mini App |
| [docs/planning-notifications-plays.md](docs/planning-notifications-plays.md) | Жизненный цикл сборов, планирование, доставка уведомлений, история партий и экспорт в BG Stats |
| [docs/wishlist-recruitment.md](docs/wishlist-recruitment.md) | Хотелки и групповые напоминания о наборе игроков |
| [docs/club-collection-revisions.md](docs/club-collection-revisions.md) | Общие коллекции, версии, атомарное обновление BGG |
| [docs/connected-planning.md](docs/connected-planning.md) | Повтор создания сбора, голосование и доставка объявлений |
| [Data/Imports/RollMove/README.md](Data/Imports/RollMove/README.md) | Одноразовое восстановление и сверка каталога RollMove |

`docs/releases/` содержит исторические встроенные объявления и остаётся в Git. Текущий текст для групп автоматически берётся из последней датированной записи `CHANGELOG.md`.

## Выпуски

Любая пользовательская функция, заметное UX-изменение, исправление ошибки или изменение поведения до завершения работы получает запись в [CHANGELOG.md](CHANGELOG.md). Это единый источник данных для страницы «Что нового?» и предпросмотра группового объявления. После развёртывания последняя запись доступна для подтверждения рассылки; отдельный текст выпуска и ручное обновление даты в коде не нужны.

Чистый рефакторинг и обслуживание репозитория без пользовательского эффекта отдельной записи не требуют.

## Развёртывание

Контейнер слушает `PORT`, который предоставляет платформа; локальный fallback — `8080`. Production использует PostgreSQL и webhook. Порядок обновления базы, включая обязательную остановку старых экземпляров при несовместимой миграции, описан только в [docs/database-rollout.md](docs/database-rollout.md).

Реальные BGG, Telegram, BG Stats и production-копия базы не проверяются модульными тестами. Их необходимо проверять отдельными staging-сценариями из общего чек-листа.
