using System.Buffers.Binary;
using System.Buffers.Text;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace oyinQ.Bot.Integrations.Telegram;

public sealed class TelegramPublicationMessage
{
    private TelegramPublicationMessage(long chatId, int messageId, string? inlineId, string callbackId)
        => (ChatId, MessageId, InlineId, CallbackId) = (chatId, messageId, inlineId, callbackId);

    public string CallbackId { get; }
    public long ChatId { get; }
    public int MessageId { get; }
    public string? InlineId { get; }

    internal static TelegramPublicationMessage? Match(CallbackQuery callback, long chatId, int messageId, long botId)
    {
        if (string.IsNullOrWhiteSpace(callback.Id) || callback.Id.Length > 128) return null;
        if (callback.Message is { } message)
            return callback.InlineMessageId is null && message.Chat.Type is (ChatType.Group or ChatType.Supergroup)
                && message.Chat.Id == chatId && message.Id == messageId
                ? new(chatId, messageId, null, callback.Id) : null;

        // TDLib serializes InputBotInlineMessageID (20 bytes) or InputBotInlineMessageID64
        // (24 bytes). Compare the message box and message number against our send receipt.
        // Callback data alone cannot identify the message on which the user clicked.
        var inlineId = callback.InlineMessageId;
        Span<byte> bytes = stackalloc byte[24];
        if (inlineId?.Length is not (27 or 32) || !Base64Url.TryDecodeFromChars(inlineId, bytes, out var length)
            || length is not (20 or 24) || Base64Url.EncodeToString(bytes[..length]) != inlineId)
            return null;
        long owner = length == 20 ? BinaryPrimitives.ReadInt32LittleEndian(bytes[8..])
            : BinaryPrimitives.ReadInt64LittleEndian(bytes[4..]);
        var number = BinaryPrimitives.ReadInt32LittleEndian(bytes[(length == 20 ? 4 : 12)..]);
        const long channelOffset = 1_000_000_000_000;
        // Basic groups share the bot's message box. Each supergroup has its own.
        var matchesOwner = chatId switch
        {
            > -channelOffset and < 0 => owner == botId,
            >= -1_997_852_516_352 and < -channelOffset => owner == chatId + channelOffset,
            _ => false
        };
        return matchesOwner && number == messageId && messageId > 0 ? new(chatId, messageId, inlineId, callback.Id) : null;
    }
}
