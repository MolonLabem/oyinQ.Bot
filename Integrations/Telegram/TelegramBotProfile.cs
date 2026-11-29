using Telegram.Bot.Types;

namespace oyinQ.Bot.Integrations.Telegram;

public static class TelegramBotProfile
{
    public const string ShortDescription = "Настольные игры, сборы и коллекции клубов и кэмпов.";
    public const string Description =
        "OyinQ помогает настольным клубам и кэмпам организовывать игры: находить настолки, " +
        "вести личные и клубные коллекции, создавать сборы, записываться и вставать в лист ожидания, " +
        "договариваться, кто привезёт коробку, получать напоминания и вести историю сыгранных партий.";

    public static IReadOnlyList<BotCommand> PrivateCommands { get; } =
    [
        new() { Command = "start", Description = "Открыть OyinQ" },
        new() { Command = "menu", Description = "Выбрать сообщество" },
        new() { Command = "help", Description = "Как пользоваться OyinQ" },
        new() { Command = "privacy", Description = "О ваших данных" },
        new() { Command = "deleteprofile", Description = "Удалить мой профиль" },
        new() { Command = "admin", Description = "Админ-панель" }
    ];

    public static IReadOnlyList<BotCommand> GroupCommands { get; } =
    [
        new() { Command = "oiynq", Description = "Открыть OyinQ" }
    ];
}

public static class TelegramBotDeepLinks
{
    public static string BuildChat(string runtimeUsername) => $"https://t.me/{NormalizeUsername(runtimeUsername)}";

    public static string BuildStart(string runtimeUsername, string startParameter)
    {
        if (string.IsNullOrWhiteSpace(startParameter))
            throw new ArgumentException("Параметр запуска Telegram обязателен.", nameof(startParameter));
        return $"{BuildChat(runtimeUsername)}?start={Uri.EscapeDataString(startParameter)}";
    }

    public static string BuildMainMiniApp(string runtimeUsername, string startParameter)
    {
        if (string.IsNullOrWhiteSpace(startParameter))
            throw new ArgumentException("Параметр запуска Telegram обязателен.", nameof(startParameter));
        return $"{BuildChat(runtimeUsername)}?startapp={Uri.EscapeDataString(startParameter)}";
    }

    private static string NormalizeUsername(string runtimeUsername)
    {
        var username = runtimeUsername?.Trim().TrimStart('@');
        if (string.IsNullOrWhiteSpace(username))
            throw new ArgumentException("У Telegram-бота отсутствует username.", nameof(runtimeUsername));
        return username;
    }
}

public sealed record TelegramGroupEntry(string Text, string? ButtonText, string? ButtonUrl);

public static class TelegramGroupEntryPresentation
{
    public static TelegramGroupEntry Build(string? communityKey, string? communityName,
        bool offerSetup, string? runtimeUsername, long groupChatId)
    {
        if (string.IsNullOrWhiteSpace(communityKey))
        {
            var adminUrl = offerSetup && !string.IsNullOrWhiteSpace(runtimeUsername)
                ? TelegramBotDeepLinks.BuildMainMiniApp(runtimeUsername, FormattableString.Invariant($"setup{groupChatId}"))
                : null;
            return adminUrl is null ? new(TelegramEntryText.GroupUnknown, null, null)
                : new("Чтобы начать пользоваться OyinQ, подключите эту группу как клуб или кэмп. Это может сделать владелец или администратор группы.",
                    "Подключить группу", adminUrl);
        }

        var url = string.IsNullOrWhiteSpace(runtimeUsername)
            ? null
            : TelegramBotDeepLinks.BuildStart(runtimeUsername,
                MiniAppStartParameter.ForCommunity(communityKey));
        var text = TelegramEntryText.GroupConnected(communityName ?? communityKey);
        if (url is null) text += "\n\nОткройте личный чат с ботом, чтобы продолжить.";
        return new(text, url is null ? null : "Открыть OyinQ", url);
    }
}
