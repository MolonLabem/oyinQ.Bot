using System.Security.Cryptography;
using System.Text.Json;

namespace oyinQ.Bot.Features.Gatherings;

internal static class GatheringCreationIdentity
{
    public static string Hash(CreateGatheringCommand command, bool legacy = false)
    {
        // Conflict consent changes during a retry; it is not part of the requested gathering.
        // Legacy retries used a trimmed note and had no summary preference in the payload.
        var normalized = command with
        {
            OperationId = null, ConfirmScheduleConflict = false,
            StartsAt = command.StartsAt.ToUniversalTime(),
            GameSource = command.GameSource.ToLowerInvariant(),
            Description = legacy
                ? (string.IsNullOrWhiteSpace(command.Description) ? null : command.Description.Trim())
                : GatheringRules.ValidateDescription(command.Description),
            IncludeGameSummary = legacy ? null : command.IncludeGameSummary != false,
            SelectedExpansionIds = command.SelectedExpansionIds.Distinct().Order().ToArray(),
            AddExpansionToCollectionIds = command.AddExpansionToCollectionIds?.Distinct().Order().ToArray(),
            BringExpansionIds = command.BringExpansionIds?.Distinct().Order().ToArray(),
            PreferredVoterIds = command.PreferredVoterIds?.Order().ToArray()
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(normalized)));
    }
}
