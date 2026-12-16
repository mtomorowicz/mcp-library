namespace Library.Core.Eval;

public sealed record GateResult(bool Passed, IReadOnlyList<string> Checks);

/// <summary>The only two numbers that decide pass or fail: what the agent sees in its top 3, and how long it waited.</summary>
public static class EvalGate
{
    public const double MinHitAt3 = 0.85;
    public const double MaxP95Ms = 400;

    public static GateResult Check(ModeSummary production)
    {
        ArgumentNullException.ThrowIfNull(production);
        var hit = production.HitAt3Rate >= MinHitAt3;
        var fast = production.P95Ms <= MaxP95Ms;
        return new GateResult(hit && fast,
        [
            $"{production.Mode} hit@3 {production.HitAt3}/{production.Queries} = {production.HitAt3Rate:P0} ({(hit ? "≥" : "<")} {MinHitAt3:P0})",
            $"{production.Mode} p95 {production.P95Ms:F0} ms ({(fast ? "≤" : ">")} {MaxP95Ms:F0} ms)",
        ]);
    }
}
