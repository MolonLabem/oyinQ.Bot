using Microsoft.Extensions.Options;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;
using oyinQ.Bot.Features.Notifications;

namespace oyinQ.Bot.Tests;

public sealed class WishTimeConflictNoticeTests
{
    [Theory]
    [InlineData("confirmed", true)]
    [InlineData("organizes", true)]
    [InlineData("waitlistedElsewhere", false)]
    [InlineData("waitlistedHere", false)]
    [InlineData("adjacent", false)]
    [InlineData("disabledWarnings", false)]
    [InlineData("disabledNotices", false)]
    public async Task PrivateAutoEnrollmentNoticeUsesCurrentCommitmentsAndPreferences(string scenario, bool warn)
    {
        await using var f = new PlanningFixture();
        f.Other.PrivateChatStartedAt = f.Clock.Now;
        var gathering = f.Gathering("club", f.Clock.Now.AddHours(5));
        gathering.Community.TelegramChatId = -100123;
        var other = f.Gathering("private-community", scenario == "adjacent" ? GatheringPlayTiming.EstimatedEnd(gathering) : gathering.StartsAtUtc.AddMinutes(-15));
        other.Community.Name = "Другое закрытое сообщество";
        var hiddenGame = GatheringGameSnapshotSerializer.Deserialize(other.GameSnapshotJson) with { Name = "Скрытая игра" };
        other.GameSnapshotJson = GatheringGameSnapshotSerializer.Serialize(hiddenGame);
        if (scenario == "organizes")
        {
            other.OrganizerParticipant = f.Other;
            other.OrganizerParticipantId = f.Other.Id;
        }
        else other.Participants.Add(new() { Participant = f.Other, Status = scenario == "waitlistedElsewhere"
            ? GatheringParticipationStatus.Waitlisted : GatheringParticipationStatus.Confirmed });
        var seat = scenario == "waitlistedHere" ? GatheringParticipationStatus.Waitlisted : GatheringParticipationStatus.Confirmed;
        gathering.Participants.Add(new() { Participant = f.Other, Status = seat });
        var poll = new WishTimeProposal { HostId = f.Me.Id, AutoEnrollVoters = true, Slots = [gathering.StartsAtUtc],
            CommunityKey = "club", GatheringId = gathering.PublicId };
        poll.Votes.Add(new() { Participant = f.Other, Slot = 0, VotedAt = f.Clock.Now });
        f.Db.WishTimeProposals.Add(poll);
        var notice = new Notification { Participant = f.Other, GatheringPublicId = gathering.PublicId, CommunityKey = "club",
            ProposalId = poll.Id, ProposalSlot = 0, Kind = NotificationKind.WishTimeGathering };
        f.Db.Notifications.Add(notice);
        if (scenario == "disabledNotices")
            f.Db.NotificationPreferences.Add(new() { Participant = f.Other, WishlistGathering = false });
        await f.Db.SaveChangesAsync();

        var delivery = new PrivateDelivery();
        var conflicts = new GatheringScheduleConflictService(f.Db, Options.Create(new GatheringPlanningOptions {
            ScheduleConflictWarningWindowMinutes = scenario == "disabledWarnings" ? 0 : 120 }));
        var dispatcher = new NotificationDispatcher(f.Db, f.Clock, delivery, membership: delivery, conflicts: conflicts);
        Assert.True(await dispatcher.ProcessOneAsync(default));
        Assert.Equal(seat, gathering.Participants.Single().Status);
        if (scenario == "disabledNotices")
        {
            Assert.Equal(NotificationState.SuppressedByPreference, notice.State);
            Assert.Empty(delivery.Messages);
            Assert.Empty(delivery.MembershipChecks);
            return;
        }
        Assert.Equal(new[] { (gathering.Community.TelegramChatId, f.Other.TelegramUserId) }, delivery.MembershipChecks);
        var (recipient, text) = Assert.Single(delivery.Messages);
        Assert.Equal(f.Other.Id, recipient);
        Assert.Equal(warn, text.Contains("Проверьте календарь"));
        Assert.DoesNotContain(other.Community.Name, text);
        Assert.DoesNotContain(hiddenGame.Name, text);
        Assert.DoesNotContain(other.PublicId.ToString(), text);
    }

    private sealed class PrivateDelivery : ICommunityMembershipVerifier, INotificationTransport
    {
        public List<(long, long)> MembershipChecks { get; } = [];
        public List<(long, string)> Messages { get; } = [];
        public Task<bool> IsMemberAsync(long chatId, long userId, CancellationToken ct)
        {
            MembershipChecks.Add((chatId, userId));
            return Task.FromResult(true);
        }
        public Task<NotificationReceipt> SendAsync(Notification notification, Participant recipient, CancellationToken ct)
        {
            Messages.Add((recipient.Id, notification.Text));
            return Task.FromResult(new NotificationReceipt(1));
        }
    }
}
