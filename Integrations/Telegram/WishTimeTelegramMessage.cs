using System.Globalization;
using System.Net;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Gatherings;
using Telegram.Bot.Types.ReplyMarkups;

namespace oyinQ.Bot.Integrations.Telegram;

internal sealed record WishTimeTelegramMessage(string HtmlText, InlineKeyboardMarkup? Keyboard)
{
    private const string CallbackPrefix = "wishvote:";
    private const string EnrollmentPrefix = "wishjoin:";

    internal static bool Parse(string? data, out Guid id, out int slot, out bool acceptsEnrollment)
    {
        id = default;
        slot = -1;
        acceptsEnrollment = data?.StartsWith(EnrollmentPrefix, StringComparison.Ordinal) == true;
        if (data is null || !acceptsEnrollment && !data.StartsWith(CallbackPrefix, StringComparison.Ordinal)) return false;
        var payload = data.AsSpan(acceptsEnrollment ? EnrollmentPrefix.Length : CallbackPrefix.Length);
        if (payload.Length != 34 || payload[32] != ':' || payload[33] is < '0' or > '2'
            || !Guid.TryParseExact(payload[..32], "N", out id)) return false;
        slot = payload[33] - '0';
        return true;
    }

    internal static WishTimeTelegramMessage Build(WishTimeProposal p, bool active, string zoneId, DateTimeOffset now,
        string username, GameGathering? linked)
    {
        var game = ClubCollectionSerializer.Deserialize(p.SnapshotJson).Games.Single();
        var title = $"<b>🎲 {WebUtility.HtmlEncode(RecruitmentDigestFormatter.Shorten(game.Name.ReplaceLineEndings(" "), 180))}</b>";
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        string Local(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, zone)
            .ToString("ddd, dd'/'MM'/'yyyy HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
        if (!active || p.Cancelled) return new($"{title}\nГолосование закрыто.", null);
        if (p.GatheringId is { } gathering)
        {
            var link = TelegramBotDeepLinks.BuildMainMiniApp(username, MiniAppStartParameter.ForGathering(p.CommunityKey, gathering));
            var chosen = linked is not null && p.Slots.Contains(linked.StartsAtUtc)
                ? $"\n\n📅 {GatheringPresentationService.FormatLocalDateTime(linked.StartsAtUtc, zoneId)}" : "";
            var label = linked is not null && GatheringLifecycle.IsJoinOpen(linked, now) ? "Перейти к записи" : "Открыть сбор";
            return new($"{title}\nСбор создан.{chosen}",
                new([[InlineKeyboardButton.WithUrl(label, link)]]));
        }
        if (p.ExpiresAt <= now) return new($"{title}\nГолосование завершено. Все предложенные даты прошли.", null);
        var minimum = WishTimeProposalService.MinimumFor(p);
        var buttons = new List<InlineKeyboardButton[]>();
        var minimumReached = false;
        for (var i = 0; i < p.Slots.Length; i++)
        {
            if (p.Slots[i] <= now) continue;
            var count = p.Votes.Count(v => v.Slot == i);
            minimumReached |= count >= minimum;
            var prefix = p.AutoEnrollVoters ? EnrollmentPrefix : CallbackPrefix;
            buttons.Add([InlineKeyboardButton.WithCallbackData($"{Local(p.Slots[i])} · {count}/{minimum}", $"{prefix}{p.Id:N}:{i}")]);
        }
        var details = TelegramBotDeepLinks.BuildMainMiniApp(username, MiniAppStartParameter.ForProposal(p.CommunityKey, p.Id));
        buttons.Add([InlineKeyboardButton.WithUrl("Открыть голосование", details)]);
        var duration = GameDurationPresentation.ForTelegram(game.MinPlayTimeMinutes, game.MaxPlayTimeMinutes);
        var prompt = minimumReached ? "Организатор уже может создать сбор." : "Выбираем время для партии.";
        var text = $"{title}\n{prompt}\n\nМинимум голосов на вариант:\u00a0{minimum}"
            + (duration is null ? "" : $"\nДлительность: {duration}")
            + (string.IsNullOrWhiteSpace(p.Comment) ? "" : $"\n\n{WebUtility.HtmlEncode(p.Comment)}")
            + "\n\nОтметьте все удобные варианты. Повторное нажатие снимает голос.\n"
            + (p.AutoEnrollVoters ? "Организатор увидит ваш выбор. Если он назначит это время, вы автоматически займёте место за столом или в очереди."
                : "Запись откроется после создания сбора.");
        return new(text, new(buttons));
    }
}
