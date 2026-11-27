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
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateClubAsync(new("Other", -2001, "UTC", 43), default));
        Assert.Equal(1, await db.ChatAdminPermissions.CountAsync());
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
