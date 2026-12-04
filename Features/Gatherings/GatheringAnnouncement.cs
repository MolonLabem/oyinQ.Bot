using System.Net;
using System.Text.RegularExpressions;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Catalog;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Integrations.BoardGameGeek;
using oyinQ.Bot.Integrations.Telegram;

namespace oyinQ.Bot.Features.Gatherings;

public sealed record GatheringAnnouncement(string HtmlText, string HtmlCaption, string? ImageUrl, string? BggUrl)
{
    private const int CaptionLimit = 1024;
    private const int MessageLimit = 4096;

    internal static GatheringAnnouncement Build(GameGathering gathering, GatheringGameSnapshot game,
        BotCommunity community, GameProviderResponse? provider, string? gameDescription)
    {
        var description = string.IsNullOrWhiteSpace(gathering.Description) ? null : gathering.Description;
        var expandable = description is not null && (description.Length > 200 || description.Count(c => c == '\n') >= 3);
        var summary = !gathering.HideGameSummary && !string.IsNullOrWhiteSpace(gameDescription) ? gameDescription : null;
        var reason = gathering.Status == GatheringStatus.Cancelled ? gathering.CancellationReason : null;
        var warning = community.Mode == BotMode.Camp && !GatheringLifecycle.IsTerminal(gathering.Status)
            ? provider?.Warning : null;
        var status = GatheringRecruitment.TelegramStatus(gathering);
        var date = DateLine(gathering.StartsAtUtc, community.TimeZoneId, game.MinPlayTimeMinutes, game.MaxPlayTimeMinutes);
        var occupied = GatheringCapacity.OccupiedSeats(gathering);
        var members = gathering.Participants.OrderBy(p => p.JoinedAt).ThenBy(p => p.Id).ToArray();
        var organizer = gathering.OrganizerParticipant;
        var roster = new List<(Participant? Participant, string Name)>();
        if (organizer is not null)
            roster.Add((organizer, GatheringParticipantNames.GetDisplayName(gathering, organizer)));
        var signedUp = members.Where(p => p.Status == GatheringParticipationStatus.Confirmed && p.Participant is not null)
            .Select(p => (At: p.JoinedAt, p.Id, Participant: (Participant?)p.Participant, Name: GatheringParticipantNames.GetDisplayName(p)));
        var guests = gathering.Guests.Select(g => (At: g.CreatedAt, g.Id, Participant: (Participant?)null, Name: g.DisplayName));
        roster.AddRange(signedUp.Concat(guests).OrderBy(p => p.At).ThenBy(p => p.Id).Select(p => (p.Participant, p.Name)));
        var waitlisted = members.Where(p => p.Status == GatheringParticipationStatus.Waitlisted).ToArray();
        var queue = waitlisted.Where(p => p.Participant is not null)
            .Select(p => ((Participant?)p.Participant, GatheringParticipantNames.GetDisplayName(p))).ToArray();
        var expansions = gathering.Expansions.OrderBy(e => e.Name).Select(e => e.Name.ReplaceLineEndings(" ")).ToArray();

        string Render(int names, bool compact, string? quote, string? cancellation, string? aboutGame = null)
        {
            var lines = new List<string>
            {
                Title(game.Name, game, compact ? 160 : int.MaxValue),
                date,
                $"👥 {occupied}/{gathering.MaximumPlayers}: {Names(roster, occupied, names, compact)}"
            };
            if (waitlisted.Length > 0)
                lines.Add($"⏳ В очереди: {Names(queue, waitlisted.Length, names, compact)}");
            if (expansions.Length > 0)
            {
                var showNames = !compact && expansions.Length <= 3 && expansions.Sum(e => (long)e.Length) <= 180;
                lines.Add(showNames ? $"Дополнения: {WebUtility.HtmlEncode(string.Join(", ", expansions))}"
                    : $"Дополнений: {expansions.Length} · список в сборе");
            }
            if (warning is not null) lines.Add(WebUtility.HtmlEncode(warning));
            if (gathering.CanTeachRules || quote is not null || aboutGame is not null) lines.Add("");
            if (gathering.CanTeachRules) lines.Add("📖 Правила объясню");
            if (quote is not null)
            {
                if (aboutGame is not null) lines.Add("<b>От организатора</b>");
                lines.Add($"<blockquote{(expandable && aboutGame is null ? " expandable" : "")}>{WebUtility.HtmlEncode(quote)}</blockquote>");
            }
            if (aboutGame is not null)
            {
                if (quote is not null) lines.Add("");
                lines.Add("<b>Об игре</b>");
                lines.Add($"<blockquote expandable>{WebUtility.HtmlEncode(aboutGame)}</blockquote>");
            }
            lines.Add("");
            lines.Add($"<b>{status}</b>");
            if (!string.IsNullOrWhiteSpace(cancellation)) lines.Add($"Причина: {WebUtility.HtmlEncode(cancellation)}");
            return string.Join("\n", lines);
        }

        // Two lists of at most 40 links also leave room for the other formatting entities.
        var full = Render(40, false, description, reason);
        var fullLength = VisibleText(full).Length;
        string AddSummary(int limit, int names, bool compact, string formatted, string? cancellation)
        {
            if (summary is null) return formatted;
            // Measure the headings and separators before committing space to the lowest-priority block.
            var overhead = VisibleText(Render(names, compact, description, cancellation, "…")).Length - 1;
            var available = limit - overhead;
            if (available < Math.Min(80, summary.Length)) return formatted;
            return Render(names, compact, description, cancellation, GatheringPresentationService.Truncate(summary, available));
        }
        string Fit(int limit)
        {
            if (fullLength <= limit) return AddSummary(limit, 40, false, full, reason);
            foreach (var names in new[] { 6, 3, 1 })
            {
                var shortened = Render(names, true, description, reason);
                if (VisibleText(shortened).Length <= limit) return AddSummary(limit, names, true, shortened, reason);
            }
            // Reserve the status and reason before using the remaining space for the author's quote.
            var shortReason = GatheringPresentationService.Truncate(reason, limit / 4);
            var withoutQuote = Render(1, true, null, shortReason);
            var available = limit - VisibleText(withoutQuote).Length - 2;
            if (available <= 1) return withoutQuote;
            return Render(1, true, GatheringPresentationService.Truncate(description, available), shortReason);
        }
        return new(Fit(MessageLimit), Fit(CaptionLimit), game.ImageUrl ?? game.ThumbnailImageUrl, BggGameUrl.FromId(game.BggId));
    }

    private static string Names(IReadOnlyList<(Participant? Participant, string Name)> entries, int total, int count, bool compact)
    {
        var names = entries.Take(count).Select(entry =>
        {
            var name = entry.Name.ReplaceLineEndings(" ");
            if (entry.Participant is { } participant)
                return ParticipantPresentation.ToHtmlLink(participant, compact ? 64 : null, name);
            return $"{WebUtility.HtmlEncode(compact ? GatheringPresentationService.Truncate(name, 64) : name)} <i>(гость)</i>";
        }).ToList();
        if (total > names.Count) names.Add($"ещё {total - names.Count}");
        return string.Join(", ", names);
    }

    internal static string Title(string name, IGameComplexity game, int maxLength = 180)
    {
        var title = $"<b>{WebUtility.HtmlEncode(GatheringPresentationService.Truncate(name.ReplaceLineEndings(" "), maxLength))}</b>";
        if (GameComplexityPresentation.Present(game) is not { } complexity) return title;
        var color = complexity.Level switch
        {
            GameComplexity.Light or GameComplexity.MediumLight => "🟢",
            GameComplexity.Medium => "🟡",
            _ => "🔴"
        };
        return $"{title} | {color} {complexity.DisplayName}";
    }

    internal static string DateLine(DateTimeOffset start, string zone, int? minimumMinutes, int? maximumMinutes)
    {
        var date = $"📅 {GatheringPresentationService.FormatLocalDateTime(start, zone)}";
        return GameDurationPresentation.ForTelegram(minimumMinutes, maximumMinutes) is { } duration
            ? $"{date} | ⏱️ {duration}" : date;
    }

    // Telegram measures the decoded message, excluding its markup and link destinations.
    internal static string VisibleText(string html) => WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", ""));
}
