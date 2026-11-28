# Administrative recruitment requests

«Уведомления» in both Club and Camp administration contains individual recruitment announcements and the existing community digest. `RecruitmentDigestService.RequestAsAdminAsync` calls canonical `IAdminAuthorizationService` for the exact community on every request. Global Super Admin access requires no membership; normal admins require both the persisted permission and live Telegram administrator status.

Admin requests do not require an organizer-owned trigger gathering. They require an active, undeleted community (an active, unexpired Camp) and at least one open upcoming gathering with free seats including guest occupancy. Camp administrator requests cover all upcoming Camp gatherings; Club administrator and organizer requests retain the 36-hour horizon. Organizer triggers must still be below desired occupancy.

`RecruitmentDigest.IncludeAllUpcoming` persists the Camp administrator scope through queueing, preparation, ranking, formatting and send-boundary revalidation. The additive `CampAdminRecruitmentScope` migration defaults existing rows to false. The 36-hour expiration of a queued request remains a delivery freshness limit, independent of the gathering horizon.

Both digest routes reserve the same community cooldown and outbox under `CommunityMutationLock`. Manual requests retain their existing scope. Administrators may also enable a weekly weekend digest. Configure its weekday and local time in «Уведомления → Дайджест на выходные». Friday at 18:00 is the initial choice. New communities start with the schedule disabled.

The scheduled selection covers open gatherings with seats on the local Saturday and Sunday of the scheduled week. Each midnight is converted separately. A skipped wall time moves to the first valid minute, a repeated time uses its first occurrence. Empty weekends produce no group message. The persisted due instant and unique community/weekend key prevent duplicate reservations. The worker revalidates before sending. Manual requests and scheduled digests share the existing cooldown.

## Индивидуальные объявления

Для каждого сообщества автоматический поиск включён по умолчанию за 12 часов до сбора. В «Уведомления → Поиск игроков» администратор может выбрать срок от 1 до 168 часов, использовать место публикации сборов или выбрать другую доступную тему той же группы. Здесь же доступны предпросмотр, явная отправка и история с ошибками.

`RecruitmentAnnouncementService` находит открытые будущие сборы с занятыми местами ниже желаемого числа. Организатор, гости и подтверждённые участники входят в состав. Очередь ожидания мест не занимает. При недоборе до минимума сбор получает первый приоритет. Планировщик сравнивает UTC-время начала с текущим временем, поэтому перенос до отправки передвигает срок, а после простоя учитываются только предстоящие игры. Поздно созданный сбор с исходным объявлением не получает его дубль.

`RecruitmentDigests.GatheringId` связывает индивидуальную публикацию со сбором. Прежние записи без этой ссылки остаются дайджестами. Частичный уникальный индекс допускает одну автоматическую запись на сбор. Отдельная ручная отправка использует общий интервал ручных запросов сообщества. Одна очередь обслуживает подготовку адреса, захват попытки, повторную проверку времени и состава перед отправкой и сохранение результата. После потери подтверждения Telegram история показывает неопределённый результат. Смена времени и перезапуск не возобновляют такую отправку.

Mini App nested gathering, game and admin screens use Telegram's header back button with an in-page fallback outside Telegram. The bot username in Telegram's bottom chrome is not application HTML and has no supported hide control; do not obscure it or force fullscreen to remove it.

## Shared candidate selection and CI verification

`GatheringRecruitment.CandidatePredicate` owns the upcoming time/status rule for both SQL selection and in-memory ranking. `LoadCandidatesAsync` is shared by request validation and both worker preparation checks. Change this owner when changing the eligibility window; do not add endpoint or worker copies. Organizer eligibility, Camp administrator scope, cooldown, and request expiration remain distinct policies.

CI provisions a disposable PostgreSQL service and requires `OYINQ_TEST_POSTGRES`. With `OYINQ_REQUIRE_POSTGRES_TESTS=true`, missing configuration fails discovery. The TRX report guard additionally requires every discovered PostgreSQL integrity test to pass. Local runs may omit PostgreSQL, but skipped integration tests do not validate database behavior.
