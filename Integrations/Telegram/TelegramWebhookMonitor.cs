using System.Globalization;
using Microsoft.Extensions.Options;
using oyinQ.Bot.Common.Options;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace oyinQ.Bot.Integrations.Telegram;

internal sealed class TelegramWebhookMonitor(
    ITelegramBotClient botClient,
    IOptions<BotOptions> botOptions,
    IOptions<TelegramWebhookAlertOptions> alertOptions,
    IOptions<AdministrationOptions> administrationOptions,
    TimeProvider timeProvider,
    ILogger<TelegramWebhookMonitor> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RecentErrorWindow = TimeSpan.FromMinutes(3);

    private readonly string _webhookUrl = TelegramWebhookSetupService.GetWebhookUrl(botOptions.Value);
    private readonly long? _operatorChatId = ResolveOperatorChatId(alertOptions.Value, administrationOptions.Value);
    private Signal _previousSignals;
    private Signal _incident;
    private int _healthyChecks;
    private int? _previousPendingUpdates;
    private DateTime? _lastDeliveryError;
    private PendingAlert? _pendingAlert;
    private DateTimeOffset _nextAlertAttempt;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_operatorChatId is null)
            logger.LogWarning("Telegram webhook alerts require a positive numeric private chat ID or one configured Super Admin. Monitoring will use service logs.");

        using var timer = new PeriodicTimer(Interval, timeProvider);
        await CheckAsync(stoppingToken);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await CheckAsync(stoppingToken);
    }

    internal async Task CheckAsync(CancellationToken cancellationToken)
    {
        var info = await ReadWebhookAsync(cancellationToken);
        var signals = Observe(info);
        if (signals == Signal.None)
            _healthyChecks = Math.Min(_healthyChecks + 1, 2);
        else
            _healthyChecks = 0;

        var sustainedSignals = signals & _previousSignals;
        _previousSignals = signals;
        var newSignals = _incident == Signal.None ? sustainedSignals : sustainedSignals & EscalationSignals & ~_incident;
        if (newSignals != Signal.None)
        {
            var opening = _incident == Signal.None;
            _incident |= newSignals;
            logger.LogWarning("Telegram webhook incident {Transition}. New signals: {Signals}. Pending updates: {PendingUpdates}.",
                opening ? "opened" : "escalated", newSignals, info?.PendingUpdateCount);
            var reportedSignals = _pendingAlert?.Signals is { } pendingSignals ? newSignals | pendingSignals : newSignals;
            _pendingAlert = new($"OiynQ · {Describe(reportedSignals)}", reportedSignals);
        }
        else if (_incident != Signal.None && _healthyChecks == 2)
        {
            var previousIncident = _incident;
            _incident = Signal.None;
            logger.LogInformation("Telegram webhook incident recovered. Previous signals: {Signals}.", previousIncident);
            _pendingAlert = new($"OiynQ · Проверки Telegram webhook снова проходят. Предыдущий сигнал — {Describe(previousIncident)} Проверьте ответ на /menu или /oiynq.");
        }

        await SendPendingAlertAsync(cancellationToken);
    }

    private async Task<WebhookInfo?> ReadWebhookAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ApiTimeout);
        try
        {
            return await botClient.GetWebhookInfo(timeout.Token);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private Signal Observe(WebhookInfo? info)
    {
        if (info is null)
        {
            _previousPendingUpdates = null;
            return Signal.CheckFailed;
        }

        var signals = string.IsNullOrEmpty(info.Url) ? Signal.MissingRegistration
            : !string.Equals(info.Url, _webhookUrl, StringComparison.Ordinal) ? Signal.WrongRegistration
            : Signal.None;
        if (info.AllowedUpdates is { Length: > 0 } allowedUpdates && !allowedUpdates.Contains(UpdateType.Message))
            signals |= Signal.MessagesExcluded;

        // A queue that is draining indicates progress, even when it has yet to reach zero.
        if (info.PendingUpdateCount > 0 &&
            (_previousPendingUpdates is null || info.PendingUpdateCount >= _previousPendingUpdates))
            signals |= Signal.Backlog;
        _previousPendingUpdates = info.PendingUpdateCount;

        if (info.LastErrorDate is { } lastError &&
            (_lastDeliveryError is null || lastError > _lastDeliveryError))
        {
            _lastDeliveryError = lastError;
            var age = timeProvider.GetUtcNow() - lastError;
            if (age >= TimeSpan.Zero && age <= RecentErrorWindow)
                signals |= Signal.DeliveryError;
        }

        return signals;
    }

    private async Task SendPendingAlertAsync(CancellationToken cancellationToken)
    {
        var alert = _pendingAlert;
        if (alert is null || timeProvider.GetUtcNow() < _nextAlertAttempt)
            return;
        _pendingAlert = null;
        if (_operatorChatId is not { } chatId)
            return;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ApiTimeout);
        try
        {
            await botClient.SendMessage(chatId, alert.Message, cancellationToken: timeout.Token);
        }
        catch (ApiRequestException exception) when (!cancellationToken.IsCancellationRequested && exception.ErrorCode == 429)
        {
            _nextAlertAttempt = timeProvider.GetUtcNow().AddSeconds(Math.Max(1, exception.Parameters?.RetryAfter ?? 60));
            if (!alert.Retrying)
                _pendingAlert = alert with { Retrying = true };
            logger.LogWarning("Telegram rate-limited a webhook operator message. Deferred retry: {RetryScheduled}.", _pendingAlert is not null);
        }
        catch (ApiRequestException exception) when (!cancellationToken.IsCancellationRequested && exception.ErrorCode is >= 400 and < 500)
        {
            logger.LogWarning("Telegram rejected a webhook operator message. Bot API error code: {ErrorCode}.", exception.ErrorCode);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A request that timed out could have reached Telegram. Avoid repeating it.
            logger.LogWarning("Telegram webhook operator message could not be confirmed. Error type: {ErrorType}.",
                exception.GetType().Name);
        }
    }

    private static long? ResolveOperatorChatId(TelegramWebhookAlertOptions alerts, AdministrationOptions administration)
    {
        if (!string.IsNullOrWhiteSpace(alerts.ChatId))
            return long.TryParse(alerts.ChatId.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var chatId) && chatId > 0
                ? chatId
                : null;

        var owners = administration.SuperAdminTelegramUserIds;
        return owners.Count == 1 && owners.Single() is > 0 and var owner ? owner : null;
    }

    private static string Describe(Signal signals)
    {
        var reasons = new List<string>();
        if (signals.HasFlag(Signal.CheckFailed))
            reasons.Add("Не удалось проверить состояние Telegram webhook через getWebhookInfo.");
        if (signals.HasFlag(Signal.MissingRegistration))
            reasons.Add("Telegram webhook не зарегистрирован.");
        if (signals.HasFlag(Signal.WrongRegistration))
            reasons.Add("Telegram webhook зарегистрирован на другой адрес.");
        if (signals.HasFlag(Signal.MessagesExcluded))
            reasons.Add("Фильтр Telegram webhook исключает обновления message, поэтому команды не поступают.");
        return reasons.Count == 0
            ? "Telegram сообщает о проблемах с доставкой обновлений webhook."
            : string.Join(' ', reasons);
    }

    private const Signal EscalationSignals =
        Signal.CheckFailed | Signal.MissingRegistration | Signal.WrongRegistration | Signal.MessagesExcluded;

    [Flags]
    private enum Signal
    {
        None = 0,
        CheckFailed = 1,
        MissingRegistration = 2,
        WrongRegistration = 4,
        Backlog = 8,
        DeliveryError = 16,
        MessagesExcluded = 32
    }

    private sealed record PendingAlert(string Message, Signal Signals = Signal.None, bool Retrying = false);
}
