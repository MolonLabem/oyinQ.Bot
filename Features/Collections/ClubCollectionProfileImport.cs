using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Integrations.Telegram;

namespace oyinQ.Bot.Features.Collections;

public sealed record ClubImportProfile(Guid PublicId, string DisplayName, string? Username);
public sealed record ClubProfileImportResult(int FoundGames, int AddedGames, int AddedExpansions, int OrphanExpansions);

public sealed partial class ClubCollectionService
{
    public async Task<IReadOnlyList<ClubImportProfile>> FindProfilesAsync(long clubId, string query,
        ICommunityMembershipVerifier membership, CancellationToken ct, bool suggestions = false)
    {
        var chatId = await ImportChatAsync(clubId, ct);
        var input = (query ?? "").Trim();
        var usernameOnly = input.StartsWith('@');
        var name = (usernameOnly ? input[1..] : input).ToLowerInvariant();
        if (name.Length is < 1 or > 160) throw new ArgumentException("Введите имя в OiynQ или имя пользователя Telegram.");
        bool partial = suggestions && name.Length >= 2;
        var wordStart = " " + name;
        var matches = dbContext.Participants.AsNoTracking()
            .Where(p => p.DeletedAt == null && p.TelegramUserId > 0)
            .Select(p => new
            {
                Person = p,
                Username = p.TelegramUsername == null ? "" : p.TelegramUsername.ToLower(),
                DisplayName = p.DisplayName.ToLower(),
                PreferredName = p.PreferredDisplayName == null ? "" : p.PreferredDisplayName.ToLower()
            })
            .Select(p => new
            {
                p.Person,
                Exact = p.Username == name || !usernameOnly && (p.DisplayName == name || p.PreferredName == name),
                Prefix = partial && (p.Username.StartsWith(name) || !usernameOnly &&
                    (p.DisplayName.StartsWith(name) || p.PreferredName.StartsWith(name)
                        || p.DisplayName.Contains(wordStart) || p.PreferredName.Contains(wordStart)))
            })
            .Where(p => p.Exact || p.Prefix)
            .OrderByDescending(p => p.Exact).ThenBy(p => p.Person.Id)
            .Select(p => p.Person);
        // Each candidate needs a live Telegram membership check. Cap the work for an incomplete name.
        var candidates = await (suggestions ? matches.Take(16) : matches).ToArrayAsync(ct);
        var profiles = new List<ClubImportProfile>();
        foreach (var person in candidates)
        {
            if (await membership.IsMemberAsync(chatId, person.TelegramUserId, ct))
                profiles.Add(new(person.PublicId, ParticipantPresentation.GetDisplayName(person), person.TelegramUsername));
            if (suggestions && profiles.Count == 6) break;
        }
        return profiles;
    }

    public async Task<ClubProfileImportResult> ImportProfileAsync(long clubId, Guid profileId, long expectedRevision,
        ICommunityMembershipVerifier membership, DateTimeOffset now, CancellationToken ct)
    {
        var chatId = await ImportChatAsync(clubId, ct);
        var person = await dbContext.Participants.AsNoTracking()
            .Where(p => p.PublicId == profileId && p.DeletedAt == null && p.TelegramUserId > 0)
            .Select(p => new { p.Id, p.TelegramUserId }).SingleOrDefaultAsync(ct);
        if (person is null)
            throw new KeyNotFoundException("Профиль участника этого клуба не найден.");

        await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);
        await ParticipantWriteStore.RequireActiveAsync(dbContext, person.Id, ct);
        var club = await LockClubAsync(clubId, ct);
        if (!await membership.IsMemberAsync(chatId, person.TelegramUserId, ct))
            throw new KeyNotFoundException("Профиль участника этого клуба не найден.");
        club.EnsureOwnCollection();
        EnsureRevision(club, expectedRevision);
        if (!await dbContext.OyinQCommunities.AnyAsync(c => c.Key == club.BotChatKey && c.DeletedAt == null
                && c.TelegramChatId == chatId, ct))
            throw new InvalidOperationException("Группа клуба изменилась. Откройте коллекцию заново.");
        var rows = await dbContext.ParticipantCollectionItems.AsNoTracking()
            .Where(item => item.ParticipantId == person.Id && item.Participant.DeletedAt == null).ToArrayAsync(ct);
        ClubLiveCollection.Initialize(club);
        var snapshots = rows.Select(row => new CampBggImportDraftItem(row.BggId, row.ItemType, row.ParentBggId, row.ReadSnapshot()));
        var merged = ClubCollectionEditor.Merge(club.ReadCollection(), snapshots, false);
        if (!await dbContext.ClubProfileLinks.AnyAsync(x => x.ClubId == clubId && x.ParticipantId == person.Id, ct))
            dbContext.ClubProfileLinks.Add(new() { ClubId = clubId, ParticipantId = person.Id });
        await dbContext.SaveChangesAsync(ct);
        await ClubLiveCollection.RebuildAsync(dbContext, club, now, ct);
        await transaction.CommitAsync(ct);
        return new(rows.Count(item => item.ItemType == CollectionItemType.BaseGame), merged.AddedGames, merged.AddedExpansions, merged.OrphanExpansions);
    }

    public async Task<ClubImportProfile[]> LinkedProfilesAsync(long clubId, CancellationToken ct)
    {
        await ImportChatAsync(clubId, ct);
        var links = dbContext.ClubProfileLinks.Where(x => x.ClubId == clubId).Select(x => x.ParticipantId);
        var people = await dbContext.Participants.AsNoTracking().Where(x => links.Contains(x.Id) && x.DeletedAt == null)
            .ToArrayAsync(ct);
        return people.Select(x => new ClubImportProfile(x.PublicId, ParticipantPresentation.GetDisplayName(x), x.TelegramUsername))
            .OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.PublicId).ToArray();
    }

    public async Task UnlinkProfileAsync(long clubId, Guid profileId, long expectedRevision, DateTimeOffset now, CancellationToken ct)
    {
        await using var tx = await dbContext.Database.BeginTransactionAsync(ct);
        var club = await LockClubAsync(clubId, ct);
        club.EnsureOwnCollection();
        EnsureRevision(club, expectedRevision);
        var id = await dbContext.Participants.Where(x => x.PublicId == profileId).Select(x => (long?)x.Id).SingleOrDefaultAsync(ct);
        if (id is { } participantId) await RemoveLinkAsync(club, participantId, now, ct);
        await tx.CommitAsync(ct);
    }

    public async Task MemberDepartedAsync(long chatId, long telegramUserId, DateTimeOffset now, CancellationToken ct)
    {
        var clubId = await dbContext.Clubs.Where(x => x.BotChat.TelegramChatId == chatId && x.BotChat.DeletedAt == null
            && x.SourceClubId == null).Select(x => (long?)x.Id).SingleOrDefaultAsync(ct);
        var personId = await dbContext.Participants.Where(x => x.TelegramUserId == telegramUserId && x.DeletedAt == null)
            .Select(x => (long?)x.Id).SingleOrDefaultAsync(ct);
        if (clubId is null || personId is null) return;
        await using var tx = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(ct) : null;
        var club = await ClubLiveCollection.LockClubAsync(dbContext, clubId.Value, ct);
        if (club.SourceClubId == null) await RemoveLinkAsync(club, personId.Value, now, ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }

    private async Task RemoveLinkAsync(Club club, long participantId, DateTimeOffset now, CancellationToken ct)
    {
        var link = await dbContext.ClubProfileLinks.SingleOrDefaultAsync(x => x.ClubId == club.Id && x.ParticipantId == participantId, ct);
        if (link == null) return;
        dbContext.Remove(link);
        await dbContext.SaveChangesAsync(ct);
        await ClubLiveCollection.RebuildAsync(dbContext, club, now, ct);
    }

    private async Task<long> ImportChatAsync(long clubId, CancellationToken ct) =>
        await dbContext.Clubs.AsNoTracking().Where(c => c.Id == clubId && c.BotChat.DeletedAt == null && c.SourceClubId == null && c.UsesSharedCollection)
            .Select(c => (long?)c.BotChat.TelegramChatId).SingleOrDefaultAsync(ct)
        ?? throw new InvalidOperationException("Для импорта откройте редактируемую коллекцию клуба.");
}
