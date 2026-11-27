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
        ICommunityMembershipVerifier membership, CancellationToken ct)
    {
        var chatId = await ImportChatAsync(clubId, ct);
        var input = (query ?? "").Trim();
        var usernameOnly = input.StartsWith('@');
        var name = (usernameOnly ? input[1..] : input).ToLowerInvariant();
        if (name.Length is < 1 or > 160) throw new ArgumentException("Введите имя в OyinQ или имя пользователя Telegram.");
        var matches = await dbContext.Participants.AsNoTracking()
            .Where(p => p.DeletedAt == null && p.TelegramUserId > 0
                && ((p.TelegramUsername != null && p.TelegramUsername.ToLower() == name)
                    || (!usernameOnly && (p.DisplayName.ToLower() == name
                        || (p.PreferredDisplayName != null && p.PreferredDisplayName.ToLower() == name)))))
            .OrderBy(p => p.Id).ToArrayAsync(ct);
        var profiles = new List<ClubImportProfile>();
        foreach (var person in matches)
            if (await membership.IsMemberAsync(chatId, person.TelegramUserId, ct))
                profiles.Add(new(person.PublicId, ParticipantPresentation.GetDisplayName(person), person.TelegramUsername));
        return profiles;
    }

    public async Task<ClubProfileImportResult> ImportProfileAsync(long clubId, Guid profileId, long expectedRevision,
        ICommunityMembershipVerifier membership, DateTimeOffset now, CancellationToken ct)
    {
        var chatId = await ImportChatAsync(clubId, ct);
        var person = await dbContext.Participants.AsNoTracking()
            .Where(p => p.PublicId == profileId && p.DeletedAt == null && p.TelegramUserId > 0)
            .Select(p => new { p.Id, p.TelegramUserId }).SingleOrDefaultAsync(ct);
        if (person is null || !await membership.IsMemberAsync(chatId, person.TelegramUserId, ct))
            throw new KeyNotFoundException("Профиль участника этого клуба не найден.");

        await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);
        var club = await LockClubAsync(clubId, ct);
        club.EnsureOwnCollection();
        EnsureRevision(club, expectedRevision);
        if (!await dbContext.OyinQCommunities.AnyAsync(c => c.Key == club.BotChatKey && c.DeletedAt == null
                && c.TelegramChatId == chatId, ct))
            throw new InvalidOperationException("Группа клуба изменилась. Откройте коллекцию заново.");
        var rows = await dbContext.ParticipantCollectionItems.AsNoTracking()
            .Where(item => item.ParticipantId == person.Id && item.Participant.DeletedAt == null).ToArrayAsync(ct);
        if (rows.Length == 0) throw new InvalidOperationException("В профиле пока нет сохранённых игр и дополнений.");
        var snapshots = rows.Select(row => new CampBggImportDraftItem(row.BggId, row.ItemType, row.ParentBggId, row.ReadSnapshot()));
        var merged = ClubCollectionEditor.Merge(club.ReadCollection(), snapshots, refreshMetadata: false);
        club.ReplaceCollection(merged.Document, now);
        await dbContext.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(rows.Count(item => item.ItemType == CollectionItemType.BaseGame), merged.AddedGames, merged.AddedExpansions, merged.OrphanExpansions);
    }

    private async Task<long> ImportChatAsync(long clubId, CancellationToken ct) =>
        await dbContext.Clubs.AsNoTracking().Where(c => c.Id == clubId && c.BotChat.DeletedAt == null && c.SourceClubId == null)
            .Select(c => (long?)c.BotChat.TelegramChatId).SingleOrDefaultAsync(ct)
        ?? throw new InvalidOperationException("Для импорта откройте редактируемую коллекцию клуба.");
}
