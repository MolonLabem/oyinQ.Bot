using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Admin;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Features.Notifications;
using oyinQ.Bot.Integrations;
using oyinQ.Bot.Integrations.BoardGameGeek;
using oyinQ.Bot.Integrations.Telegram;

namespace oyinQ.Bot.Tests;

public sealed class PostgreSqlFactAttribute : FactAttribute
{
    public PostgreSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OYINQ_TEST_POSTGRES")))
        {
            if (Environment.GetEnvironmentVariable("OYINQ_REQUIRE_POSTGRES_TESTS") == "true")
                throw new InvalidOperationException("Required PostgreSQL tests need OYINQ_TEST_POSTGRES.");
            Skip = "Задайте OYINQ_TEST_POSTGRES для отдельного тестового PostgreSQL с правом CREATE DATABASE.";
        }
    }
}

public sealed partial class PostgreSqlStabilizationTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 4, 10, 0, 0, TimeSpan.Zero);
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
    private static readonly Clock Time = new();
    private static CampBggImportDraftItem Item(long id = 42) => new(id, CollectionItemType.BaseGame, null,
        new(CollectionItemSnapshot.CurrentVersion, "Игра", null, null, 1, 4, null));

    [PostgreSqlFact]
    public async Task EditingExpansionsRollsBackSelectionOwnershipAndBringingTogether()
    {
        await using var database = await Database.CreateAsync(); var actor = await SeedAsync(database, camp: true);
        Guid gatheringId;
        await using (var initial = database.Open())
        {
            var community = (await initial.OyinQCommunities.SingleAsync()).ToBotCommunity();
            gatheringId = (await Management(initial, new Bgg()).CreateAsync(community,
                new(actor.TelegramUserId), Command(), default)).PublicId;
        }
        var bgg = new Bgg { Expansions = [new(99, "Первое", MinPlayers: 1, MaxPlayers: 4), new(100, "Второе", MinPlayers: 1, MaxPlayers: 4)] };
        var update = new UpdateGatheringCommand(Now.AddHours(1), 1, 2, 4, null, false, [99, 100],
            AddExpansionToCollectionIds: [99], BringExpansionIds: [100]);
        await using (var failing = database.Open(new RejectContribution()))
            await Assert.ThrowsAsync<InvalidOperationException>(() => Management(failing, bgg)
                .UpdateAsync(gatheringId, "club", actor.TelegramUserId, update, default));
        await using (var verify = database.Open())
        {
            Assert.Empty(await verify.ParticipantCollectionItems.ToArrayAsync());
            Assert.Empty(await verify.CampGameContributions.ToArrayAsync());
            Assert.Empty(GatheringGameSnapshotSerializer.Deserialize((await verify.GameGatherings.SingleAsync()).GameSnapshotJson).SelectedExpansions);
        }
        await using (var success = database.Open())
            await Management(success, bgg).UpdateAsync(gatheringId, "club", actor.TelegramUserId, update, default);
        await using var final = database.Open();
        Assert.Equal(2, await final.ParticipantCollectionItems.CountAsync());
        Assert.Equal(100, (await final.CampGameContributions.SingleAsync()).BggId);
        Assert.Equal(2, GatheringGameSnapshotSerializer.Deserialize((await final.GameGatherings.SingleAsync()).GameSnapshotJson).SelectedExpansions.Count);
    }

    [PostgreSqlFact]
    public async Task DeletionCommittedDuringBggLookupPreventsCreation()
    {
        await using var database = await Database.CreateAsync();
        var actor = await SeedAsync(database);
        var entered = Signal(); var resume = Signal();
        await using var createDb = database.Open();
        var community = (await createDb.OyinQCommunities.SingleAsync()).ToBotCommunity();
        var creation = Management(createDb, new Bgg(async () => { entered.TrySetResult(); await resume.Task; }))
            .CreateAsync(community, new(actor.TelegramUserId, null, "Игрок"), Command(), default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            await using var deleteDb = database.Open();
            await Deletion(deleteDb, actor.TelegramUserId).DeleteClubAsync(actor.TelegramUserId,
                await deleteDb.Clubs.Select(x => x.Id).SingleAsync(), default);
        }
        finally { resume.TrySetResult(); }
        await Assert.ThrowsAsync<InvalidOperationException>(() => creation);
        await using var verify = database.Open();
        Assert.Empty(await verify.GameGatherings.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task DeletionWaitsForCreationLockAndCancelsTheCommittedGathering()
    {
        await using var database = await Database.CreateAsync(); var actor = await SeedAsync(database);
        var createPaused = Signal(); var releaseCreate = Signal(); var deleteLockEntered = Signal();
        await using var createDb = database.Open(new SaveGate(createPaused, releaseCreate));
        await using var deleteDb = database.Open(new LockObserver(deleteLockEntered));
        var community = (await createDb.OyinQCommunities.SingleAsync()).ToBotCommunity();
        var create = Management(createDb, new Bgg()).CreateAsync(community,
            new(actor.TelegramUserId, null, "Игрок"), Command(), default);
        await createPaused.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Task<CommunityDeletionResult>? deletion = null;
        try
        {
            deletion = Deletion(deleteDb, actor.TelegramUserId).DeleteClubAsync(actor.TelegramUserId,
                await deleteDb.Clubs.Select(x => x.Id).SingleAsync(), default);
            await deleteLockEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(deletion.IsCompleted);
        }
        finally { releaseCreate.TrySetResult(); }
        await create.WaitAsync(TimeSpan.FromSeconds(10));
        await deletion!.WaitAsync(TimeSpan.FromSeconds(10));
        await using var verify = database.Open();
        Assert.NotNull((await verify.OyinQCommunities.SingleAsync()).DeletedAt);
        Assert.Equal(GatheringStatus.Cancelled, (await verify.GameGatherings.SingleAsync()).Status);
    }

    [PostgreSqlFact]
    public async Task ExternalCampCreationRollsBackOwnershipAndCommitmentOnLocalFailure()
    {
        await using var database = await Database.CreateAsync(); var actor = await SeedAsync(database, camp: true);
        await using (var failing = database.Open(new RejectGathering()))
        {
            var community = (await failing.OyinQCommunities.SingleAsync()).ToBotCommunity();
            await Assert.ThrowsAsync<InvalidOperationException>(() => Management(failing, new Bgg()).CreateAsync(community,
                new(actor.TelegramUserId, null, "Игрок"), Command() with { AddToCollection = true, BringToCamp = true }, default));
        }
        await using (var verify = database.Open())
        {
            Assert.Empty(await verify.ParticipantCollectionItems.ToArrayAsync());
            Assert.Empty(await verify.CampGameContributions.ToArrayAsync());
            Assert.Empty(await verify.GameGatherings.ToArrayAsync());
        }
        await using (var success = database.Open())
        {
            var community = (await success.OyinQCommunities.SingleAsync()).ToBotCommunity();
            await Management(success, new Bgg()).CreateAsync(community, new(actor.TelegramUserId, null, "Игрок"),
                Command() with { AddToCollection = true, BringToCamp = true }, default);
        }
        await using var saved = database.Open();
        Assert.Single(await saved.ParticipantCollectionItems.ToArrayAsync());
        Assert.Equal(CampBringCommitment.Bringing, (await saved.CampGameContributions.SingleAsync()).Commitment);
        Assert.Single(await saved.GameGatherings.ToArrayAsync());
    }

    [PostgreSqlFact]
    public async Task ManualCampSelection_IsAtomicAcrossOwnershipAndEveryExpansion()
    {
        await using var database = await Database.CreateAsync();
        var actor = await SeedAsync(database, camp: true);
        var expansion = new CampBggImportDraftItem(43, CollectionItemType.Expansion, 42,
            Item().Snapshot with { Name = "Дополнение", MinPlayers = 1, MaxPlayers = 5, ParentBggIds = [42] }, ParentBggIds: [42]);
        await using (var failing = database.Open(new RejectContribution()))
        {
            var campId = await failing.Camps.Select(item => item.Id).SingleAsync();
            var service = new CampContributionSelectionService(failing, new(failing, Time), Time);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddManualSelectionAsync(
                campId, actor.Id, [Item(), expansion], Now, default));
        }
        await using (var verify = database.Open())
        {
            Assert.Empty(await verify.ParticipantCollectionItems.ToArrayAsync());
            Assert.Empty(await verify.CampGameContributions.ToArrayAsync());
            var campId = await verify.Camps.Select(item => item.Id).SingleAsync();
            await new CampContributionSelectionService(verify, new(verify, Time), Time)
                .AddManualSelectionAsync(campId, actor.Id, [Item(), expansion], Now, default);
        }
        await using var saved = database.Open();
        Assert.Equal(2, await saved.ParticipantCollectionItems.CountAsync());
        Assert.Equal(2, await saved.CampGameContributions.CountAsync());
        var personal = await saved.ParticipantCollectionItems.SingleAsync(item => item.BggId == 43);
        Assert.Equal(5, personal.ReadSnapshot().MaxPlayers);
    }

    [PostgreSqlFact]
    public async Task ClubExpansionAddition_PreservesMembershipAndRequiresCurrentRevision()
    {
        await using var database = await Database.CreateAsync(); await SeedAsync(database);
        await using var db = database.Open();
        var clubId = await db.Clubs.Select(item => item.Id).SingleAsync();
        var service = new ClubCollectionService(db);
        var before = await service.GetAsync(clubId, default);
        var existing = new ClubCollectionGame(42, "База", null, null, 2, 4, null, [new(44, "Сохранённое дополнение")]);
        await service.AddOrReplaceGameAsync(clubId, existing, before.Revision, Now, default);
        var current = await service.GetAsync(clubId, default);
        var details = new BggGameDetails(new ExternalGame(42, "База BGG", 2, 4, null, null), [new(43, "Пятый игрок", MinPlayers: 2, MaxPlayers: 5)]);
        var merged = BggGameMapper.ToCollectionSelection(details, [43], current.Collection.Games.Single());
        await Assert.ThrowsAsync<ClubCollectionConflictException>(() => service.AddOrReplaceGameAsync(
            clubId, merged, before.Revision, Now, default));
        await service.AddOrReplaceGameAsync(clubId, merged, current.Revision, Now, default);
        await using var verify = database.Open();
        var saved = (await new ClubCollectionService(verify).GetAsync(clubId, default)).Collection.Games.Single();
        Assert.Equal([44L, 43L], saved.Expansions.Select(item => item.BggId));
        Assert.Equal(5, GatheringGameSnapshot.FromClubGame(saved, [43]).MaxPlayers);
    }

    [PostgreSqlFact]
    public async Task ConcurrentIdentityAndCollectionUpsertDeduplicateAtDatabaseBoundary()
    {
        await using var database = await Database.CreateAsync();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var db = database.Open();
            var p = await new ParticipantIdentityService(db, Time).GetOrCreateAsync(12345, "player", "Игрок", null, default);
            await new ParticipantCollectionService(db).UpsertAsync(p.Id, [Item()], CollectionItemSource.Manual, Now, default);
        }));
        await using var verify = database.Open();
        var participant = await verify.Participants.SingleAsync();
        Assert.Single(await verify.ParticipantCollectionItems.ToArrayAsync());
        verify.Participants.Add(new() { TelegramUserId = participant.TelegramUserId, DisplayName = "Дубликат" });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => verify.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(error.InnerException).SqlState);
    }

    [PostgreSqlFact]
    public async Task ConfirmedImportReplaysFromNewScopeAfterExpiryWithoutApplyingNewSelection()
    {
        await using var database = await Database.CreateAsync(); var actor = await SeedAsync(database);
        Guid id;
        await using (var db = database.Open())
        {
            var job = new CampBggImport { ParticipantId = actor.Id, BggUsername = "owner", Status = CampBggImportStatus.Completed,
                ExpiresAt = Now.AddDays(1), DraftJson = CampBggImportDraftSerializer.Serialize(new(3, "owner", [Item(), Item(43)])) };
            db.Add(job); await db.SaveChangesAsync(); id = job.PublicId;
            Assert.Equal(1, (await Imports(db).ConfirmAsync(id, null, actor.Id, [42], [], default)).Added);
            job.ExpiresAt = Now.AddDays(-1); await db.SaveChangesAsync();
        }
        await using var replay = database.Open();
        Assert.True((await Imports(replay).ConfirmAsync(id, null, actor.Id, [43], [], default)).WasAlreadyConfirmed);
        Assert.Equal(42, (await replay.ParticipantCollectionItems.SingleAsync()).BggId);
    }

    [PostgreSqlFact]
    public async Task NotificationRecoveryReconsidersOnlyEligibleStatesAndConcurrentWorkersSendOnce()
    {
        await using var database = await Database.CreateAsync(); var actor = await SeedAsync(database);
        var counter = new Transport(); Guid gatheringId;
        await using (var db = database.Open())
        {
            var p = await db.Participants.SingleAsync(); p.PrivateChatStartedAt = Now;
            var g = GatheringRules.Create("club", Snapshot(), actor.Id, Now.AddMinutes(40), 1, 2, 4, null, false, Now);
            db.Add(g); db.NotificationPreferences.Add(new() { ParticipantId = p.Id, ReminderLeadMinutes = 60 });
            await db.SaveChangesAsync(); gatheringId = g.PublicId;
            await new GatheringReminderService(db, new(db, Time), Time).EnqueueDueAsync(default);
            (await db.Notifications.SingleAsync()).State = NotificationState.SuppressedByPreference;
            await db.SaveChangesAsync();
        }
        await using (var restore = database.Open())
            await new GatheringReminderService(restore, new(restore, Time), Time).EnqueueDueAsync(default);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        { await using var db = database.Open(); await new NotificationDispatcher(db, Time, counter).ProcessOneAsync(default); }));
        Assert.Equal(1, counter.Calls);
        await using (var states = database.Open())
        {
            foreach (var state in new[] { NotificationState.Failed, NotificationState.CannotMessageUser, NotificationState.DeliveryUnknown })
                states.Notifications.Add(new() { ParticipantId = actor.Id, Kind = NotificationKind.GatheringCancelled,
                    DeduplicationKey = state.ToString(), State = state, Text = "Отмена", NextAttemptAt = Now,
                    LastAttemptAt = Now.AddMinutes(-1), GatheringPublicId = gatheringId, CommunityKey = "club" });
            await states.SaveChangesAsync();
        }
        await using (var resumed = database.Open())
        { var dispatcher = new NotificationDispatcher(resumed, Time, counter); while (await dispatcher.ProcessOneAsync(default)) { } }
        Assert.Equal(3, counter.Calls);
        await using var verify = database.Open();
        Assert.Equal(3, await verify.Notifications.CountAsync(x => x.State == NotificationState.Delivered));
        Assert.Single(await verify.Notifications.Where(x => x.State == NotificationState.DeliveryUnknown).ToArrayAsync());
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [PostgreSqlFact]
    public async Task ExistingProfilesGetSeparateShareLinksAndKeepTheirVisibilityChoice()
    {
        await using var database = await Database.CreateAsync("20261127053804_WishlistTimeProposals");
        await using var db = database.Open();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Participants" ("TelegramUserId","DisplayName","CreatedAt","UpdatedAt")
            VALUES (111,'Первый игрок',now(),now()),(222,'Второй игрок',now(),now());
            """);

        await db.Database.MigrateAsync();
        var owners = await db.Participants.OrderBy(p => p.TelegramUserId).ToArrayAsync();
        Assert.Equal(2, owners.Length);
        Assert.All(owners, owner =>
        {
            Assert.True(owner.IsProfileVisible);
            Assert.NotEqual(Guid.Empty, owner.ShareId);
            Assert.DoesNotContain(owner.ShareId, owners.Select(p => p.PublicId));
        });
        Assert.NotEqual(owners[0].ShareId, owners[1].ShareId);

        owners[0].IsProfileVisible = false;
        await db.SaveChangesAsync();
        await db.Database.MigrateAsync();
        var saved = await db.Participants.AsNoTracking().SingleAsync(p => p.TelegramUserId == 111);
        Assert.False(saved.IsProfileVisible);
        Assert.Equal(owners[0].ShareId, saved.ShareId);
    }

    [PostgreSqlFact]
    public async Task MigrationsBackfillPersonalOwnershipWithoutLosingCampCommitmentsOrRegistration()
    {
        await using var database = await Database.CreateAsync("20260903073138_AddGatheringGuests");
        await using var db = database.Open();
        var snapshot = CollectionItemSnapshotSerializer.Serialize(Item().Snapshot);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Participants" ("Id","TelegramUserId","DisplayName","CreatedAt","UpdatedAt") VALUES (1,12345,'Игрок',now(),now());
            INSERT INTO "OyinQCommunities" ("Key","Name","TelegramChatId","Mode","TimeZoneId","IsActive","CreatedAt","UpdatedAt")
            VALUES ('a','Кэмп A',-1001,1,'Asia/Almaty',true,now(),now()),('b','Кэмп B',-1002,1,'Asia/Almaty',true,now(),now());
            INSERT INTO "Camps" ("Id","BotChatKey","BotChatMode","Name","BaseCollectionJson","Status","StartDate","EndDate","CreatedByTelegramUserId","CreatedAt","UpdatedAt")
            VALUES (1,'a',1,'Кэмп A',jsonb_build_object('version',2,'games',jsonb_build_array()),1,'2026-09-04','2026-09-06',12345,now(),now()),
                   (2,'b',1,'Кэмп B',jsonb_build_object('version',2,'games',jsonb_build_array()),1,'2026-09-04','2026-09-06',12345,now(),now());
            INSERT INTO "CampRegistrations" ("Id","CampId","ParticipantId","DaysStaying","NeedsAccommodation","City","CreatedAt","UpdatedAt")
            VALUES (1,1,1,1,false,'Алматы',now(),now());
            INSERT INTO "CampRegistrationDays" ("CampRegistrationId","Date") VALUES (1,'2026-09-04');
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "CampGameContributions" ("CampId","ParticipantId","BggId","ItemType","Source","Commitment","SnapshotJson","CreatedAt","UpdatedAt")
            VALUES (1,1,42,0,2,1,{snapshot}::jsonb,now(),now()),(2,1,42,0,1,0,{snapshot}::jsonb,now(),now());
            """);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE "Participants" SET "PreferredDisplayName" = 'Моё имя', "ActiveCommunityKey" = 'a';
            INSERT INTO "OyinQCommunities" ("Key","Name","TelegramChatId","Mode","TimeZoneId","IsActive","CreatedAt","UpdatedAt")
            VALUES ('club','Клуб',-1003,0,'UTC',true,now(),now());
            INSERT INTO "Clubs" ("Id","BotChatKey","BotChatMode","Name","CollectionJson","CollectionRevision","CreatedAt","UpdatedAt")
            VALUES (1,'club',0,'Клуб',jsonb_build_object('version',2,'games',jsonb_build_array(jsonb_build_object('bggId',42,'name','Игра'))),7,now(),now());
            UPDATE "Camps" SET "BaseCollectionJson" = (SELECT "CollectionJson" FROM "Clubs" WHERE "Id" = 1), "SourceClubId" = 1;
            INSERT INTO "GameGatherings" ("Id","PublicId","CommunityKey","GameSnapshotJson","OrganizerParticipantId","StartsAtUtc",
                "MinimumPlayers","DesiredPlayers","MaximumPlayers","CanTeachRules","Status","PublicationStatus","PublicationAttempts","CreatedAt","UpdatedAt")
            SELECT n,gen_random_uuid(),'a',jsonb_build_object('bggId',42,'name','Исторический снимок'),1,'2026-09-04 12:00:00+00',
                1,3,4,true,n,0,0,now(),now() FROM generate_series(1,5) n;
            INSERT INTO "GameGatheringParticipants" ("GameGatheringId","ParticipantId","Status","AttendanceOutcome","JoinedAt")
            SELECT "Id",1,0,0,now() FROM "GameGatherings";
            INSERT INTO "GameGatheringGuests" ("GameGatheringId","DisplayName","CreatedByParticipantId","CreatedAt","UpdatedAt")
            VALUES (1,'Гость',1,now(),now());
            INSERT INTO "CampBggImports" ("PublicId","CampId","ParticipantId","BggUsername","Status","ProgressCurrent","AttemptCount","CreatedAt","UpdatedAt","ExpiresAt")
            VALUES (gen_random_uuid(),1,1,'owner',0,0,0,now(),now(),now() + interval '1 day');
            """);
        // Compare every old column, including JSON, timestamps and foreign keys, after the upgrade.
        var preservedQueries = new[]
        {
            "SELECT to_jsonb(t)::text AS \"Value\" FROM \"Clubs\" t ORDER BY \"Id\"",
            "SELECT to_jsonb(t)::text AS \"Value\" FROM \"CampGameContributions\" t ORDER BY \"Id\"",
            "SELECT to_jsonb(t)::text AS \"Value\" FROM \"CampRegistrations\" t ORDER BY \"Id\"",
            "SELECT to_jsonb(t)::text AS \"Value\" FROM \"CampRegistrationDays\" t ORDER BY \"CampRegistrationId\",\"Date\"",
            "SELECT to_jsonb(t)::text AS \"Value\" FROM \"GameGatheringParticipants\" t ORDER BY \"Id\"",
            "SELECT to_jsonb(t)::text AS \"Value\" FROM \"CampBggImports\" t ORDER BY \"Id\"",
            "SELECT (to_jsonb(t) - ARRAY['ConfirmedWasPlayed','OutcomeRecordedAt','OutcomeRecordedByParticipantId','OutcomeRevision','LegacyPlayOutcomeJson'])::text AS \"Value\" FROM \"GameGatherings\" t ORDER BY \"Id\"",
            "SELECT (to_jsonb(t) - 'PublicId')::text AS \"Value\" FROM \"GameGatheringGuests\" t ORDER BY \"Id\"",
            "SELECT (to_jsonb(t) - ARRAY['PublicId','PrivateChatStartedAt','TelegramDeliveryBlockedAt'])::text AS \"Value\" FROM \"Participants\" t ORDER BY \"Id\"",
            "SELECT (to_jsonb(t) - ARRAY['StartDate','EndDate','StartsAtUtc','EndsAtUtc'])::text AS \"Value\" FROM \"Camps\" t ORDER BY \"Id\""
        };
        var before = new List<string[]>();
        foreach (var query in preservedQueries) before.Add(await db.Database.SqlQueryRaw<string>(query).ToArrayAsync());
        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();
        for (var i = 0; i < preservedQueries.Length; i++)
        {
            var after = await db.Database.SqlQueryRaw<string>(preservedQueries[i]).ToArrayAsync();
            Assert.Equal(before[i].Length, after.Length);
            for (var row = 0; row < after.Length; row++)
            {
                using var original = System.Text.Json.JsonDocument.Parse(before[i][row]);
                using var migrated = System.Text.Json.JsonDocument.Parse(after[row]);
                // Additive columns (e.g. import progress) are allowed; every original value must survive.
                foreach (var column in original.RootElement.EnumerateObject())
                    Assert.True(migrated.RootElement.TryGetProperty(column.Name, out var value)
                        && System.Text.Json.JsonElement.DeepEquals(column.Value, value),
                        $"Original column {column.Name} changed in row {row}: {preservedQueries[i]}");
            }
        }
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Null((await db.Participants.SingleAsync()).PrivateChatStartedAt);
        Assert.NotEqual(Guid.Empty, (await db.Participants.SingleAsync()).PublicId);
        Assert.NotEqual(Guid.Empty, (await db.GameGatheringGuests.SingleAsync()).PublicId);
        Assert.Empty(await db.GatheringPlayRecords.ToArrayAsync());
        Assert.Empty(await db.Notifications.ToArrayAsync());
        Assert.Empty(await db.ReleaseAnnouncements.ToArrayAsync());
        Assert.Single(await db.ParticipantCollectionItems.ToArrayAsync());
        Assert.Equal(CollectionItemSource.Manual, (await db.ParticipantCollectionItems.SingleAsync()).Source);
        Assert.Equal(new[] { CampBringCommitment.Bringing, CampBringCommitment.Available },
            await db.CampGameContributions.OrderBy(x => x.CampId).Select(x => x.Commitment).ToArrayAsync());
        Assert.Single(await db.CampRegistrations.Include(x => x.SelectedDays).ToArrayAsync());
        Assert.Single((await db.CampRegistrations.Include(x => x.SelectedDays).SingleAsync()).SelectedDays);
        Assert.Equal(new DateTimeOffset(2026, 9, 3, 19, 0, 0, TimeSpan.Zero), (await db.Camps.FirstAsync()).StartsAtUtc);
        Assert.Equal(new DateTimeOffset(2026, 9, 6, 19, 0, 0, TimeSpan.Zero), (await db.Camps.FirstAsync()).EndsAtUtc);
    }

    [PostgreSqlFact]
    public async Task CustomAnnouncementConcurrentSaveAndQueue_CreateOneMessageAndDelivery()
    {
        await using var database = await Database.CreateAsync(); var actor = await SeedAsync(database);
        var sends = new ReleaseSender();
        using var http = new HttpClient(new ReleaseBot());
        var bot = new Telegram.Bot.TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO", http);
        ReleaseAnnouncementService Service(AppDbContext db) => new(db,
            new AdminAuthorizationService(db, null!, Options.Create(new AdministrationOptions { SuperAdminTelegramUserIds = new HashSet<long> { actor.TelegramUserId } }), Time),
            bot, sends, Time);
        var request = Guid.NewGuid();
        await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var db = database.Open();
            await Service(db).SaveCustomAsync(actor.TelegramUserId, request, "Своё сообщение", default);
        }));
        await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var db = database.Open();
            await Service(db).QueueCustomAsync(actor.TelegramUserId, request, ["club"], true, false, default);
        }));
        await using var verify = database.Open();
        Assert.Single(await verify.ReleaseAnnouncements.ToArrayAsync());
        Assert.Single(await verify.ReleaseAnnouncementDeliveries.ToArrayAsync());
        Assert.Equal(0, sends.Calls);
        await Service(verify).DispatchOneAsync(default);
        Assert.Equal(1, sends.Calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(verify).SaveCustomAsync(actor.TelegramUserId, request, "Изменённый текст", default));
        Assert.Equal("Своё сообщение", (await verify.ReleaseAnnouncements.SingleAsync()).Text);
    }

    [PostgreSqlFact]
    public async Task ReleaseRecoveryAcrossScopesPreservesDeliveredAndUnknownAndRetriesOnlyFailed()
    {
        await using var database = await Database.CreateAsync(); var actor = await SeedAsync(database);
        var sends = new ReleaseSender();
        using var http = new HttpClient(new ReleaseBot());
        var bot = new Telegram.Bot.TelegramBotClient("123456:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO", http);
        ReleaseAnnouncementService Service(AppDbContext db) => new(db,
            new AdminAuthorizationService(db, null!, Options.Create(new AdministrationOptions { SuperAdminTelegramUserIds = new HashSet<long> { actor.TelegramUserId } }), Time),
            bot, sends, Time);
        await using (var db = database.Open())
        {
            await Service(db).QueueAsync(actor.TelegramUserId, ReleaseContent.Id, ["club"], true, false, default);
        }
        sends.FailPreparation = true;
        await using (var db = database.Open()) await Service(db).DispatchOneAsync(default);
        Assert.Equal(0, sends.Calls);
        sends.FailPreparation = false;
        await using (var db = database.Open())
        {
            Assert.Equal(ReleaseDeliveryState.Failed, (await db.ReleaseAnnouncementDeliveries.SingleAsync()).State);
            await Service(db).QueueAsync(actor.TelegramUserId, ReleaseContent.Id, ["club"], true, true, default);
        }
        await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ => { await using var db = database.Open(); await Service(db).DispatchOneAsync(default); }));
        Assert.Equal(1, sends.Calls);
        await using (var db = database.Open())
        {
            Assert.Equal(ReleaseDeliveryState.Delivered, (await db.ReleaseAnnouncementDeliveries.SingleAsync()).State);
            await Service(db).QueueAsync(actor.TelegramUserId, ReleaseContent.Id, ["club"], true, true, default);
            Assert.False(await Service(db).DispatchOneAsync(default));
            var row = await db.ReleaseAnnouncementDeliveries.SingleAsync();
            row.State = ReleaseDeliveryState.Delivering; row.AttemptedAt = Now.AddMinutes(-10); await db.SaveChangesAsync();
        }
        await using (var db = database.Open())
        {
            Assert.False(await Service(db).DispatchOneAsync(default));
            Assert.Equal(ReleaseDeliveryState.DeliveryUnknown, (await db.ReleaseAnnouncementDeliveries.SingleAsync()).State);
            await Service(db).QueueAsync(actor.TelegramUserId, ReleaseContent.Id, ["club"], true, true, default);
            Assert.False(await Service(db).DispatchOneAsync(default));
        }
        Assert.Equal(1, sends.Calls);
        await using (var interrupted = database.Open())
        {
            var row = await interrupted.ReleaseAnnouncementDeliveries.SingleAsync();
            row.State = ReleaseDeliveryState.Preparing; row.AttemptedAt = Now.AddMinutes(-10);
            await interrupted.SaveChangesAsync();
        }
        await using (var recovered = database.Open())
        {
            Assert.False(await Service(recovered).DispatchOneAsync(default));
            Assert.Equal(ReleaseDeliveryState.Failed, (await recovered.ReleaseAnnouncementDeliveries.SingleAsync()).State);
        }
        Assert.Equal(1, sends.Calls);
    }

    [PostgreSqlFact]
    public async Task SharedCollectionsCommitAtomicallyAcrossContextsAndRejectReciprocalLinks()
    {
        await using var database = await Database.CreateAsync();
        var actor = await SeedAsync(database);
        long sourceId, consumerId;
        await using (var db = database.Open())
        {
            sourceId = await db.Clubs.Select(x => x.Id).SingleAsync();
            var consumer = new Club { BotChat = new OyinQCommunity { Key = "consumer", Name = "Другой клуб",
                Mode = BotMode.Club, TelegramChatId = -10012346, TimeZoneId = "UTC", IsActive = true } };
            db.Clubs.Add(consumer); await db.SaveChangesAsync(); consumerId = consumer.Id;
            await new ClubCollectionService(db).CopyFromClubAsync(consumerId, sourceId, consumer.CollectionRevision, Now, default);
        }
        var game = new ClubCollectionGame(42, "Игра", null, null, 1, 4, null, []);
        await using (var writer = database.Open())
        {
            await new ClubCollectionService(writer).ReplaceAsync(sourceId, new(2, [game]), 1, Now, default);
        }
        await using (var reader = database.Open())
        {
            var state = await new ClubCollectionService(reader).GetAsync(consumerId, default);
            Assert.Equal(42, Assert.Single(state.Collection.Games).BggId); Assert.False(state.CanEdit);
            await Assert.ThrowsAsync<InvalidOperationException>(() => new ClubCollectionService(reader)
                .AddOrReplaceGameAsync(consumerId, game, state.Revision, Now, default));
        }
        // A failed import never replaces the committed source document.
        await using (var worker = database.Open())
        {
            var loader = new CampBggImportService(new Bgg());
            var service = new ClubBggImportService(worker, loader, Time, NullLogger<ClubBggImportService>.Instance);
            await service.QueueAsync(sourceId, "owner", default);
            await service.ProcessOneAsync(default);
            Assert.Equal(ClubBggImportStatus.Failed, (await worker.ClubBggImports.SingleAsync()).Status);
            Assert.Single((await new ClubCollectionService(worker).GetAsync(consumerId, default)).Collection.Games);
        }
        for (var repeat = 0; repeat < 2; repeat++)
        {
            await using var worker = database.Open();
            var imported = new ExternalGame[] { new(42, "Обновлённая игра", 1, 5, null, "https://boardgamegeek.com/boardgame/42"),
                new(43, "Добавленная игра", 2, 6, null, "https://boardgamegeek.com/boardgame/43") };
            var service = new ClubBggImportService(worker, new(new Bgg(importGames: imported)), Time, NullLogger<ClubBggImportService>.Instance);
            await service.QueueAsync(sourceId, "owner", default); await service.ProcessOneAsync(default);
            await using var reader = database.Open();
            var importedState = await new ClubCollectionService(reader).GetAsync(consumerId, default);
            Assert.Equal(3, importedState.Revision); // Replaying identical import does not publish another version.
            var games = importedState.Collection.Games;
            Assert.Equal(2, games.Count); Assert.Equal("Обновлённая игра", games.Single(x => x.BggId == 42).Name);
        }
        await using (var writer = database.Open())
        {
            var sync = new ClubBggImportService(writer, new(new Bgg()), Time, NullLogger<ClubBggImportService>.Instance);
            var target = Assert.Single(await sync.GetSyncTargetsAsync(default));
            var preview = await sync.SynchronizeAsync(target, [], false, default);
            Assert.Equal(2, preview.Removed);
            Assert.Equal(2, (await new ClubCollectionService(writer).GetAsync(consumerId, default)).Collection.Games.Count);
            var binding = await writer.OyinQCommunities.SingleAsync(x => x.Club!.Id == sourceId);
            binding.IsActive = false;
            await writer.SaveChangesAsync();
            Assert.Empty(await sync.GetSyncTargetsAsync(default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => sync.SynchronizeAsync(target, [], true, default));
            binding.IsActive = true;
            await writer.SaveChangesAsync();
            Assert.Equal(preview, await sync.SynchronizeAsync(target, [], true, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => sync.SynchronizeAsync(target, [], true, default));
            var remaining = await new ClubCollectionService(writer).GetAsync(consumerId, default);
            Assert.Equal(42, Assert.Single(remaining.Collection.Games).BggId);
            await new ClubCollectionService(writer).RemoveGameAsync(sourceId, 42, remaining.Revision, Now, default);
        }
        await using (var reader = database.Open())
        {
            Assert.Empty((await new ClubCollectionService(reader).GetAsync(consumerId, default)).Collection.Games);
            await Assert.ThrowsAsync<InvalidOperationException>(() => new ClubCollectionService(reader)
                .CopyFromClubAsync(sourceId, consumerId, 5, Now, default));
            Assert.Null((await reader.Clubs.AsNoTracking().SingleAsync(x => x.Id == sourceId)).SourceClubId);
        }
    }

    private sealed class ReleaseSender : ITelegramGroupMessageSender
    {
        public int Calls; public bool FailPreparation;
        public Task<Func<CancellationToken, Task<Telegram.Bot.Types.Message>>> PrepareMessageAsync(string key, string text,
            Telegram.Bot.Types.Enums.ParseMode mode, Telegram.Bot.Types.ReplyMarkups.ReplyMarkup? markup, CancellationToken ct)
        {
            if (FailPreparation) throw new HttpRequestException("preparation");
            return Task.FromResult<Func<CancellationToken, Task<Telegram.Bot.Types.Message>>>(token => SendMessageAsync(key, text, mode, markup, token));
        }
        public Task<Telegram.Bot.Types.Message> SendMessageAsync(string key, string text, Telegram.Bot.Types.Enums.ParseMode mode,
            Telegram.Bot.Types.ReplyMarkups.ReplyMarkup? markup, CancellationToken ct)
        { Interlocked.Increment(ref Calls); return Task.FromResult(new Telegram.Bot.Types.Message { Id = 123 }); }
        public Task<Telegram.Bot.Types.Message> SendPhotoAsync(string key, Telegram.Bot.Types.InputFile photo, string caption,
            Telegram.Bot.Types.Enums.ParseMode mode, Telegram.Bot.Types.ReplyMarkups.ReplyMarkup? markup, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class ReleaseBot : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var result = request.RequestUri!.AbsolutePath.Split('/').Last().ToLowerInvariant() switch
            {
                "getme" => """{"id":123456,"is_bot":true,"first_name":"OyinQ","username":"TestBot"}""",
                "getchatmember" => """{"status":"creator","user":{"id":123456,"is_bot":true,"first_name":"OyinQ"},"is_anonymous":false}""",
                "getchat" => """{"id":-10012345,"type":"supergroup","title":"Клуб","accent_color_id":0,"max_reaction_count":1}""",
                _ => throw new InvalidOperationException("Внешняя отправка запрещена тестом.")
            };
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new StringContent("{\"ok\":true,\"result\":" + result + "}", System.Text.Encoding.UTF8, "application/json") });
        }
    }
    private static GatheringGameSnapshot Snapshot() => new(GatheringGameSnapshot.CurrentVersion, 42, "Игра", null, null, 1, 4, null, [], "bgg", []);
    private static CreateGatheringCommand Command() => new("club", "bgg", 42, [], Now.AddHours(1), 1, 2, 4, null, false, true);
    private static GatheringManagementService Management(AppDbContext db, Bgg bgg) =>
        new(db, new(db, bgg), new(db, Time), new(db, new NotificationService(db, Time)), Time);
    private static CampBggImportCoordinator Imports(AppDbContext db) => new(db, new(db, new(db, Time), Time), new(db, Time), Time);
    private static CommunityDeletionService Deletion(AppDbContext db, long userId) => new(db,
        new AdminAuthorizationService(db, null!, Options.Create(new AdministrationOptions { SuperAdminTelegramUserIds = new HashSet<long> { userId } }), Time), Time);
    private static async Task<Participant> SeedAsync(Database database, bool camp = false)
    {
        await using var db = database.Open();
        Participant p;
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToHashSet();
        if (pending.Contains("20261127065643_ClubImportSourcesAndProfileVisibility"))
        {
            // Upgrade fixtures must use the old schema rather than current identity code before migration.
            var id = await db.Database.SqlQuery<long>($"INSERT INTO \"Participants\" (\"TelegramUserId\", \"DisplayName\", \"CreatedAt\", \"UpdatedAt\") VALUES (12345, 'Игрок', {Now}, {Now}) RETURNING \"Id\" AS \"Value\"").ToArrayAsync();
            p = new() { Id = Assert.Single(id), TelegramUserId = 12345, DisplayName = "Игрок" };
        }
        else p = await new ParticipantIdentityService(db, Time).GetOrCreateAsync(12345, null, "Игрок", null, default);
        var community = new OyinQCommunity { Key = "club", Name = "Сообщество", Mode = camp ? BotMode.Camp : BotMode.Club,
            TelegramChatId = -10012345, TimeZoneId = "UTC", IsActive = true };
        if (camp)
        {
            var c = new Camp { BotChat = community, Status = CampStatus.Active, StartsAtUtc = Now.AddDays(-1), EndsAtUtc = Now.AddDays(1),
                BaseCollectionJson = ClubCollectionSerializer.Serialize(new(2, [])) };
            db.Camps.Add(c); db.CampRegistrations.Add(new() { Camp = c, ParticipantId = p.Id, City = "Алматы", NeedsAccommodation = false,
                SelectedDays = [new() { Date = DateOnly.FromDateTime(Now.UtcDateTime) }] });
        }
        else if (pending.Contains("20261127071810_LiveCollectionSources"))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "OyinQCommunities" ("Key","Name","TelegramChatId","Mode","TimeZoneId","IsActive","CreatedAt","UpdatedAt")
                VALUES ('club','Сообщество',-10012345,0,'UTC',true,{Now},{Now})
                """);
            var document = ClubCollectionSerializer.Serialize(new(2, []));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Clubs" ("BotChatKey","BotChatMode","Name","CollectionJson","CollectionRevision","CreatedAt","UpdatedAt")
                VALUES ('club',0,'Сообщество',{document}::jsonb,1,{Now},{Now})
                """);
        }
        else db.Clubs.Add(new() { BotChat = community, CollectionJson = ClubCollectionSerializer.Serialize(new(2, [])) });
        await db.SaveChangesAsync(); return p;
    }
    private sealed class Bgg(Func<Task>? lookup = null, IReadOnlyList<ExternalGame>? importGames = null) : IBoardGameGeekClient
    {
        public IReadOnlyList<BggExpansion> Expansions { get; init; } = [];
        public async Task<BggGameDetails?> GetGameDetailsAsync(long id, CancellationToken ct)
        { if (lookup is not null) await lookup(); return new(new ExternalGame(42, "Игра", 1, 4, null, "https://boardgamegeek.com/boardgame/42"), Expansions); }
        public Task<IReadOnlyList<BggBaseGameSearchResult>> SearchAsync(string q, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<ExternalGame>> GetOwnedBaseGamesAsync(string u, CancellationToken ct) => importGames is null ? throw new NotSupportedException() : Task.FromResult(importGames);
        public Task<IReadOnlyList<BggCollectionItem>> GetCompleteOwnedItemsAsync(string username, CancellationToken ct,
            Func<int, int?, Task>? reportCounts = null) => importGames is null ? throw new NotSupportedException()
                : Task.FromResult<IReadOnlyList<BggCollectionItem>>(importGames.Select(x => new BggCollectionItem(x, false, [])).ToArray());
        public Task<IReadOnlyList<BggOwnedExpansion>> GetOwnedExpansionsAsync(string u, CancellationToken ct) => importGames is null ? throw new NotSupportedException() : Task.FromResult<IReadOnlyList<BggOwnedExpansion>>([]);
        public Task<IReadOnlyList<BggCollectionItem>> GetItemsByIdsAsync(IReadOnlyCollection<long> ids, CancellationToken ct) => Task.FromResult<IReadOnlyList<BggCollectionItem>>([]);
    }
    private sealed class Transport : INotificationTransport
    {
        public int Calls;
        public Task<NotificationReceipt> SendAsync(Notification n, Participant p, CancellationToken ct)
        { Interlocked.Increment(ref Calls); return Task.FromResult(new NotificationReceipt(123)); }
    }
    private sealed class SaveGate(TaskCompletionSource entered, TaskCompletionSource resume) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (data.Context!.ChangeTracker.Entries<GameGathering>().Any(x => x.State == EntityState.Added))
            { entered.TrySetResult(); await resume.Task.WaitAsync(TimeSpan.FromSeconds(15), ct); }
            return result;
        }
    }
    private sealed class LockObserver(TaskCompletionSource entered) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("OyinQCommunities") && command.CommandText.Contains("FOR UPDATE")) entered.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }
    private sealed class RejectGathering : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (data.Context!.ChangeTracker.Entries<GameGathering>().Any(x => x.State == EntityState.Added))
                throw new InvalidOperationException("Проверка отката после сохранения коллекции и вклада.");
            return ValueTask.FromResult(result);
        }
    }

    private sealed class RejectContribution : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (data.Context!.ChangeTracker.Entries<CampGameContribution>().Any(item => item.State == EntityState.Added))
                throw new InvalidOperationException("Отказ после записи владения, перед записью вкладов.");
            return ValueTask.FromResult(result);
        }
    }

    private sealed class Database(string adminConnection, string name) : IAsyncDisposable
    {
        public AppDbContext Open(params IInterceptor[] interceptors) => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(adminConnection) { Database = name, Pooling = false }.ConnectionString)
            .AddInterceptors(interceptors).Options);
        public static async Task<Database> CreateAsync(string? migration = null)
        {
            var connection = Environment.GetEnvironmentVariable("OYINQ_TEST_POSTGRES")
                ?? throw new InvalidOperationException("Тестовый PostgreSQL не настроен.");
            var name = "oyinq_test_" + Guid.NewGuid().ToString("N");
            await using var admin = new NpgsqlConnection(connection); await admin.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE {name}", admin); await command.ExecuteNonQueryAsync();
            var result = new Database(connection, name);
            try
            {
                await using var db = result.Open(); await db.GetService<IMigrator>().MigrateAsync(migration); return result;
            }
            catch { await result.DisposeAsync(); throw; }
        }
        public async ValueTask DisposeAsync()
        {
            await using var admin = new NpgsqlConnection(adminConnection); await admin.OpenAsync();
            await using var command = new NpgsqlCommand($"DROP DATABASE {name} WITH (FORCE)", admin);
            await command.ExecuteNonQueryAsync();
        }
    }
}
