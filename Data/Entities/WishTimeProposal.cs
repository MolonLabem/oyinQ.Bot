namespace oyinQ.Bot.Data.Entities;

public sealed class WishTimeProposal
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string CommunityKey { get; set; } = "";
    public long HostId { get; set; }
    public long BggId { get; set; }
    public string SnapshotJson { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset[] Slots { get; set; } = [];
    public bool Cancelled { get; set; }
    public Guid? GatheringId { get; set; }
    public List<WishTimeVote> Votes { get; } = [];
}

public sealed class WishTimeVote
{
    public Guid ProposalId { get; set; }
    public long ParticipantId { get; set; }
    public int Slot { get; set; }
}
