# Payment webhook inbox — C#/.NET portfolio extension

**Status: standalone educational sample.** New AI-assisted portfolio
reference implementation using only invented records. The repository owner
reports completing the local tests; independent build output and hosted CI
verification are not available.

## Purpose

Demonstrate how a simulated payment callback can be checked, deduplicated and
applied to order state. The inbox validates a signed timestamp plus exact body
bytes, rejects expired or tampered requests, checks order/reference/amount/
currency, detects conflicting events, and serializes deduplication plus a
monotonic transition within one process. A contradictory terminal outcome is
flagged for reconciliation instead of silently overwriting a previous result.

No provider API, network, payment, real data, API keys or deployment.

## Run on a machine with the .NET 8 SDK

```sh
cd payment-reliability-draft
dotnet --version
dotnet restore tests/PaymentInbox.Specs.csproj
dotnet run --project tests/PaymentInbox.Specs.csproj
```

Expected after successful execution: 12 PASS lines and "12 specifications
passed." The executable specification harness exits nonzero on assertion
failure and intentionally requires no third-party NuGet package. It is not an
xUnit test suite. Check the exact output before recording any result.

The proposed tests cover happy path, duplicate, conflicting event ID, invalid
signature, tampered body, timestamp bounds, malformed payload, order mismatch,
out-of-order state, contradictory terminal result, concurrent duplicates, and
repeat terminal state.

## Candidate upstream and attribution

This repository is a genuine fork of [dotnet/eShop](https://github.com/dotnet/eShop),
a public .NET e-commerce reference app. Its MIT license credits .NET Foundation
and Contributors ([license](https://github.com/dotnet/eShop/blob/main/LICENSE)).
Upstream HEAD observed 2026-12-26: f75cb1d7f56b6a65dbe0eb578a3e8317a542d6bd.
The sample itself does not contain copied upstream code. This is not an existing
eShop feature, official plugin, or proof of previous production work.

The sample is isolated from the upstream application. Any future integration
requires inspecting upstream contracts and separate integration testing.

## What production would require

The fixture implementation is deliberately **in-memory, single-process**. A
real service needs durable storage with a unique provider/event ID constraint,
atomic transactions including order state/outbox, duplicate handling across
workers and restarts, bounded event retention, and provider-specific signature
and key rotation rules. A reconciliation worker should compare terminal
conflicts and unresolved outcomes against an authenticated provider status API.
Never retry a charge simply because a callback or API response timed out.
This demo has no network endpoint and no real provider implementation.
