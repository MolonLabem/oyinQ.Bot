using System.Globalization;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Gatherings;
using Telegram.Bot.Types.ReplyMarkups;

namespace oyinQ.Bot.Integrations.Telegram;

internal sealed record WishTimeTelegramMessage(string Text, InlineKeyboardMarkup? Keyboard)
{
    private const string CallbackPrefix = "wishvote:";

    internal static bool Parse(string? data, out Guid id, out int slot)
    {
        id = default;
        slot = -1;
        if (data is null || !data.StartsWith(CallbackPrefix, StringComparison.Ordinal)) return false;
        var payload = data.AsSpan(CallbackPrefix.Length);
        if (payload.Length != 34 || payload[32] != ':' || payload[33] is < '0' or > '2'
            || !Guid.TryParseExact(payload[..32], "N", out id)) return false;
        slot = payload[33] - '0';
        return true;
    }

    internal static WishTimeTelegramMessage Build(WishTimeProposal p, bool active, string zoneId, DateTimeOffset now,
        string username, GameGathering? linked)
    {
        var game = ClubCollectionSerializer.Deserialize(p.SnapshotJson).Games.Single();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        string Local(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, zone)
            .ToString("ddd, dd'/'MM'/'yyyy · HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
        if (!active || p.Cancelled) return new($"Голосование по игре «{game.Name}» закрыто.", null);
        if (p.GatheringId is { } gathering)
        {
            var link = TelegramBotDeepLinks.BuildMainMiniApp(username, MiniAppStartParameter.ForGathering(p.CommunityKey, gathering));
            var chosen = linked is not null && p.Slots.Contains(linked.StartsAtUtc)
                ? $"\nВ голосовании выбрали {Local(linked.StartsAtUtc)}." : "";
            var label = linked is not null && GatheringLifecycle.IsJoinOpen(linked, now) ? "Записаться на игру" : "Открыть сбор";
            return new($"✅ Создан сбор на «{game.Name}»{chosen}\n\nРасписание и запись — в карточке сбора.",
                new([[InlineKeyboardButton.WithUrl(label, link)]]));
        }
        if (p.ExpiresAt <= now) return new($"Голосование по игре «{game.Name}» завершено. Все предложенные даты прошли.", null);
        var minimum = WishTimeProposalService.MinimumFor(p);
        var buttons = new List<InlineKeyboardButton[]>();
        for (var i = 0; i < p.Slots.Length; i++)
        {
            if (p.Slots[i] <= now) continue;
            var count = p.Votes.Count(v => v.Slot == i);
            buttons.Add([InlineKeyboardButton.WithCallbackData($"{Local(p.Slots[i])} — {count}/{minimum}", $"{CallbackPrefix}{p.Id:N}:{i}")]);
        }
        var details = TelegramBotDeepLinks.BuildMainMiniApp(username, MiniAppStartParameter.ForProposal(p.CommunityKey, p.Id));
        buttons.Add([InlineKeyboardButton.WithUrl("Подробнее", details)]);
        var duration = GameDurationPresentation.Format(game.MinPlayTimeMinutes, game.MaxPlayTimeMinutes);
        var text = $"🎲 Кто хочет сыграть в «{game.Name}»?\n\nМинимум игроков: {minimum}"
            + (duration is null ? "" : $"\n⏱ {duration}")
            + (string.IsNullOrWhiteSpace(p.Comment) ? "" : $"\n\n{p.Comment}")
            + "\n\nОтметьте всё удобное время. Повторное нажатие снимает голос. Запись откроется после создания сбора.";
        return new(text, new(buttons));
    }
}
