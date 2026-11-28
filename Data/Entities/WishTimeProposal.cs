namespace oyinQ.Bot.Data.Entities;

public sealed class WishTimeProposal : IGroupPublication
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string CommunityKey { get; set; } = "";
    public long HostId { get; set; }
    public long BggId { get; set; }
    public string SnapshotJson { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset[] Slots { get; set; } = [];
    // Existing proposals derive the minimum from their saved game.
    public int? MinimumPlayers { get; set; }
    public string? Comment { get; set; }
    public bool AutoEnrollVoters { get; set; }
    public bool Cancelled { get; set; }
    public Guid? GatheringId { get; set; }
    public List<WishTimeVote> Votes { get; } = [];
    public long? TelegramChatId { get; set; }
    public int? TelegramMessageId { get; set; }
    public string? TelegramInlineMessageId { get; set; }
    public GatheringPublicationStatus PublicationStatus { get; set; } = GatheringPublicationStatus.NotRequired;
    public long PublicationRevision { get; set; }
    public Guid? PublicationAttemptId { get; set; }
    public DateTimeOffset? PublicationLeaseExpiresAt { get; set; }
    public DateTimeOffset? NextSlotExpiryAt { get; set; }
}

public sealed class WishTimeVote
{
    public Guid ProposalId { get; set; }
    public long ParticipantId { get; set; }
    public Participant Participant { get; set; } = null!;
    public DateTimeOffset? VotedAt { get; set; }
    public int Slot { get; set; }
}

public sealed class WishTimeCallback
{
    public string CallbackId { get; set; } = "";
    public Guid ProposalId { get; set; }
    public long ParticipantId { get; set; }
}
