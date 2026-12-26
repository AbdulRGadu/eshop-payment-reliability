using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PaymentReliability;

public enum PaymentState { Pending, Succeeded, Failed }
public enum Result
{
    Applied, Duplicate, StaleIgnored, ContradictoryTerminal,
    EventConflict, InvalidSignature, Expired, Malformed, UnknownOrder, OrderMismatch
}

public sealed record PaymentEvent(
    string EventId, string OrderId, string PaymentReference,
    long AmountMinor, string Currency, string Status);

public sealed record Order(
    string Id, string PaymentReference, long AmountMinor,
    string Currency, PaymentState State);

/// <summary>
/// Demonstration-only in-memory inbox. A single lock makes event deduplication
/// and state transition atomic within one process; it is not a durable system.
/// </summary>
public sealed class PaymentInbox
{
    private const int WindowSeconds = 300;
    private const int MaxPayloadBytes = 16384;
    private readonly object gate = new();
    private readonly byte[] secret;
    private readonly Dictionary<string, Order> orders;
    private readonly Dictionary<string, string> inbox = new(StringComparer.Ordinal);
    private readonly HashSet<string> reconciliation = new(StringComparer.Ordinal);
    private readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

    public PaymentInbox(byte[] secret, IEnumerable<Order> initialOrders)
    {
        ArgumentNullException.ThrowIfNull(secret);
        if (secret.Length < 32) throw new ArgumentException("Use at least 32 bytes.", nameof(secret));
        this.secret = secret.ToArray();
        orders = initialOrders.ToDictionary(o => o.Id, StringComparer.Ordinal);
    }

    public Result Receive(ReadOnlySpan<byte> payload, long timestamp, string signatureHex, DateTimeOffset now)
    {
        long nowSeconds = now.ToUnixTimeSeconds();
        if (timestamp < nowSeconds - WindowSeconds || timestamp > nowSeconds + WindowSeconds)
            return Result.Expired;
        if (payload.Length is 0 or > MaxPayloadBytes)
            return Result.Malformed;

        byte[] received;
        if (signatureHex is null || signatureHex.Length != 64) return Result.InvalidSignature;
        try { received = Convert.FromHexString(signatureHex); }
        catch (FormatException) { return Result.InvalidSignature; }

        byte[] expected = ComputeSignature(secret, timestamp, payload);
        if (!CryptographicOperations.FixedTimeEquals(expected, received)) return Result.InvalidSignature;

        PaymentEvent? e;
        try { e = JsonSerializer.Deserialize<PaymentEvent>(payload, json); }
        catch (JsonException) { return Result.Malformed; }

        if (e is null || !Valid(e.EventId) || !Valid(e.OrderId)
            || !Valid(e.PaymentReference) || e.AmountMinor <= 0
            || e.Currency is null || e.Currency.Length != 3
            || e.Currency.Any(c => c < 'A' || c > 'Z'))
            return Result.Malformed;

        PaymentState incoming;
        switch (e.Status)
        {
            case "pending": incoming = PaymentState.Pending; break;
            case "succeeded": incoming = PaymentState.Succeeded; break;
            case "failed": incoming = PaymentState.Failed; break;
            default: return Result.Malformed;
        }

        string fingerprint = Convert.ToHexString(SHA256.HashData(payload));
        lock (gate)
        {
            if (inbox.TryGetValue(e.EventId, out string? seen))
                return seen == fingerprint ? Result.Duplicate : Result.EventConflict;

            if (!orders.TryGetValue(e.OrderId, out Order? current)) return Result.UnknownOrder;
            if (current.PaymentReference != e.PaymentReference
                || current.AmountMinor != e.AmountMinor || current.Currency != e.Currency)
                return Result.OrderMismatch;

            // Persist the event and state together. This dictionary is bounded
            // only by fixture size in this demo. Production requires retention policy.
            inbox.Add(e.EventId, fingerprint);

            if (current.State == incoming) return Result.StaleIgnored;
            if (current.State != PaymentState.Pending)
            {
                if (incoming == PaymentState.Pending) return Result.StaleIgnored;
                // Never overwrite a terminal result with contradictory evidence.
                reconciliation.Add(e.OrderId);
                return Result.ContradictoryTerminal;
            }

            orders[e.OrderId] = current with { State = incoming };
            return Result.Applied;
        }
    }

    public Order GetOrder(string orderId)
    {
        lock (gate) return orders[orderId];
    }

    public bool RequiresReconciliation(string orderId)
    {
        lock (gate) return reconciliation.Contains(orderId);
    }

    public int AcceptedEventCount
    {
        get { lock (gate) return inbox.Count; }
    }

    private static bool Valid(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128;

    // This intentionally synthetic protocol signs the exact body bytes plus
    // Unix timestamp. Real provider formats and key rotation differ.
    public static byte[] ComputeSignature(ReadOnlySpan<byte> key, long timestamp, ReadOnlySpan<byte> payload)
    {
        byte[] prefix = Encoding.UTF8.GetBytes(timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
        byte[] bytes = new byte[prefix.Length + payload.Length];
        prefix.CopyTo(bytes, 0);
        payload.CopyTo(bytes.AsSpan(prefix.Length));
        return HMACSHA256.HashData(key, bytes);
    }
}
