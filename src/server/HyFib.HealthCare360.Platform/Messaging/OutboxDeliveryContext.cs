namespace HyFib.HealthCare360.Platform.Messaging;

/// <summary>
/// The outbox message whose handler is running on this flow (<see cref="OutboxDispatcher"/>), for a write that commits
/// outside the message's transaction and must not be made twice when the message is delivered again: an in-app alert
/// (<see cref="Notifications.UserNotification.SourceMessageId"/>, platform-integrity-4, review of 4 December 2026).
/// </summary>
internal static class OutboxDeliveryContext
{
    private static readonly AsyncLocal<Delivery?> Current = new();

    /// <summary>The handler of <paramref name="messageId"/> runs until the result is disposed.</summary>
    public static IDisposable Begin(Guid messageId)
    {
        var previous = Current.Value;
        Current.Value = new Delivery(messageId);
        return new Restore(previous);
    }

    /// <summary>
    /// The message being delivered, and the number of this write among its handler's (0, 1, …), the same on each run of a
    /// handler that writes the same things in the same order; null outside a delivery.
    /// </summary>
    public static (Guid MessageId, int Sequence)? Next() =>
        Current.Value is { } delivery ? (delivery.MessageId, Interlocked.Increment(ref delivery.Writes) - 1) : null;

    private sealed class Delivery(Guid messageId)
    {
        public int Writes;

        public Guid MessageId { get; } = messageId;
    }

    private sealed class Restore(Delivery? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}
