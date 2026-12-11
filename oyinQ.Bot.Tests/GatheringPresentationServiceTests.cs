using oyinQ.Bot.Common.Options;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Features.Collections;
using oyinQ.Bot.Features.Catalog;

namespace oyinQ.Bot.Tests;

public sealed class GatheringPresentationServiceTests
{
    [Fact]
    public void PersonalParticipationUsesTheSameQueueAcrossListDetailsAndProfile()
    {
        var g = CreateGathering(true); g.OrganizerParticipantId = 1;
        g.Participants = [new() { Id = 4, ParticipantId = 3, Status = GatheringParticipationStatus.Waitlisted, JoinedAt = DateTimeOffset.UnixEpoch },
            new() { Id = 2, ParticipantId = 2, Status = GatheringParticipationStatus.Waitlisted, JoinedAt = DateTimeOffset.UnixEpoch },
            new() { Id = 3, ParticipantId = 4, Status = GatheringParticipationStatus.Confirmed }];
        Assert.Equal(new GatheringParticipationPresentation("Organizer", null), GatheringPresentationService.BuildParticipation(g, 1));
        Assert.Equal(new GatheringParticipationPresentation("Waitlisted", 2), GatheringPresentationService.BuildParticipation(g, 3));
        Assert.Equal(2, new GatheringPresentationService().BuildProfileSchedule(g, Community, 3).WaitlistPosition);
        Assert.Equal(new GatheringParticipationPresentation("Confirmed", null), GatheringPresentationService.BuildParticipation(g, 4));
        Assert.Equal("None", GatheringPresentationService.BuildParticipation(g, 99).Status);
        g.Participants.First(x => x.ParticipantId == 2).Status = GatheringParticipationStatus.Withdrawn;
        Assert.Equal(1, GatheringPresentationService.BuildParticipation(g, 3).WaitlistPosition);
    }

    [Fact]
    public void DurationAndBoxUncertaintyReachCardsDetailsAndAnnouncementWithoutOwnerDisclosure()
    {
        var g = CreateGathering(true);
        var game = GatheringGameSnapshotSerializer.Deserialize(g.GameSnapshotJson);
        g.GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(game with { MinPlayTimeMinutes = 90, MaxPlayTimeMinutes = 120 });
        var community = Community with { Mode = BotMode.Camp };
        var service = new GatheringPresentationService();
        var missing = GameProviderService.Describe(false, []);
        Assert.Equal("Коробка пока не подтверждена", service.BuildCard(g, community, missing).BoxWarning);
        Assert.Null(service.BuildCard(g, Community, missing).BoxWarning);
        Assert.Null(service.BuildCard(g, community, GameProviderService.Describe(true, [])).BoxWarning);
        Assert.Equal(90, service.BuildCard(g, community, missing).MinPlayTimeMinutes);
        Assert.Equal(120, service.BuildDetails(g, community).MaxPlayTimeMinutes);
        var html = service.BuildTelegramAnnouncement(g, community, missing).HtmlText;
        Assert.Contains("90–\u2060120\u00a0мин", html);
        Assert.Contains(missing.Warning!, html);
        Assert.True(html.IndexOf(missing.Warning!, StringComparison.Ordinal) > html.IndexOf("👥", StringComparison.Ordinal));
        Assert.True(html.IndexOf(missing.Warning!, StringComparison.Ordinal) < html.IndexOf("📖", StringComparison.Ordinal));
        g.Status = GatheringStatus.Cancelled;
        Assert.Null(service.BuildCard(g, community, missing).BoxWarning);
        Assert.DoesNotContain(missing.Warning!, service.BuildTelegramAnnouncement(g, community, missing).HtmlText);
    }

    [Theory]
    [InlineData(GatheringStatus.Cancelled, "❌ Сбор отменён")]
    [InlineData(GatheringStatus.Closed, "🔒 Запись закрыта")]
    [InlineData(GatheringStatus.Completed, "🏁 Сбор завершён")]
    public void ClosedOrPastAnnouncementsEndWithStateAndNeverInviteMorePlayers(GatheringStatus status, string label)
    {
        var g = CreateGathering(true); g.Status = status; g.CancellationReason = "Причина <&>";
        var service = new GatheringPresentationService();
        var html = service.BuildTelegramAnnouncement(g, Community).HtmlText;
        var ending = $"\n\n<b>{label}</b>" + (status == GatheringStatus.Cancelled ? "\nПричина: Причина &lt;&amp;&gt;" : "");
        Assert.EndsWith(ending, html);
        Assert.Contains("⏳ В очереди: Антон", html);
        Assert.Null(service.BuildCard(g, Community).Recruitment); Assert.Null(service.BuildDetails(g, Community).Recruitment);
        Assert.DoesNotContain("Ищем", html); Assert.DoesNotContain("Для старта", html);
        Assert.Contains("👥 2/5:", html);
        if (status != GatheringStatus.Cancelled) Assert.DoesNotContain("Причина:", html);
    }

    private static readonly BotCommunity Community =
        new("club", "Клуб", -1001, BotMode.Club, "UTC");

    [Fact]
    public void CardUsesThumbnailAndDetailUsesLargeImage()
    {
        var gathering = CreateGathering(canTeachRules: true);
        var service = new GatheringPresentationService();

        var card = service.BuildCard(gathering, Community);
        var detail = service.BuildDetails(gathering, Community);

        Assert.Equal("https://images.example/thumb.jpg", card.ImageUrl);
        Assert.Equal("https://images.example/large.jpg", detail.ImageUrl);
        Assert.Equal("Правила объясню", card.RulesText);
        Assert.Equal("✅ Набрано · есть места", card.StatusText);
        Assert.Equal("Sardar", card.OrganizerName);
        Assert.True(card.CanTeachRules);
        Assert.True(detail.CanTeachRules);
        Assert.Equal("Стратегия", card.TypeName);
        Assert.Equal("Стратегия", detail.TypeName);
        Assert.Equal(["Стратегия"], detail.TypeNames);
        Assert.Equal(["Научная фантастика"], detail.CategoryNames);
        Assert.Equal(["Совместная игра"], detail.MechanicNames);
        Assert.Equal(167791, card.BggId);
        Assert.Equal("https://boardgamegeek.com/boardgame/167791", card.BggUrl);
        Assert.Equal(card.BggUrl, detail.BggUrl);
        Assert.Equal(2, detail.OccupiedSeats);
        Assert.Equal(["Hellas & Elysium", "Prelude"], detail.Expansions);
        Assert.Equal("сб, 5 сентября, 19:00", card.LocalDateTime);
        Assert.Equal(card.LocalDateTime, detail.LocalDateTime);
    }

    [Fact]
    public void MissingClassificationAndBggId_AreOmittedWithoutPlaceholder()
    {
        var gathering = CreateGathering(canTeachRules: true);
        var snapshot = GatheringGameSnapshotSerializer.Deserialize(gathering.GameSnapshotJson);
        gathering.GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(snapshot with
        {
            BggId = null,
            Type = GameType.Other
        });
        var service = new GatheringPresentationService();

        var card = service.BuildCard(gathering, Community);
        var detail = service.BuildDetails(gathering, Community);
        var announcement = service.BuildTelegramAnnouncement(gathering, Community);

        Assert.Null(card.TypeName);
        Assert.Null(detail.TypeName);
        Assert.Null(card.BggUrl);
        Assert.Null(detail.BggUrl);
        Assert.Null(announcement.BggUrl);
        Assert.DoesNotContain("Другое", announcement.HtmlText);
    }

    [Fact]
    public void RecruitingStatusUsesConciseProductCopy()
    {
        var gathering = CreateGathering(canTeachRules: true);
        gathering.Status = GatheringStatus.Recruiting;

        Assert.Equal("🟡 Нужен +1", new GatheringPresentationService().BuildCard(gathering, Community).StatusText);
    }

    [Fact]
    public void ReadyGatheringShowsStatusAndRemainingPlayersOnce()
    {
        var gathering = CreateGathering(canTeachRules: true);
        gathering.MinimumPlayers = 2;
        gathering.DesiredPlayers = 3;
        var service = new GatheringPresentationService();

        var card = service.BuildCard(gathering, Community);
        var detail = service.BuildDetails(gathering, Community);

        Assert.Equal("✅ Набрано · есть места", card.StatusText);
        Assert.Equal(card.StatusText, detail.StatusText);
        Assert.Equal("+1 до оптимального", card.Recruitment?.Text);
        Assert.Equal(card.Recruitment, detail.Recruitment);
        Assert.Equal("Набрано · +1 до оптимального", GatheringRecruitment.Describe(gathering).Text);
    }

    [Fact]
    public void ClubAndCampGatheringsExposeTheSameGameMetadata()
    {
        var gathering = CreateGathering(canTeachRules: true);
        var service = new GatheringPresentationService();

        var club = service.BuildCard(gathering, Community);
        var camp = service.BuildCard(gathering,
            new BotCommunity("camp", "Кэмп", -1002, BotMode.Camp, "UTC"));

        Assert.Equal(club.TypeName, camp.TypeName);
        Assert.Equal(club.BggUrl, camp.BggUrl);
    }

    [Fact]
    public void MissingImagesAreRepresentedAsNull()
    {
        var gathering = CreateGathering(canTeachRules: false);
        var snapshot = GatheringGameSnapshotSerializer.Deserialize(gathering.GameSnapshotJson);
        gathering.GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(snapshot with
        {
            ThumbnailImageUrl = null,
            ImageUrl = null
        });
        var service = new GatheringPresentationService();

        var card = service.BuildCard(gathering, Community);
        var detail = service.BuildDetails(gathering, Community);

        Assert.Null(card.ImageUrl);
        Assert.Null(detail.ImageUrl);
        Assert.Empty(detail.RulesText);
    }

    [Fact]
    public void CardTruncatesDescriptionAndTelegramIncludesConcisePresentation()
    {
        var gathering = CreateGathering(canTeachRules: true);
        gathering.Description = new string('а', 150);
        gathering.Participants.First(x => x.Status == GatheringParticipationStatus.Confirmed).Participant = new() { DisplayName = "Алия" };
        var snapshot = GatheringGameSnapshotSerializer.Deserialize(gathering.GameSnapshotJson);
        gathering.GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(snapshot with
            { MinPlayTimeMinutes = 90, MaxPlayTimeMinutes = 120, Complexity = GameComplexity.Medium });
        var service = new GatheringPresentationService();

        var card = service.BuildCard(gathering, Community);
        var announcement = service.BuildTelegramAnnouncement(gathering, Community);

        Assert.Equal(120, card.Description?.Length);
        Assert.EndsWith("…", card.Description);
        var html = announcement.HtmlText;
        Assert.Equal(new[]
        {
            "<b>Terraforming Mars</b> | 🟡 Средняя",
            "📅 сб, 5 сентября, 19:00 | ⏱️ 90–\u2060120\u00a0мин",
            "👥 2/5: Sardar, Алия",
            "⏳ В очереди: Антон",
            "Дополнения: Hellas &amp; Elysium, Prelude",
            "", "📖 Правила объясню", $"<blockquote>{gathering.Description}</blockquote>",
            "", "<b>🔴 Для старта нужен ещё 1 игрок</b>"
        }, html.Split('\n'));
        Assert.Equal("https://images.example/large.jpg", announcement.ImageUrl);
    }

    [Fact]
    public void LongExpansionListKeepsShortRosterAndFullDescription()
    {
        var g = CreateGathering(true);
        g.Description = new string('а', 240) + " Вход со двора, второй этаж.";
        g.Participants.First(x => x.Status == GatheringParticipationStatus.Confirmed).Participant =
            new() { TelegramUserId = 2, DisplayName = "Алия <&>" };
        g.Guests.Add(new() { DisplayName = "Сергей" });
        g.Expansions = Enumerable.Range(1, 12).Select(i => new GameGatheringExpansion
            { BggId = i, Name = new string('Д', 100) }).ToList();

        var html = new GatheringPresentationService().BuildTelegramAnnouncement(g, Community).HtmlCaption;
        var visible = Visible(html);
        Assert.InRange(visible.Length, 1, 1024);
        Assert.Contains(g.Description, visible);
        Assert.Contains("Дополнений: 12 · список в сборе", visible);
        Assert.Contains("Алия &lt;&amp;&gt;", html);
        Assert.Contains("Сергей <i>(гость)</i>", html);
        Assert.Contains("👥 3/5: Sardar, Алия <&>, Сергей (гость)\n⏳ В очереди: Антон", visible);
    }

    [Fact]
    public void CompleteRosterIsShownWhenItFitsTheCaption()
    {
        var g = CreateGathering(true);
        g.Participants.Clear();
        g.Guests = Enumerable.Range(1, 10).Select(i => new GameGatheringGuest
            { Id = i, DisplayName = $"Гость {i}" }).ToList();
        var html = new GatheringPresentationService().BuildTelegramAnnouncement(g, Community).HtmlText;
        Assert.Contains("Гость 10", html);
        Assert.Equal(10, html.Split("<i>(гость)</i>").Length - 1);
    }

    [Fact]
    public void NoTeachingOfferDoesNotInventExperienceRequirementOrEmptySections()
    {
        var g = CreateGathering(false);
        g.Description = null;
        g.Expansions.Clear();
        g.Participants.Clear();
        var service = new GatheringPresentationService();
        var html = service.BuildTelegramAnnouncement(g, Community).HtmlText;
        Assert.Empty(service.BuildCard(g, Community).RulesText);
        Assert.Empty(service.BuildDetails(g, Community).RulesText);
        Assert.DoesNotContain("Правила", html);
        Assert.DoesNotContain("Опыт", html);
        Assert.DoesNotContain("Дополнения", html);
        Assert.DoesNotContain("Участники:", html);
        Assert.DoesNotContain("<blockquote", html);
        Assert.DoesNotContain("В очереди", html);
        Assert.DoesNotContain("\n\n\n", html);
        Assert.Contains("👥 1/5: Sardar\n\n<b>🔴", html);
    }

    [Theory]
    [InlineData(0, GatheringStatus.Recruiting, "🟡 Нужен +2", "🔴 Для старта нужны ещё 2 игрока")]
    [InlineData(1, GatheringStatus.Recruiting, "🟡 Нужен +1", "🔴 Для старта нужен ещё 1 игрок")]
    [InlineData(2, GatheringStatus.Ready, "✅ Набрано · есть места", "🟡 Ищем ещё 1 игрока")]
    [InlineData(3, GatheringStatus.Ready, "✅ Набрано · есть места", "🟢 Состав набран, есть ещё 1 место")]
    [InlineData(4, GatheringStatus.Full, "⏳ Мест нет · можно в очередь", "✅ Состав набран")]
    public void ActiveStatusUsesCanonicalOccupancyAcrossCardsDetailsAndTelegram(
        int guests, GatheringStatus status, string expected, string announcementStatus)
    {
        var g = CreateGathering(false);
        g.Participants = [new() { Status = GatheringParticipationStatus.Waitlisted }];
        g.Guests = Enumerable.Range(0, guests).Select(_ => new GameGatheringGuest { DisplayName = "Гость" }).ToList();
        GatheringCapacity.SynchronizeScheduledStatus(g);
        Assert.Equal(status, g.Status);
        var service = new GatheringPresentationService();
        Assert.Equal(expected, service.BuildCard(g, Community).StatusText);
        Assert.Equal(expected, service.BuildDetails(g, Community).StatusText);
        var message = service.BuildTelegramAnnouncement(g, Community).HtmlText.ReplaceLineEndings("\n");
        Assert.EndsWith($"\n\n<b>{announcementStatus}</b>", message);
    }

    [Fact]
    public void OrganizerTextAndExpandableGameSummaryAreIndependent()
    {
        var g = CreateGathering(false);
        var service = new GatheringPresentationService();
        const string fallback = "Game & goal.";
        const string author = "Го <форбик>\n\n  Как есть & без правок!";
        g.Description = author;
        var html = service.BuildTelegramAnnouncement(g, Community, gameDescription: fallback).HtmlCaption;
        Assert.Contains("<blockquote>Го &lt;форбик&gt;\n\n  Как есть &amp; без правок!</blockquote>", html);
        Assert.Contains("<b>От организатора</b>", html);
        Assert.Contains("<b>Об игре</b>\n<blockquote expandable>Game &amp; goal.</blockquote>", html);
        Assert.True(html.IndexOf("Как есть", StringComparison.Ordinal) < html.IndexOf("Об игре", StringComparison.Ordinal));
        var organizerOnly = service.BuildTelegramAnnouncement(g, Community).HtmlCaption;
        Assert.Contains("Как есть", organizerOnly);
        Assert.DoesNotContain("От организатора", organizerOnly);
        g.HideGameSummary = true;
        Assert.Equal(organizerOnly, service.BuildTelegramAnnouncement(g, Community, gameDescription: fallback).HtmlCaption);
        g.HideGameSummary = false;
        g.Description = "  \t";
        var automatic = service.BuildTelegramAnnouncement(g, Community, gameDescription: fallback).HtmlCaption;
        Assert.Contains("<blockquote expandable>Game &amp; goal.</blockquote>", automatic);
        Assert.DoesNotContain("От организатора", automatic);
        Assert.DoesNotContain("<blockquote", service.BuildTelegramAnnouncement(g, Community).HtmlText);
        Assert.Equal("  \t", service.BuildDetails(g, Community).Description);
    }

    [Fact]
    public void CaptionShortensGameSummaryBeforeOrganizerTextOrGatheringFacts()
    {
        var g = CreateGathering(true);
        g.Description = "  Вход со двора. " + new string('я', 250) + "\n  До встречи!  ";
        var summary = string.Concat(Enumerable.Repeat("🎲<&> ", 290)) + "Конец описания.";
        var service = new GatheringPresentationService();
        var announcement = service.BuildTelegramAnnouncement(g, Community, gameDescription: summary);
        var caption = Visible(announcement.HtmlCaption);
        Assert.InRange(caption.Length, 1, 1024);
        Assert.Contains(g.Description, caption);
        Assert.Contains("📖 Правила объясню", caption);
        Assert.Contains("<blockquote expandable>", announcement.HtmlCaption);
        Assert.DoesNotContain("Конец описания.", caption);
        Assert.Contains(summary, Visible(announcement.HtmlText));
    }

    [Fact]
    public void RosterStartsWithOrganizerThenOrdersSignupsAndGuestReservationsAndListsQueueSeparately()
    {
        var g = CreateGathering(false);
        g.OrganizerDisplayNameOverride = "Орг <&>";
        var t = DateTimeOffset.UnixEpoch;
        GameGatheringParticipant Member(int id, int minutes, GatheringParticipationStatus status, string name) => new()
        {
            Id = id, ParticipantId = id, Participant = new() { Id = id, DisplayName = name }, JoinedAt = t.AddMinutes(minutes), Status = status
        };
        var late = Member(5, 3, GatheringParticipationStatus.Confirmed, "Поздний");
        late.DisplayNameOverride = "Ali";
        g.Participants = [late, Member(6, 4, GatheringParticipationStatus.Waitlisted, "Максим"),
            Member(4, 1, GatheringParticipationStatus.Confirmed, "Диана"), Member(8, -1, GatheringParticipationStatus.Withdrawn, "Ушёл"),
            Member(7, 2, GatheringParticipationStatus.Waitlisted, "Виктор")];
        g.Guests = [new() { Id = 9, CreatedAt = t.AddMinutes(2), DisplayName = "Место для Нины" }];
        var html = new GatheringPresentationService().BuildTelegramAnnouncement(g, Community).HtmlCaption;
        Assert.Contains("👥 4/5: Орг &lt;&amp;&gt;, Диана, Место для Нины <i>(гость)</i>, Ali\n⏳ В очереди: Виктор, Максим", html);
        Assert.DoesNotContain("Ушёл", html);
        Assert.Equal(5, g.Participants.First().Id);
    }

    [Theory]
    [InlineData(2, "2 места")]
    [InlineData(5, "5 мест")]
    [InlineData(11, "11 мест")]
    [InlineData(21, "21 место")]
    public void WishGatheringUsesCanonicalRosterAndKeepsCampBoxWarning(int remaining, string seats)
    {
        var g = CreateGathering(false);
        g.Participants.Clear();
        g.MinimumPlayers = g.DesiredPlayers = 1;
        g.MaximumPlayers = 1 + remaining;
        var game = GatheringGameSnapshotSerializer.Deserialize(g.GameSnapshotJson);
        g.GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(game with { Source = "demand" });
        var html = new GatheringPresentationService().BuildTelegramAnnouncement(g, Community with { Mode = BotMode.Camp },
            GameProviderService.Describe(false, [])).HtmlCaption;
        Assert.Contains($"👥 1/{g.MaximumPlayers}: Sardar", html);
        Assert.Contains("Коробка пока не подтверждена", html);
        Assert.EndsWith($"<b>🟢 Состав набран, есть ещё {seats}</b>", html);
    }

    [Fact]
    public void LongHistoricalProseFitsBothTransportsAndPreservesOriginalDetails()
    {
        var g = CreateGathering(true);
        g.Status = GatheringStatus.Cancelled;
        g.CancellationReason = new string('я', 158) + "🎲<&>" + new string('я', 250);
        g.Description = "Первая строка\n" + string.Concat(Enumerable.Repeat("🎲<&>", 1300));
        var service = new GatheringPresentationService();
        var announcement = service.BuildTelegramAnnouncement(g, Community);
        foreach (var (html, limit) in new[] { (announcement.HtmlCaption, 1024), (announcement.HtmlText, 4096) })
        {
            var visible = Visible(html);
            Assert.Contains("❌ Сбор отменён\nПричина: ", visible);
            Assert.Contains("<blockquote expandable>Первая строка\n", html);
            Assert.Contains("…</blockquote>", html);
            Assert.DoesNotContain("\uFFFD", visible);
            Assert.InRange(visible.Length, 1, limit);
        }
        Assert.True(Visible(announcement.HtmlText).Length > 1024);
        Assert.Equal(g.Description, service.BuildDetails(g, Community).Description);
        Assert.Equal(g.CancellationReason, service.BuildDetails(g, Community).CancellationReason);
    }

    [Theory]
    [InlineData(GameComplexity.Light, "Очень лёгкая")]
    [InlineData(GameComplexity.MediumLight, "Лёгкая")]
    [InlineData(GameComplexity.Medium, "Средняя")]
    [InlineData(GameComplexity.MediumHeavy, "Сложная")]
    [InlineData(GameComplexity.Heavy, "Очень сложная")]
    public void ComplexityUsesSnapshotAndSamePresentationInCardsDetailsAndTelegram(GameComplexity level, string label)
    {
        var gathering = CreateGathering(true);
        var service = new GatheringPresentationService();
        Assert.Null(service.BuildCard(gathering, Community).ComplexityInfo);
        var unknown = service.BuildTelegramAnnouncement(gathering, Community).HtmlText;
        Assert.Equal("<b>Terraforming Mars</b>", unknown.Split('\n')[0]);
        Assert.Equal("📅 сб, 5 сентября, 19:00", unknown.Split('\n')[1]);
        var snapshot = GatheringGameSnapshotSerializer.Deserialize(gathering.GameSnapshotJson);
        gathering.GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(snapshot with
        { ComplexityWeight = 2.1234m, Complexity = level });
        var card = service.BuildCard(gathering, Community);
        Assert.Equal(label, card.ComplexityInfo!.DisplayName);
        Assert.Equal(2.1234m, card.ComplexityInfo.Weight);
        Assert.Equal(card.ComplexityInfo, service.BuildDetails(gathering, Community).ComplexityInfo);
        var color = level <= GameComplexity.MediumLight ? "🟢" : level == GameComplexity.Medium ? "🟡" : "🔴";
        var difficulty = $" | {color} {label}";
        Assert.Contains(difficulty, service.BuildTelegramAnnouncement(gathering, Community).HtmlText);
        gathering.Description = new string('x', 220);
        for (var index = 0; index < 30; index++)
            gathering.Guests.Add(new GameGatheringGuest { DisplayName = new string('я', 100) });
        var html = service.BuildTelegramAnnouncement(gathering, Community).HtmlCaption;
        Assert.Contains(difficulty, html);
        var visible = Visible(html);
        Assert.True(visible.Length <= 1024);
    }

    private static GameGathering CreateGathering(bool canTeachRules) => new()
    {
        PublicId = Guid.NewGuid(),
        StartsAtUtc = new DateTimeOffset(2026, 9, 5, 19, 0, 0, TimeSpan.Zero),
        MinimumPlayers = 3,
        DesiredPlayers = 4,
        MaximumPlayers = 5,
        Description = "Новичкам тоже можно.",
        CanTeachRules = canTeachRules,
        Status = GatheringStatus.Ready,
        GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(new GatheringGameSnapshot(
            GatheringGameSnapshot.CurrentVersion,
            167791,
            "Terraforming Mars",
            "https://images.example/thumb.jpg",
            "https://images.example/large.jpg",
            1,
            5,
            "4",
            [],
            "catalog",
            [],
            Type: GameType.Strategy,
            Categories: [new GameTaxonomyItem(1016, "Science Fiction")],
            Mechanics: [new GameTaxonomyItem(2023, "Cooperative Game")])),
        OrganizerParticipant = new Participant { DisplayName = "Sardar" },
        Participants =
        [
            new GameGatheringParticipant { ParticipantId = 2, Participant = new() { DisplayName = "Алия" }, Status = GatheringParticipationStatus.Confirmed },
            new GameGatheringParticipant { ParticipantId = 3, Participant = new() { DisplayName = "Антон" }, Status = GatheringParticipationStatus.Waitlisted }
        ],
        Expansions =
        [
            new GameGatheringExpansion { BggId = 2, Name = "Prelude" },
            new GameGatheringExpansion { BggId = 3, Name = "Hellas & Elysium" }
        ]
    };
    internal static string Visible(string html) => System.Xml.Linq.XElement.Parse(
        "<root>" + html.Replace("<blockquote expandable>", "<blockquote expandable=\"true\">") + "</root>",
        System.Xml.Linq.LoadOptions.PreserveWhitespace).Value;
}
