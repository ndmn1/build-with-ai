using System.Collections.Concurrent;
using Acme.Ticketing.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace Acme.Ticketing.Infrastructure.Payments;

/// <summary>
/// An in-memory sandbox provider for Development and tests (research R58; contracts/payment-provider.md "Sandbox test
/// tokens"). It keeps the same idempotency semantics as the HTTP contract: a repeated provider key returns the original
/// result and never a second charge or refund, and lookups by key find what was created. Tests can script the next
/// outcomes, make lookups unreachable and read every recorded call. The slow token (and a scripted
/// <see cref="SimulatedBehaviour.SucceedAfterTimeout"/>) really takes <see cref="SlowDelay"/> before the call fails, so "be
/// slow" (FR-316) is a delay and not an instant failure. Thread-safe singleton.
/// </summary>
public sealed class SimulatedPaymentGateway(IOptions<PaymentsOptions> options) : IPaymentGateway
{
    public const string SuccessToken = "tok_sandbox_success";
    public const string InsufficientFundsToken = "tok_sandbox_decline_insufficient_funds";
    public const string CardDeclinedToken = "tok_sandbox_decline_card_declined";
    public const string InvalidToken = "tok_sandbox_invalid";
    public const string SlowToken = "tok_sandbox_slow";
    public const string UnavailableToken = "tok_sandbox_unavailable";

    private readonly ConcurrentDictionary<string, SimulatedCall> _charges = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SimulatedCall> _refunds = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<SimulatedResponse> _scriptedCharges = new();
    private readonly ConcurrentQueue<SimulatedResponse> _scriptedRefunds = new();
    private int _chargeCalls;
    private int _refundCalls;

    /// <summary>How long a slow call takes before it fails. Defaults to the provider timeout plus one second (see <see cref="PaymentsOptions.SimulatedSlowDelayMilliseconds"/>).</summary>
    public TimeSpan SlowDelay { get; set; } = TimeSpan.FromMilliseconds(
        options?.Value is { } settings ? settings.SimulatedSlowDelayMilliseconds ?? ((settings.TimeoutSeconds + 1) * 1000) : 0);

    /// <summary>When set, lookups throw <see cref="PaymentProviderUnavailableException"/> (the provider is unreachable).</summary>
    public bool LookupsUnavailable { get; set; }

    /// <summary>Runs inside every charge call after the charge is recorded, for example to move a fake clock on.</summary>
    public Func<ChargeRequest, Task>? DuringCharge { get; set; }

    /// <summary>Every charge the sandbox created, in order (at most one per provider key).</summary>
    public IReadOnlyList<SimulatedCall> Charges => [.. _charges.Values.OrderBy(c => c.Sequence)];

    /// <summary>Every refund the sandbox created, in order (at most one per provider key).</summary>
    public IReadOnlyList<SimulatedCall> Refunds => [.. _refunds.Values.OrderBy(c => c.Sequence)];

    /// <summary>How many charge calls arrived, repeats included.</summary>
    public int ChargeCalls => Volatile.Read(ref _chargeCalls);

    /// <summary>How many refund calls arrived, repeats included.</summary>
    public int RefundCalls => Volatile.Read(ref _refundCalls);

    /// <summary>The next charge calls answer these, in order, whatever their token.</summary>
    public void ScriptCharges(params SimulatedResponse[] responses)
    {
        ArgumentNullException.ThrowIfNull(responses);
        foreach (var response in responses)
        {
            _scriptedCharges.Enqueue(response);
        }
    }

    /// <summary>The next refund calls answer these, in order; unscripted refunds succeed.</summary>
    public void ScriptRefunds(params SimulatedResponse[] responses)
    {
        ArgumentNullException.ThrowIfNull(responses);
        foreach (var response in responses)
        {
            _scriptedRefunds.Enqueue(response);
        }
    }

    /// <summary>Forgets every call and script.</summary>
    public void Reset()
    {
        _charges.Clear();
        _refunds.Clear();
        _scriptedCharges.Clear();
        _scriptedRefunds.Clear();
        _chargeCalls = 0;
        _refundCalls = 0;
        LookupsUnavailable = false;
        DuringCharge = null;
    }

    public async Task<GatewayResult> ChargeAsync(ChargeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Interlocked.Increment(ref _chargeCalls);
        if (_charges.TryGetValue(request.ProviderKey, out var existing))
        {
            return existing.Result;
        }

        var response = _scriptedCharges.TryDequeue(out var scripted) ? scripted : FromToken(request.Token);
        if (response.Behaviour == SimulatedBehaviour.Unavailable)
        {
            throw new PaymentProviderUnavailableException("The simulated provider is unavailable.");
        }

        if (response.Behaviour == SimulatedBehaviour.Reject)
        {
            return GatewayResult.Rejected(response.Reason ?? "invalid_token");
        }

        var result = response.Behaviour == SimulatedBehaviour.Decline
            ? GatewayResult.Declined(response.Reason ?? "The payment was declined.", NewReference("ch"))
            : GatewayResult.Succeeded(NewReference("ch"));
        var call = new SimulatedCall(request.ProviderKey, request.OrderId, request.AmountMinorUnits, request.Currency, result, NextSequence());
        var recorded = _charges.GetOrAdd(request.ProviderKey, call);

        if (DuringCharge is { } hook)
        {
            await hook(request);
        }

        if (response.Behaviour is SimulatedBehaviour.SucceedAfterTimeout or SimulatedBehaviour.UnavailableAfterRecording)
        {
            if (response.Behaviour == SimulatedBehaviour.SucceedAfterTimeout)
            {
                await Task.Delay(SlowDelay, cancellationToken);
            }

            throw new PaymentProviderUnavailableException("The simulated provider answered after the timeout.");
        }

        return recorded.Result;
    }

    public Task<GatewayResult> GetChargeAsync(string providerKey, CancellationToken cancellationToken) =>
        Lookup(_charges, providerKey);

    public async Task<GatewayResult> RefundAsync(RefundRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Interlocked.Increment(ref _refundCalls);
        if (_refunds.TryGetValue(request.ProviderKey, out var existing))
        {
            return existing.Result;
        }

        var response = _scriptedRefunds.TryDequeue(out var scripted) ? scripted : new SimulatedResponse(SimulatedBehaviour.Succeed);
        if (response.Behaviour == SimulatedBehaviour.Unavailable)
        {
            throw new PaymentProviderUnavailableException("The simulated provider is unavailable.");
        }

        var result = response.Behaviour is SimulatedBehaviour.Decline or SimulatedBehaviour.Reject
            ? GatewayResult.Declined(response.Reason ?? "The refund was declined.", NewReference("re"))
            : GatewayResult.Succeeded(NewReference("re"));
        var recorded = _refunds.GetOrAdd(
            request.ProviderKey,
            new SimulatedCall(request.ProviderKey, request.OrderId, request.AmountMinorUnits, request.Currency, result, NextSequence()));

        if (response.Behaviour is SimulatedBehaviour.SucceedAfterTimeout or SimulatedBehaviour.UnavailableAfterRecording)
        {
            if (response.Behaviour == SimulatedBehaviour.SucceedAfterTimeout)
            {
                await Task.Delay(SlowDelay, cancellationToken);
            }

            throw new PaymentProviderUnavailableException("The simulated provider answered after the timeout.");
        }

        return recorded.Result;
    }

    public Task<GatewayResult> GetRefundAsync(string providerKey, CancellationToken cancellationToken) =>
        Lookup(_refunds, providerKey);

    private Task<GatewayResult> Lookup(ConcurrentDictionary<string, SimulatedCall> calls, string providerKey)
    {
        if (LookupsUnavailable)
        {
            throw new PaymentProviderUnavailableException("The simulated provider is unavailable.");
        }

        return Task.FromResult(calls.TryGetValue(providerKey, out var call) ? call.Result : GatewayResult.NotFound);
    }

    private static SimulatedResponse FromToken(string token) => token switch
    {
        SuccessToken => new(SimulatedBehaviour.Succeed),
        InsufficientFundsToken => new(SimulatedBehaviour.Decline, "Insufficient funds."),
        CardDeclinedToken => new(SimulatedBehaviour.Decline, "The card was declined."),
        SlowToken => new(SimulatedBehaviour.SucceedAfterTimeout),
        UnavailableToken => new(SimulatedBehaviour.Unavailable),
        _ => new(SimulatedBehaviour.Reject, "invalid_token"),
    };

    private static string NewReference(string prefix) => $"{prefix}_sbx_{Guid.NewGuid():N}";

    private long _sequence;

    private long NextSequence() => Interlocked.Increment(ref _sequence);
}

/// <summary>How the sandbox answers one scripted call.</summary>
public enum SimulatedBehaviour
{
    Succeed,
    Decline,

    /// <summary>The token is refused (charges only); nothing is created.</summary>
    Reject,

    /// <summary>The charge or refund is created, but the answer comes after the timeout (outcome unknown; a lookup finds it).</summary>
    SucceedAfterTimeout,

    /// <summary>Nothing is created and the call fails (a lookup finds nothing).</summary>
    Unavailable,

    /// <summary>Like <see cref="SucceedAfterTimeout"/>: created, then the call fails.</summary>
    UnavailableAfterRecording,
}

public sealed record SimulatedResponse(SimulatedBehaviour Behaviour, string? Reason = null);

/// <summary>One charge or refund the sandbox created, with the amount it was asked for in minor units.</summary>
public sealed record SimulatedCall(string ProviderKey, Guid OrderId, long AmountMinorUnits, string Currency, GatewayResult Result, long Sequence);
