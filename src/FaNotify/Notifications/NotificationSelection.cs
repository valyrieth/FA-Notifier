using FaNotify.Logging;
using Microsoft.Extensions.Logging;

namespace FaNotify.Notifications;

internal static class NotificationSelection
{
    public static List<NotificationItem> CollectNewItems(
        NotificationSnapshot snapshot,
        IReadOnlySet<string> enabledTypes,
        IReadOnlyDictionary<string, DateTimeOffset> seenItems,
        ILogger logger)
    {
        List<NotificationItem> newItems = [];
        foreach (var item in snapshot.Items)
        {
            if (!enabledTypes.Contains(item.Type))
            {
                logger.SkippingDisabledType(item.Type, item.Id);
                continue;
            }

            if (seenItems.ContainsKey(item.Id))
            {
                logger.SkippingDelivered(item.Type, item.Id, item.Title);
                continue;
            }

            newItems.Add(item);
        }

        foreach (var type in snapshot.CountFallbacks)
        {
            var count = snapshot.Counts.GetValueOrDefault(type);
            var fallbackId = $"count:{type}:{count}";
            if (!enabledTypes.Contains(type))
            {
                logger.SkippingDisabledFallback(type);
                continue;
            }

            if (seenItems.ContainsKey(fallbackId))
            {
                logger.SkippingDeliveredFallback(type, count);
                continue;
            }

            logger.CreatingFallback(type, count);
            newItems.Add(new NotificationItem(
                fallbackId,
                type,
                $"{char.ToUpperInvariant(type[0]) + type[1..]} notification count changed",
                $"There are {count} unread notifications. FA's item details were not recognized on this page.",
                snapshot.CategoryUrls.GetValueOrDefault(type, new Uri("https://www.furaffinity.net/")).ToString(),
                null,
                null,
                null));
        }

        return newItems;
    }
}
