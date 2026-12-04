using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Catalog;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Integrations.Telegram;
using Telegram.Bot;

namespace oyinQ.Bot.Tests;

public sealed partial class PostgreSqlStabilizationTests
{
    [PostgreSqlFact]
    public async Task DelayedSummaryAddsToOriginalAnnouncementAndCanBeRemovedByOrganizer()
    {
        await using var database = await Database.CreateAsync();
        var actor = await SeedAsync(database);
        await using var db = database.Open();
        var community = (await db.OyinQCommunities.SingleAsync()).ToBotCommunity();
        var management = Management(db, new Bgg());
        const string note = "  Вход со двора.\n\n  Коробку принесу.  ";
        var gathering = await management.CreateAsync(community, new(actor.TelegramUserId), Command() with { Description = note }, default);
        var settings = SummarySettings();
        var summaries = new GameSummaryService(db, settings, Time);
        await summaries.Sources.SetLicensedSourceAsync(42, "Routes", SourceText, default);
        var ready = Signal(); ready.SetResult();
        var sender = new PublicationSender(Signal(), ready);
        using var telegramHandler = new PublicationBotHandler();
        using var telegramHttp = new HttpClient(telegramHandler);
        var bot = new TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO", telegramHttp);
        var publication = new GatheringPublicationService(db, new CommunityStore(db),
            new(sender, bot, new(), NullLogger<GatheringTelegramPublisher>.Instance), Time,
            NullLogger<GatheringPublicationService>.Instance, summaries);

        Assert.True(await publication.PublishAsync(gathering.PublicId, default));
        Assert.Contains(note, sender.LastText);
        Assert.DoesNotContain("Об игре", sender.LastText);
        Assert.Equal(123, gathering.TelegramMessageId);

        using var openAi = new HttpClient(new SummaryHandler(() => Task.FromResult(SummaryResponse()))
        {
            InspectRequest = async (request, ct) =>
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var input = body.RootElement.GetProperty("input").GetString();
                Assert.Contains(SourceText, input);
                Assert.DoesNotContain("Коробку принесу", input);
            }
        });
        Assert.True(await SummaryProcessor(db, settings, Time, openAi).ProcessOneAsync(default));
        Assert.True(await publication.PublishAsync(gathering.PublicId, default));
        using (var edited = JsonDocument.Parse(telegramHandler.LastBody))
        {
            Assert.Equal(123, edited.RootElement.GetProperty("message_id").GetInt32());
            Assert.Equal(-10012345, edited.RootElement.GetProperty("chat_id").GetInt64());
            var caption = edited.RootElement.GetProperty("caption").GetString();
            Assert.Contains(note, caption);
            Assert.Contains($"<blockquote expandable>{SummaryText}</blockquote>", caption);
        }

        var updatedNote = note + "\n  Жду у двери.  ";
        await management.UpdateAsync(gathering.PublicId, community.Key, actor.TelegramUserId,
            new(gathering.StartsAtUtc, 1, 2, 4, updatedNote, false, [], IncludeGameSummary: false), default);
        Assert.True(await publication.PublishAsync(gathering.PublicId, default));
        using var withoutSummary = JsonDocument.Parse(telegramHandler.LastBody);
        var updatedCaption = withoutSummary.RootElement.GetProperty("caption").GetString();
        Assert.Contains(updatedNote, updatedCaption);
        Assert.DoesNotContain(SummaryText, updatedCaption);
        Assert.True(gathering.HideGameSummary);
        Assert.Equal(updatedNote, gathering.Description);
        Assert.Equal(1, sender.Calls);
        Assert.Equal(2, telegramHandler.EditCount);
        Assert.Equal(SummaryText, await summaries.ReadAsync(42, default));
    }

    [PostgreSqlFact]
    public async Task SummaryPreferenceMigrationEnablesExistingGatheringsWithoutChangingNotesOrTelegramAddress()
    {
        await using var database = await Database.CreateAsync("20261204044602_MultiCommunityForumGroups");
        var actor = await SeedAsync(database);
        var id = Guid.NewGuid();
        const string note = "  Сохранённый текст.\n\n  Как был.  ";
        var snapshot = GatheringGameSnapshotSerializer.Serialize(Snapshot());
        await using var db = database.Open();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "GameGatherings" ("PublicId","CommunityKey","GameSnapshotJson","OrganizerParticipantId","StartsAtUtc",
                "MinimumPlayers","DesiredPlayers","MaximumPlayers","Description","CanTeachRules","Status","PublicationStatus",
                "PublicationAttempts","PublicationRevision","OutcomeRevision","CreatedAt","UpdatedAt","TelegramChatId","TelegramMessageId")
            VALUES ({id},'club',{snapshot}::jsonb,{actor.Id},{Now.AddHours(1)},1,2,4,{note},false,0,1,1,3,0,{Now},{Now},-10012345,123);
            """);
        await db.Database.MigrateAsync();
        var original = await db.GameGatherings.SingleAsync(x => x.PublicId == id);
        Assert.False(original.HideGameSummary);
        Assert.Equal(note, original.Description);
        Assert.Equal(-10012345, original.TelegramChatId);
        Assert.Equal(123, original.TelegramMessageId);
        Assert.Equal(3, original.PublicationRevision);
    }

    [PostgreSqlFact]
    public async Task GameSummaryOnlyRefreshesUpcomingOriginalsAndInFlightPublications()
    {
        await using var database = await Database.CreateAsync();
        var actor = await SeedAsync(database);
        await using var db = database.Open();
        GameGathering Game(GatheringPublicationStatus state, int? message, string? note = null, long id = 42)
        {
            var row = GatheringRules.Create("club", Snapshot() with { BggId = id }, actor.Id,
                Now.AddHours(2), 1, 2, 4, note, false, Now);
            row.PublicationRevision = 3;
            row.PublicationStatus = state;
            row.TelegramMessageId = message;
            db.GameGatherings.Add(row);
            return row;
        }
        var posted = Game(GatheringPublicationStatus.Published, 17, "Текст организатора");
        var inFlight = Game(GatheringPublicationStatus.Delivering, null, "Заметка организатора");
        var excluded = new[] {
            Game(GatheringPublicationStatus.Failed, null), Game(GatheringPublicationStatus.NotRequired, null),
            Game(GatheringPublicationStatus.DeliveryUnknown, null), Game(GatheringPublicationStatus.Pending, null),
            Game(GatheringPublicationStatus.Published, 18, "Текст организатора"),
            Game(GatheringPublicationStatus.Published, 19, id: 43),
            Game(GatheringPublicationStatus.Published, 20), Game(GatheringPublicationStatus.Published, 21)
        };
        excluded.Single(g => g.TelegramMessageId == 18).HideGameSummary = true;
        excluded[^2].StartsAtUtc = Now.AddHours(-1);
        excluded[^1].Status = GatheringStatus.Cancelled;
        await db.SaveChangesAsync();
        await GameSummaryPublication.MarkChangedAsync(db, 42, Now, default);
        Assert.Equal(4, posted.PublicationRevision);
        Assert.Equal(GatheringPublicationStatus.Pending, posted.PublicationStatus);
        Assert.Equal(17, posted.TelegramMessageId);
        Assert.Equal(4, inFlight.PublicationRevision);
        Assert.Equal(GatheringPublicationStatus.Delivering, inFlight.PublicationStatus);
        Assert.All(excluded, g => Assert.Equal(3, g.PublicationRevision));
        db.ChangeTracker.Clear();
        Assert.Equal(2, await db.GameGatherings.CountAsync(g => g.PublicationRevision == 4));
    }
}
