namespace oyinQ.Bot.Data.Entities;

public sealed class TelegramParticipationCallback
{
    public string CallbackId { get; set; } = "";
    public long? GatheringId { get; set; }
    public Guid? ProposalId { get; set; }
    public long ParticipantId { get; set; }
}
