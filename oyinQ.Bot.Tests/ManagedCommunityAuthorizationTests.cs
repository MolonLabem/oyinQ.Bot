using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Data;
using oyinQ.Bot.Features.Communities;

namespace oyinQ.Bot.Tests;

public sealed class ManagedCommunityAuthorizationTests
{
    [Fact]
    public async Task SuperAdminCreation_SkipsRequesterMembershipButStillUsesManagedChatValidation()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var dbContext = new AppDbContext(options);
        var validator = new RecordingValidator();
        var service = new ManagedCommunityService(dbContext, validator, TimeProvider.System);

        var club = await service.CreateClubAsync(new CreateClubCommand(
            "Observed club", -100123, "Asia/Qyzylorda", 139527837,
            RequireCreatorTelegramAdmin: false), default);

        Assert.Equal(-100123, club.BotChat.TelegramChatId);
        Assert.False(validator.RequireRequesterAdmin);
        Assert.Equal(139527837, validator.RequesterId);
        Assert.Empty(dbContext.ChatAdminPermissions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifiedCreatorGetsOnlyTheNewCommunityPermission(bool camp)
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var validator = new RecordingValidator();
        var service = new ManagedCommunityService(db, validator, TimeProvider.System);
        var start = DateTimeOffset.UtcNow.AddDays(1);
        var key = camp
            ? (await service.CreateCampAsync(new("Camp", -2001, "UTC", 42, null, start, start.AddDays(2)), default)).BotChatKey
            : (await service.CreateClubAsync(new("Club", -2001, "UTC", 42), default)).BotChatKey;
        Assert.True(validator.RequireRequesterAdmin);
        db.ChangeTracker.Clear();
        var permission = await db.ChatAdminPermissions.SingleAsync();
        Assert.Equal((key, 42L, 42L), (permission.CommunityKey, permission.TelegramUserId, permission.GrantedByTelegramUserId));
        Assert.Null(permission.RevokedAt);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CreateClubAsync(new("Other", -2001, "UTC", 43), default));
        Assert.Equal(1, await db.ChatAdminPermissions.CountAsync());
    }

    [Fact]
    public async Task SameForumRequiresDistinctOpenTopics()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        const long chat = -1002001;
        db.KnownTelegramChats.Add(new() { TelegramChatId = chat, IsBotPresent = true, IsForum = true });
        db.TelegramForumTopics.AddRange(new() { TelegramChatId = chat, MessageThreadId = 12 },
            new() { TelegramChatId = chat, MessageThreadId = 34, IsClosed = true });
        await db.SaveChangesAsync();
        var service = new ManagedCommunityService(db, new RecordingValidator(), TimeProvider.System);
        var club = await service.CreateClubAsync(new("Вечера", chat, "UTC", 42, ManagedMessageThreadId: 12), default);
        var start = DateTimeOffset.UtcNow.AddDays(1);
        var draft = new CreateCampCommand("Осенний кэмп", chat, "UTC", 42, null, start, start.AddDays(2),
            ManagedMessageThreadId: null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateCampAsync(draft, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateCampAsync(draft with { ManagedMessageThreadId = 12 }, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateCampAsync(draft with { ManagedMessageThreadId = 34 }, default));
        db.TelegramForumTopics.Single(x => x.MessageThreadId == 34).IsClosed = false;
        await db.SaveChangesAsync();
        var camp = await service.CreateCampAsync(draft with { ManagedMessageThreadId = 34 }, default);
        Assert.Equal(12, club.BotChat.ManagedMessageThreadId);
        Assert.True(club.BotChat.IsActive);
        Assert.Equal(34, camp.BotChat.ManagedMessageThreadId);
        Assert.False(camp.BotChat.IsActive);
        Assert.Equal(2, await db.ChatAdminPermissions.Select(x => x.CommunityKey).Distinct().CountAsync());
    }

    private sealed class RecordingValidator : IManagedChatValidator
    {
        public long RequesterId { get; private set; }
        public bool RequireRequesterAdmin { get; private set; }

        public Task<ManagedChatValidation> ValidateAsync(long telegramChatId,
            long requestingAdministratorId, bool requireRequestingAdministrator,
            CancellationToken cancellationToken)
        {
            RequesterId = requestingAdministratorId;
            RequireRequesterAdmin = requireRequestingAdministrator;
            return Task.FromResult(new ManagedChatValidation(true, "Observed club", null, null));
        }
    }
}
