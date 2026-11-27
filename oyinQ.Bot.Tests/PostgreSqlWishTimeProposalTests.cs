using Microsoft.EntityFrameworkCore;
using oyinQ.Bot.Features.Catalog;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;

namespace oyinQ.Bot.Tests;

public sealed partial class PostgreSqlStabilizationTests
{
    [PostgreSqlFact]
    public async Task ConcurrentWishTimeProposalRetriesCreateOnePollAndOneGathering()
    {
        await using var database = await Database.CreateAsync();
        var host = await SeedAsync(database);
        await using var seed = database.Open();
        var club = (await seed.OyinQCommunities.SingleAsync()).ToBotCommunity();
        var catalog = new GameCatalogService(seed, new(seed, new(seed, new(seed, Time), Time)), Time);
        await new GameWishService(seed, catalog, new Bgg(), Time).SetAsync("club", host.Id, 42, true, default);
        var proposals = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var db = database.Open();
            return await new WishTimeProposalService(db, Time).CreateAsync(club, host.Id, 42,
                ["2026-09-05T12:00", "2026-09-05T15:00"], default);
        }));
        var id = Assert.Single(proposals.Select(x => x.Id).Distinct());
        var cmd = Command() with { GameSource = "demand", StartsAt = proposals[0].Slots[0].StartsAtUtc, ProposalId = id };
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var db = database.Open();
            try
            {
                return (Guid?) (await Management(db, new Bgg()).CreateAsync(club, new(host.TelegramUserId, null, "Игрок"),
                    cmd with { OperationId = Guid.NewGuid() }, default)).PublicId;
            }
            catch (InvalidOperationException e) when (e.Message == "Предложение уже закрыто.") { return null; }
        }));
        var winner = Assert.Single(outcomes, x => x.HasValue);
        Assert.Equal(1, await seed.GameGatherings.CountAsync());
        Assert.Equal(winner, Assert.Single(await new WishTimeProposalService(seed, Time).ListAsync(club, host.Id, null, default)).GatheringId);
        Assert.Empty(await seed.GameGatheringParticipants.ToArrayAsync());
    }
}
