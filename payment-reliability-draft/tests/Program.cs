using System.Text.Json;
using PaymentReliability;

var secret = Enumerable.Repeat((byte)0x42, 32).ToArray(); // synthetic test data
var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
long timestamp = now.ToUnixTimeSeconds();
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
int passed = 0;
Run("valid signed callback applies state", () =>
{
    var inbox = Fresh();
    Equal(Result.Applied, Send(inbox, Event("e1")));
    Equal(PaymentState.Succeeded, inbox.GetOrder("order-1").State);
    Equal(1, inbox.AcceptedEventCount);
});
Run("identical replay is deduplicated", () =>
{
    var inbox = Fresh();
    Equal(Result.Applied, Send(inbox, Event("e1")));
    Equal(Result.Duplicate, Send(inbox, Event("e1")));
    Equal(1, inbox.AcceptedEventCount);
});
Run("same event ID with different body conflicts", () =>
{
    var inbox = Fresh();
    Equal(Result.Applied, Send(inbox, Event("e1")));
    Equal(Result.EventConflict, Send(inbox, Event("e1", "failed")));
    Equal(PaymentState.Succeeded, inbox.GetOrder("order-1").State);
});
Run("invalid signature doesn't mutate state", () =>
{
    var inbox = Fresh();
    byte[] body = Bytes(Event("e1"));
    Equal(Result.InvalidSignature, inbox.Receive(body, timestamp, new string('0', 64), now));
    Equal(PaymentState.Pending, inbox.GetOrder("order-1").State);
    Equal(0, inbox.AcceptedEventCount);
});
Run("tampered body rejected", () =>
{
    var inbox = Fresh();
    string signature = Sign(Bytes(Event("e1")), timestamp);
    Equal(Result.InvalidSignature, inbox.Receive(Bytes(Event("e1", "failed")), timestamp, signature, now));
});
Run("expired and future signatures rejected", () =>
{
    var inbox = Fresh();
    byte[] body = Bytes(Event("e1"));
    Equal(Result.Expired, inbox.Receive(body, timestamp - 301, Sign(body, timestamp - 301), now));
    Equal(Result.Expired, inbox.Receive(body, timestamp + 301, Sign(body, timestamp + 301), now));
});
Run("matching signature on malformed JSON rejected", () =>
{
    var inbox = Fresh();
    byte[] body = System.Text.Encoding.UTF8.GetBytes("{broken");
    Equal(Result.Malformed, inbox.Receive(body, timestamp, Sign(body, timestamp), now));
});
Run("unknown order and amount mismatch rejected", () =>
{
    var inbox = Fresh();
    Equal(Result.UnknownOrder, Send(inbox, Event("e1") with { OrderId = "order-unknown" }));
    Equal(Result.OrderMismatch, Send(inbox, Event("e2") with { AmountMinor = 999 }));
    Equal(Result.OrderMismatch, Send(inbox, Event("e3") with { PaymentReference = "other" }));
    Equal(Result.OrderMismatch, Send(inbox, Event("e4") with { Currency = "EUR" }));
    Equal(0, inbox.AcceptedEventCount);
});
Run("out-of-order pending callback cannot regress success", () =>
{
    var inbox = Fresh();
    Equal(Result.Applied, Send(inbox, Event("e1")));
    Equal(Result.StaleIgnored, Send(inbox, Event("e2", "pending")));
    Equal(PaymentState.Succeeded, inbox.GetOrder("order-1").State);
});
Run("contradictory terminal statuses flag reconciliation", () =>
{
    var inbox = Fresh();
    Equal(Result.Applied, Send(inbox, Event("e1", "failed")));
    Equal(Result.ContradictoryTerminal, Send(inbox, Event("e2")));
    Equal(PaymentState.Failed, inbox.GetOrder("order-1").State);
    Equal(true, inbox.RequiresReconciliation("order-1"));
});
Run("concurrent duplicate processing applies exactly once", () =>
{
    var inbox = Fresh();
    var results = new Result[32];
    Parallel.For(0, results.Length, i => results[i] = Send(inbox, Event("e1")));
    Equal(1, results.Count(x => x == Result.Applied));
    Equal(31, results.Count(x => x == Result.Duplicate));
    Equal(1, inbox.AcceptedEventCount);
});
Run("repeat terminal status with a distinct event ID is ignored", () =>
{
    var inbox = Fresh();
    Equal(Result.Applied, Send(inbox, Event("e1")));
    Equal(Result.StaleIgnored, Send(inbox, Event("e2")));
    Equal(false, inbox.RequiresReconciliation("order-1"));
    Equal(2, inbox.AcceptedEventCount);
});
Console.WriteLine($"{passed} specifications passed.");

PaymentInbox Fresh() => new(secret, new[] { new Order("order-1", "payment-1", 12500, "NGN", PaymentState.Pending) });
PaymentEvent Event(string id, string status = "succeeded") => new(id, "order-1", "payment-1", 12500, "NGN", status);
byte[] Bytes(PaymentEvent e) => JsonSerializer.SerializeToUtf8Bytes(e, json);
string Sign(byte[] body, long ts) => Convert.ToHexString(PaymentInbox.ComputeSignature(secret, ts, body));
Result Send(PaymentInbox inbox, PaymentEvent e)
{
    byte[] body = Bytes(e);
    return inbox.Receive(body, timestamp, Sign(body, timestamp), now);
}
void Run(string name, Action test)
{
    test();
    passed++;
    Console.WriteLine($"PASS {name}");
}
static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"Expected {expected}; got {actual}");
}
