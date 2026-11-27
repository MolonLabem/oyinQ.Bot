namespace oyinQ.Bot.Data.Entities;

public sealed class ClubImportItem
{
    public long ClubId { get; set; }
    public long ParticipantId { get; set; }
    public long GameBggId { get; set; }
    public long ItemBggId { get; set; }
    public Club Club { get; set; } = null!;
    public Participant Participant { get; set; } = null!;
}
