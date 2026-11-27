using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;

namespace oyinQ.Bot.Tests;

public sealed class WishTimeProposalTests
{
    [Fact]
    public async Task ProposalSurvivesLastWishAndConvertsExactlyOnceWithoutEnrollingVoters()
    {
        await using var f = new PlanningFixture();
        var club = f.Gathering("club", f.Clock.Now.AddHours(8)).Community.ToBotCommunity();
        var otherClub = f.Gathering("other", f.Clock.Now.AddHours(8)).Community.ToBotCommunity();
        await f.Db.SaveChangesAsync();
        var bgg = new WishlistRecruitmentTests.WishBgg();
        var (_, wishes) = WishlistRecruitmentTests.Services(f, bgg);
        await wishes.SetAsync("club", f.Other.Id, 42, true, default);
        var service = new WishTimeProposalService(f.Db, f.Clock);
        string[] slots = ["2026-09-06T12:00", "2026-09-07T12:00"];
        var proposal = await service.CreateAsync(club, f.Me.Id, 42, slots, default);
        Assert.Equal(proposal.Id, (await service.CreateAsync(club, f.Me.Id, 42, slots, default)).Id);
        await wishes.SetAsync("club", f.Other.Id, 42, false, default);
        Assert.Single(await service.ListAsync(club, f.Other.Id, null, default));
        Assert.Empty(await service.ListAsync(otherClub, f.Other.Id, null, default));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.UpdateAsync(otherClub, f.Other.Id, 42, proposal.Id, false, [0], default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.UpdateAsync(club, f.Other.Id, 42, proposal.Id, true, null, default));
        await service.UpdateAsync(club, f.Other.Id, 42, proposal.Id, false, [0, 1], default);
        var voted = await service.UpdateAsync(club, f.Other.Id, 42, proposal.Id, false, [1], default);
        Assert.Equal([0, 1], voted.Slots.Select(x => x.VoteCount));
        Assert.False(voted.CanManage);
        var management = new GatheringManagementService(f.Db, new(f.Db, bgg), new(f.Db, f.Clock), new(f.Db, new(f.Db, f.Clock)), f.Clock);
        var cmd = new CreateGatheringCommand(club.Key, "demand", 42, [], voted.Slots[1].StartsAtUtc, 1, 3, 4, null, false,
            OperationId: Guid.NewGuid(), ProposalId: proposal.Id);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => management.CreateAsync(club, new(f.Other.TelegramUserId, null, "Другой"), cmd, default));
        var gathering = await management.CreateAsync(club, new(f.Me.TelegramUserId, null, "Первый"), cmd, default);
        Assert.Equal(gathering.PublicId, (await management.CreateAsync(club, new(f.Me.TelegramUserId, null, "Первый"), cmd, default)).PublicId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => management.CreateAsync(club, new(f.Me.TelegramUserId, null, "Первый"), cmd with { OperationId = Guid.NewGuid() }, default));
        Assert.Empty(await f.Db.GameGatheringParticipants.ToListAsync());
        var published = Assert.Single(await service.ListAsync(club, f.Other.Id, null, default));
        Assert.Equal("published", published.Status);
        Assert.Equal(gathering.PublicId, published.GatheringId);
    }

    [Fact]
    public async Task ExpiryUsesEachSlotAndClosedProposalsRejectVotes()
    {
        await using var f = new PlanningFixture();
        var club = f.Gathering("club", f.Clock.Now.AddHours(8)).Community.ToBotCommunity();
        await f.Db.SaveChangesAsync();
        var (_, wishes) = WishlistRecruitmentTests.Services(f, new WishlistRecruitmentTests.WishBgg());
        await wishes.SetAsync("club", f.Me.Id, 42, true, default);
        var service = new WishTimeProposalService(f.Db, f.Clock);
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(club, f.Me.Id, 42, ["2026-09-06T12:00","2026-09-06T12:00"], default));
        var p = await service.CreateAsync(club, f.Me.Id, 42, ["2026-09-06T12:00", "2026-09-07T12:00"], default);
        await service.UpdateAsync(club, f.Other.Id, 42, p.Id, false, [0], default);
        f.Clock.Now = p.Slots[0].StartsAtUtc;
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(club, f.Other.Id, 42, p.Id, false, [0], default));
        var updated = await service.UpdateAsync(club, f.Other.Id, 42, p.Id, false, [1], default);
        Assert.Equal([1, 1], updated.Slots.Select(x => x.VoteCount));
        f.Clock.Now = p.Slots[1].StartsAtUtc;
        Assert.Empty(await service.ListAsync(club, f.Other.Id, null, default));
        Assert.Equal("expired", Assert.Single(await service.ListAsync(club, f.Other.Id, 42, default)).Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync(club, f.Other.Id, 42, p.Id, false, [], default));
    }
}
