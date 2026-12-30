using FaNotify.Discord;
using FaNotify.Logging;
using FaNotify.Notifications;
using Microsoft.Extensions.Logging;

namespace FaNotify.State;

internal sealed class NotificationDelivery(string statePath, NotificationState state, ILogger logger)
{
    private bool pendingSave;

    public async Task SendAsync(
        HttpClient client, string webhookUrl, string prefix,
        IReadOnlyList<NotificationItem> items, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SavePending();

        try
        {
            await DiscordWebhook.SendAsync(client, logger, webhookUrl, prefix, items, RecordDelivered, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new NotificationDeliveryException("Discord did not confirm delivery.", exception);
        }
    }

    private void RecordDelivered(IReadOnlyList<NotificationItem> delivered)
    {
        foreach (var item in delivered)
        {
            state.SeenItems[item.Id] = DateTimeOffset.UtcNow;
        }

        state.TrimSeenItems();
        pendingSave = true;
        SavePending();
    }

    private void SavePending()
    {
        if (!pendingSave)
        {
            return;
        }

        try
        {
            StateFile.Save(statePath, state);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new NotificationDeliveryException("Discord accepted notifications, but saving delivery history failed.", exception);
        }

        pendingSave = false;
        logger.StateSaved(state.SeenItems.Count);
    }
}

internal sealed class NotificationDeliveryException(string message, Exception innerException)
    : Exception($"{message} {innerException.Message}", innerException);
