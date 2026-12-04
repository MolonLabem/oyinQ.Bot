using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;

namespace oyinQ.Bot.Features.PublicSite;

public static class PrivacyPolicyPage
{
    public const string Path = "/privacy";
    public const string OpenMiniAppPath = "/privacy/open";
    public const string LastUpdated = "27 ноября 2026 года";

    public static async Task HandleAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.WriteAsync(BuildHtml(), context.RequestAborted);
    }

    public static async Task<IResult> OpenMiniAppAsync(PublicMiniAppLink link, CancellationToken cancellationToken)
    {
        var url = await link.GetAsync(cancellationToken);
        return url is not null ? Results.Redirect(url) : Results.Content(
            "Не удалось открыть OiynQ автоматически. Откройте бота в Telegram и нажмите «Открыть OiynQ».",
            "text/plain; charset=utf-8", statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    public static string BuildHtml() => $$"""
        <!doctype html>
        <html lang="ru">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <meta name="color-scheme" content="light dark">
          <title>Политика конфиденциальности — OiynQ</title>
          <style>
            :root { color-scheme: light dark; --bg:#f4f6f8; --surface:#fff; --text:#18202b; --muted:#637083; --accent:#2b66ba; --line:#dce2ea; }
            @media (prefers-color-scheme:dark) { :root { --bg:#111318; --surface:#1b1f27; --text:#f2f4f7; --muted:#aab3c1; --accent:#78aaf0; --line:#303744; } }
            * { box-sizing:border-box; }
            body { margin:0; background:var(--bg); color:var(--text); font:16px/1.62 system-ui,-apple-system,"Segoe UI",sans-serif; }
            main { width:min(820px,calc(100% - 28px)); margin:28px auto 64px; padding:clamp(22px,5vw,48px); background:var(--surface); border:1px solid var(--line); border-radius:20px; box-shadow:0 18px 55px rgb(0 0 0 / .08); }
            h1 { margin:0 0 6px; font-size:clamp(1.5rem,5vw,2.55rem); line-height:1.15; overflow-wrap:anywhere; text-wrap:balance; }
            h2 { margin:32px 0 8px; font-size:1.2rem; line-height:1.3; }
            p,ul { margin:8px 0; } p { text-wrap:pretty; } li+li { margin-top:5px; }
            .brand { color:var(--accent); font-weight:800; letter-spacing:.02em; }
            .updated { color:var(--muted); }
            a { color:var(--accent); }
          </style>
        </head>
        <body>
          <main>
            <div class="brand">OiynQ</div>
            <h1>Политика конфиденциальности</h1>
            <p class="updated">Последнее обновление: {{LastUpdated}}</p>

            <p>OiynQ помогает Telegram-клубам и кэмпам организовывать настольные игры. Эта страница описывает данные, которые фактически нужны приложению для работы.</p>

            <h2>Telegram-идентичность и доступ</h2>
            <p>OiynQ может хранить Telegram ID пользователя, username при его наличии, отображаемое имя и выбранное пользователем предпочтительное имя. Telegram ID используется как основная учётная и авторизационная идентичность.</p>
            <p>Для доступа к настроенным клубам и кэмпам OiynQ проверяет через Telegram, состоит ли пользователь в соответствующей группе. Данные Mini App принимаются только после проверки Telegram initData.</p>

            <h2>Регистрация на кэмп</h2>
            <p>При регистрации могут сохраняться город, выбор необходимости проживания, выбранные даты присутствия, ответы на вопросы организатора, расчёт стоимости и служебные сведения о регистрации. Дополнительные ответы и расчёт стоимости доступны самому участнику и администраторам кэмпа. Пользователь может изменять эти данные или отменить регистрацию в Mini App. Отмена удаляет данные текущего участия и будущие записи, но не стирает историю других сообществ и уже состоявшихся событий.</p>

            <h2>Коллекция клуба</h2>
            <p>Профиль по ссылке открыт по умолчанию. Любой пользователь, который откроет эту ссылку в OiynQ через Telegram, увидит ваше отображаемое имя, игры и дополнения из личной коллекции. Скрыть профиль по ссылке можно в разделе «Профиль» → «Настройки» → «Профиль по ссылке». Это закроет доступ и по ранее отправленным ссылкам.</p>
            <p>Администратор клуба может найти действующего участника своей Telegram-группы и связать его коллекцию с клубом. Участники видят игры этого игрока по имени. Добавленные и удалённые игры автоматически отражаются в клубе и в сообществах, которые используют его каталог. Видимость профиля по ссылке задаётся отдельно. Администратор может отключить связь; она также снимается при удалении профиля или когда Telegram сообщает о выходе игрока из группы.</p>

            <h2>BoardGameGeek</h2>
            <p>При подтверждённом импорте OiynQ сохраняет имя аккаунта BoardGameGeek и сведения об играх и дополнениях. При следующей сверке приложение использует отметку Own в BGG для обновления коллекции. Личные обещания привезти игры на кэмп задаются отдельно.</p>

            <h2>Сборы и доступность игр</h2>
            <p>OiynQ хранит созданные сборы, организаторов, подтверждённых участников, очередь ожидания, отмены и историю, необходимую для работы продукта. Также хранится информация о том, какой участник может или обязуется привезти игру в кэмп.</p>

            <h2>Хранение и инфраструктура</h2>
            <p>Прикладные данные хранятся в PostgreSQL и обрабатываются инфраструктурой, необходимой для работы OiynQ и его Telegram-интеграции. Данные клуба или кэмпа сохраняются, пока нужны для работы сообщества. Успешные и отменённые сборы могут оставаться в истории. Не набравшие минимум участников прошедшие сборы удаляются в соответствии с текущим поведением продукта. Временные задания импорта могут очищаться. Часть устаревшей схемы может сохраняться для безопасной миграции данных.</p>

            <h2>Передача и публикация</h2>
            <p>OiynQ не предназначен для публикации пользовательских данных вне соответствующего клуба или кэмпа. Имена, участие, доступность игр и связанные сведения могут появляться в Mini App, объявлениях и уведомлениях Telegram, когда это необходимо для функций продукта. Telegram и BoardGameGeek обрабатывают данные по собственным правилам своих сервисов.</p>

            <h2>Действия пользователя и обращения</h2>
            <p>Удалить профиль можно в Mini App: «Профиль» → «Настройки» → «Удалить мой профиль», либо открыть эти настройки командой /deleteprofile в личном чате с ботом. Перед удалением требуется подтверждение. Удаление распространяется на все сообщества: удаляются имя и контакты, личная коллекция, хотелки, регистрации и дополнительные ответы, сведения личного импорта BGG и настройки уведомлений. Будущие записи освобождаются, а будущие сборы пользователя как организатора отменяются.</p>
            <p>Общая история партий сохраняется с обезличенным участником «Удалённый профиль», без имени и контактов пользователя. Для соблюдения выбора об удалении отдельно сохраняются только Telegram ID и дата удаления: открытие приложения и сообщения боту не создают профиль заново. Новый пустой профиль создаётся только по явному подтверждению пользователя; прежние данные и связь с обезличенной историей не восстанавливаются.</p>
            <p>Ранее отправленные сообщения Telegram, скачанные файлы и резервные копии не изменяются автоматически. Для дополнительных запросов и вопросов о конфиденциальности обратитесь к администраторам вашего сообщества OiynQ или к администратору бота. Отдельный публичный адрес для таких обращений сейчас не настроен.</p>

            <p><a href="{{OpenMiniAppPath}}">Открыть OiynQ в Telegram</a></p>
          </main>
        </body>
        </html>
        """;
}

public sealed class PublicMiniAppLink(ITelegramBotClient bot, TimeProvider clock, ILogger<PublicMiniAppLink> logger) : IDisposable
{
    private readonly SemaphoreSlim refresh = new(1, 1);
    private string? url;
    private DateTimeOffset refreshAfter;

    public async Task<string?> GetAsync(CancellationToken cancellationToken)
    {
        await refresh.WaitAsync(cancellationToken);
        try
        {
            var now = clock.GetUtcNow();
            if (now < refreshAfter) return url;
            refreshAfter = now.AddMinutes(1);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                var me = await bot.GetMe(timeout.Token);
                url = TelegramBotDeepLinks.BuildMainMiniApp(me.Username!, "menu");
                refreshAfter = now.AddHours(6);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not resolve the public Mini App entry link.");
            }
            return url;
        }
        finally { refresh.Release(); }
    }

    public void Dispose() => refresh.Dispose();
}
