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
        Assert.True(html.IndexOf(missing.Warning!, StringComparison.Ordinal) > html.IndexOf("За столом:", StringComparison.Ordinal));
        Assert.True(html.IndexOf(missing.Warning!, StringComparison.Ordinal) < html.IndexOf("Организатор:", StringComparison.Ordinal));
        g.Status = GatheringStatus.Cancelled;
        Assert.Null(service.BuildCard(g, community, missing).BoxWarning);
        Assert.DoesNotContain(missing.Warning!, service.BuildTelegramAnnouncement(g, community, missing).HtmlText);
    }

    [Theory]
    [InlineData(GatheringStatus.Cancelled, "Сбор отменён.")]
    [InlineData(GatheringStatus.Closed, "Запись закрыта.")]
    [InlineData(GatheringStatus.Completed, "Запись завершена.")]
    public void ClosedOrPastAnnouncementsLeadWithStateAndNeverInviteMorePlayers(GatheringStatus status, string label)
    {
        var g = CreateGathering(true); g.Status = status; g.CancellationReason = "Причина <&>";
        var service = new GatheringPresentationService();
        var html = service.BuildTelegramAnnouncement(g, Community).HtmlText;
        Assert.Equal(label, html.Split('\n')[1].TrimEnd('\r'));
        Assert.Contains("В очереди: 1", html);
        Assert.Null(service.BuildCard(g, Community).Recruitment); Assert.Null(service.BuildDetails(g, Community).Recruitment);
        Assert.DoesNotContain("ждём", html); Assert.DoesNotContain("для начала", html);
        Assert.Contains("За столом: 2 из 5", html);
        if (status == GatheringStatus.Cancelled) Assert.Contains("Причина &lt;&amp;&gt;", html.Split('\n')[2]);
        else Assert.DoesNotContain("Причина:", html);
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
        var lines = html.Split('\n').Select(x => x.TrimEnd('\r')).ToArray();
        Assert.Equal("<b>🎲 Terraforming Mars</b>", lines[0]);
        Assert.Equal("Запись открыта. Минимум набран.", lines[1]);
        Assert.Equal("", lines[2]);
        Assert.Equal("📅 сб, 5 сентября, 19:00 ·\u00a090–\u2060120\u00a0мин", lines[3]);
        Assert.Equal("За столом: 2 из 5", lines[4]);
        var sections = new[] { "Сложность: средняя", "Дополнения:", gathering.Description, "Организатор:", "объяснит правила", "Участники:", "Алия", "В очереди: 1" };
        var previous = -1;
        foreach (var section in sections)
        {
            var position = html.IndexOf(section, StringComparison.Ordinal);
            Assert.True(position > previous, $"Missing or out of order: {section}");
            previous = position;
        }
        Assert.EndsWith("В очереди: 1", html);
        Assert.DoesNotContain(" — ", html);
        Assert.DoesNotContain("ждём", html);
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

        var html = new GatheringPresentationService().BuildTelegramAnnouncement(g, Community).HtmlText;
        var visible = System.Xml.Linq.XElement.Parse("<root>" + html + "</root>").Value;
        Assert.InRange(visible.Length, 1, 1024);
        Assert.Contains(g.Description, visible);
        Assert.Contains("Дополнений: 12 · список в сборе", visible);
        Assert.Contains("Алия &lt;&amp;&gt;", html);
        Assert.Contains("Сергей <i>(гость)</i>", html);
        Assert.Contains("За столом: 3 из 5", visible);
        Assert.DoesNotContain("Продолжение", visible);
        Assert.Contains($"Сергей <i>(гость)</i>{Environment.NewLine}В очереди: 1", html);
    }

    [Fact]
    public void LargeRosterHasBoundedPreviewEvenBelowCaptionLimit()
    {
        var g = CreateGathering(true);
        g.Participants.Clear();
        g.Guests = Enumerable.Range(1, 10).Select(i => new GameGatheringGuest
            { Id = i, DisplayName = $"Гость {i}" }).ToList();
        var html = new GatheringPresentationService().BuildTelegramAnnouncement(g, Community).HtmlText;
        Assert.Contains("Гость 4", html);
        Assert.DoesNotContain("Гость 5", html);
        Assert.Contains("В карточке сбора ещё 6.", html);
        Assert.Equal(4, html.Split("<i>(гость)</i>").Length - 1);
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
        Assert.DoesNotContain("объяснит правила", html);
        Assert.DoesNotContain("Опыт", html);
        Assert.DoesNotContain("Дополнения", html);
        Assert.DoesNotContain("Участники:", html);
        Assert.DoesNotContain(string.Concat(Enumerable.Repeat(Environment.NewLine, 3)), html);
    }

    [Theory]
    [InlineData(0, GatheringStatus.Recruiting, "🟡 Нужен +2", "Запись открыта.\nДля старта нужны ещё 2 игрока.")]
    [InlineData(1, GatheringStatus.Recruiting, "🟡 Нужен +1", "Запись открыта.\nДля старта нужен ещё 1 игрок.")]
    [InlineData(2, GatheringStatus.Ready, "✅ Набрано · есть места", "Запись открыта. Минимум набран.")]
    [InlineData(3, GatheringStatus.Ready, "✅ Набрано · есть места", "Запись открыта. Минимум набран.")]
    [InlineData(4, GatheringStatus.Full, "⏳ Мест нет · можно в очередь", "Мест нет. Можно в очередь.")]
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
        Assert.StartsWith($"<b>🎲 Terraforming Mars</b>\n{announcementStatus}\n\n📅", message);
    }

    [Fact]
    public void TruncatedProseExplicitlyPointsToTheGatheringAndKeepsValidHtml()
    {
        var g = CreateGathering(true);
        g.Status = GatheringStatus.Cancelled;
        g.CancellationReason = new string('я', 158) + "🎲<&>" + new string('я', 250);
        var html = new GatheringPresentationService().BuildTelegramAnnouncement(g, Community).HtmlText;
        var visible = System.Xml.Linq.XElement.Parse("<root>" + html + "</root>").Value;
        Assert.Contains("Сбор отменён.", visible);
        Assert.Contains("Полный текст в карточке сбора.", visible);
        Assert.DoesNotContain("\uFFFD", visible);
        Assert.InRange(visible.Length, 1, 1024);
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
        Assert.Equal("<b>🎲 Terraforming Mars</b>", unknown.Split('\n')[0].TrimEnd('\r'));
        Assert.DoesNotContain("Сложность:", unknown);
        Assert.Equal("📅 сб, 5 сентября, 19:00", unknown.Split('\n')[3].TrimEnd('\r'));
        var snapshot = GatheringGameSnapshotSerializer.Deserialize(gathering.GameSnapshotJson);
        gathering.GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(snapshot with
        { ComplexityWeight = 2.1234m, Complexity = level });
        var card = service.BuildCard(gathering, Community);
        Assert.Equal(label, card.ComplexityInfo!.DisplayName);
        Assert.Equal(2.1234m, card.ComplexityInfo.Weight);
        Assert.Equal(card.ComplexityInfo, service.BuildDetails(gathering, Community).ComplexityInfo);
        var difficulty = $"Сложность: {label.ToLowerInvariant()}";
        Assert.Contains(difficulty, service.BuildTelegramAnnouncement(gathering, Community).HtmlText);
        gathering.Description = new string('x', 220);
        for (var index = 0; index < 30; index++)
            gathering.Guests.Add(new GameGatheringGuest { DisplayName = new string('я', 100) });
        var html = service.BuildTelegramAnnouncement(gathering, Community).HtmlText;
        Assert.Contains(difficulty, html);
        var visible = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", ""));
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
            new GameGatheringParticipant { ParticipantId = 2, Status = GatheringParticipationStatus.Confirmed },
            new GameGatheringParticipant { ParticipantId = 3, Status = GatheringParticipationStatus.Waitlisted }
        ],
        Expansions =
        [
            new GameGatheringExpansion { BggId = 2, Name = "Prelude" },
            new GameGatheringExpansion { BggId = 3, Name = "Hellas & Elysium" }
        ]
    };
}
