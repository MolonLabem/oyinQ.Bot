using Microsoft.EntityFrameworkCore;
using Npgsql;
using oyinQ.Bot.Data;
using oyinQ.Bot.Data.Entities;
using oyinQ.Bot.Features.Communities;
using oyinQ.Bot.Features.Gatherings;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace oyinQ.Bot.Integrations.Telegram;

public sealed class GatheringTelegramSignup(AppDbContext db, ITelegramBotClient bot, CommunityContextResolver communities,
    ParticipantIdentityService identities, GatheringService gatherings, GatheringPublicationService publications,
    TimeProvider clock, ILogger<GatheringTelegramSignup> logger)
{
    private const string Prefix = "gjoin:";
    internal static string Payload(Guid id) => $"{Prefix}{id:N}";

    internal static bool TryParse(string? data, out Guid id)
    {
        id = default;
        return data?.Length == Prefix.Length + 32 && data.StartsWith(Prefix, StringComparison.Ordinal)
            && Guid.TryParseExact(data.AsSpan(Prefix.Length), "N", out id);
    }

    internal async Task HandleAsync(CallbackQuery callback, Guid id, string? displayName, CancellationToken ct)
    {
        var answer = "Это объявление недоступно.";
        var alert = true;
        GameGathering? edited = null;
        try
        {
            var receipt = await db.GameGatherings.AsNoTracking().Where(g => g.PublicId == id)
                .Select(g => new { g.CommunityKey, g.TelegramChatId, g.TelegramMessageId }).SingleOrDefaultAsync(ct);
            if (receipt is { TelegramChatId: long chatId, TelegramMessageId: int number }
                && TelegramPublicationMessage.Match(callback, chatId, number, bot.BotId) is { } origin)
            {
                var community = await communities.ResolveAuthorizedAsync(receipt.CommunityKey, callback.From.Id, ct);
                if (community?.TelegramChatId != chatId) throw new UnauthorizedAccessException("Запись доступна участникам сообщества.");
                var actor = await identities.GetOrCreateAsync(callback.From.Id, callback.From.Username, displayName, null, ct);
                var result = await JoinAsync(id, community.Key, callback.From.Id, origin, ct);
                var gathering = result.Gathering;
                answer = gathering.OrganizerParticipantId == actor.Id ? "Вы организатор этого сбора."
                    : gathering.Participants.FirstOrDefault(p => p.ParticipantId == actor.Id)?.Status switch
                    {
                        GatheringParticipationStatus.Confirmed => "Вы записаны на игру.",
                        GatheringParticipationStatus.Waitlisted => "Вы в очереди. Бот сообщит, когда освободится место.",
                        _ => "Вы сняли запись. Чтобы записаться снова, нажмите кнопку ещё раз."
                    };
                alert = false;
                edited = gathering;
            }
        }
        catch (GatheringScheduleConflictException) { answer = "На это время у вас уже есть игра. Чтобы подтвердить запись, нажмите «Открыть сбор»."; }
        catch (ProfileDeletedException) { answer = "Ваш профиль удалён. Восстановить доступ можно в OiynQ."; }
        catch (UnauthorizedAccessException e) { answer = e.Message; }
        catch (CampAttendanceDateRequiredException e) { answer = e.Message; }
        catch (KeyNotFoundException) { answer = "Сбор недоступен."; }
        catch (InvalidOperationException e) when (e.Message == GatheringService.SignupClosed) { answer = e.Message; }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Could not confirm Telegram signup for gathering {Id} ({ErrorType}).", id, e.GetType().Name);
            answer = "Не удалось подтвердить запись. Откройте сбор, чтобы проверить состав.";
        }
        try { await bot.AnswerCallbackQuery(callback.Id, answer, showAlert: alert, cancellationToken: ct); }
        finally
        {
            if (edited is not null) publications.NotifyPending(edited);
        }
    }

    private async Task<GatheringMutationResult> JoinAsync(Guid id, string key, long user, TelegramPublicationMessage origin, CancellationToken ct)
    {
        Task<GatheringMutationResult> Attempt() => gatherings.JoinAsync(id, key, user, clock.GetUtcNow(), ct, origin: origin);
        try { return await Attempt(); }
        catch (Exception e) when (e.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure })
        {
            // A competing signup committed first. PostgreSQL rolled our transaction back, including its callback receipt.
            db.ChangeTracker.Clear();
            return await Attempt();
        }
    }
}
