using oyinQ.Bot.Features.Communities;
using System.Net;
using System.Text;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot.Types.ReplyMarkups;

namespace oyinQ.Bot.Features.Gatherings;

public sealed record RecruitmentDigestMessage(string Text, InlineKeyboardMarkup Keyboard, int Shown, int Total);

public static class RecruitmentDigestFormatter
{
    private const int ButtonLabelLimit = 24;

    public static RecruitmentDigestMessage Build(IEnumerable<GameGathering> gatherings, string communityKey,
        string timeZoneId, DateTimeOffset now, string username, bool includeAllUpcoming = false, RecruitmentWeekend? weekend = null)
    {
        var ranked = GatheringRecruitment.Rank(gatherings, now, includeAllUpcoming, weekend);
        var title = weekend is { } dates ? $"Сборы на выходные · {dates.Saturday:dd'/'MM}–{dates.Saturday.AddDays(1):dd'/'MM'/'yyyy}" : "Сборы со свободными местами";
        var text = new StringBuilder($"<b>{title}</b>\nВыберите игру, чтобы записаться.\n");
        var today = CommunityTime.LocalDate(now, timeZoneId);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var buttons = new List<InlineKeyboardButton[]>();
        var entries = ranked.Take(7).Select(g =>
        {
            var game = GatheringGameSnapshotSerializer.Deserialize(g.GameSnapshotJson);
            var name = Shorten(game.Name.ReplaceLineEndings(" "), 100);
            var local = TimeZoneInfo.ConvertTime(g.StartsAtUtc, zone);
            var date = DateOnly.FromDateTime(local.DateTime);
            var label = date == today ? "Сегодня" : date == today.AddDays(1) ? "Завтра" : date.ToString("dd'/'MM'/'yyyy");
            return new { Gathering = g, Name = name, Date = $"{label} в {local:HH:mm}", Button = ShortButtonLabel(name, ButtonLabelLimit) };
        }).ToArray();
        var duplicates = entries.GroupBy(x => x.Button).Where(x => x.Count() > 1).Select(x => x.Key).ToHashSet();
        for (var index = 0; index < entries.Length; index++)
        {
            var entry = entries[index];
            // Tables with the same short label get the same identifier in the message and button.
            var table = duplicates.Contains(entry.Button) ? $"№{index + 1} · " : "";
            var link = TelegramBotDeepLinks.BuildMainMiniApp(username, MiniAppStartParameter.ForGathering(communityKey, entry.Gathering.PublicId));
            text.Append($"\n<b>{WebUtility.HtmlEncode(table + entry.Name)}</b>\n{entry.Date}\n{GatheringRecruitment.Describe(entry.Gathering, forAnnouncement: true).Text}\n");
            var button = table.Length == 0 ? entry.Button : table + ShortButtonLabel(entry.Name, ButtonLabelLimit - table.Length);
            buttons.Add([InlineKeyboardButton.WithUrl(button, link)]);
        }
        var shown = buttons.Count;
        if (ranked.Count > shown)
        {
            var count = ranked.Count - shown;
            var noun = count % 100 is >= 11 and <= 14 ? "сборов" : count % 10 == 1 ? "сбор" : count % 10 is >= 2 and <= 4 ? "сбора" : "сборов";
            text.Append($"\nЕщё {count} {noun}\n");
        }
        buttons.Add([InlineKeyboardButton.WithUrl("Все сборы",
            TelegramBotDeepLinks.BuildMainMiniApp(username, MiniAppStartParameter.ForCommunity(communityKey)))]);
        return new(text.ToString().TrimEnd(), new InlineKeyboardMarkup(buttons), shown, ranked.Count);
    }

    private static string ShortButtonLabel(string name, int limit)
    {
        if (name.Length <= limit) return name;
        var space = name.LastIndexOf(' ', limit - 1);
        return space >= limit / 2 ? name[..space].TrimEnd(' ', ':', ',', '-', '–') + "…" : Shorten(name, limit - 1);
    }

    internal static string Shorten(string value, int length) => value.Length <= length ? value
        : value[..(char.IsHighSurrogate(value[length - 1]) ? length - 1 : length)] + "…";
}
