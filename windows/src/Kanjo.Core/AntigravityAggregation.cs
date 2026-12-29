namespace Kanjo.Core;

public sealed record AntigravityAccountAggregation(
    string Plan,
    string PlanLabel,
    double? MonthlyPriceUsd,
    int AccountsPriced);

/// <summary>多账号 Antigravity 套餐合计（镜像 cli/kanjo/subscriptions.py）。</summary>
public static class AntigravityAggregation
{
    public static string NormalizedPlanKey(string? key)
    {
        var trimmed = key?.Trim() ?? "";
        return trimmed.Equals("none", StringComparison.OrdinalIgnoreCase) ? "" : trimmed;
    }

    public static AntigravityAccountAggregation? Aggregate(IReadOnlyList<AntigravityAccount> accounts)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var maxPrice = new Dictionary<string, double>(StringComparer.Ordinal);
        var distinctKeys = new HashSet<string>(StringComparer.Ordinal);
        double? totalPrice = 0;
        var pricedCount = 0;

        foreach (var acc in accounts)
        {
            if (acc.Plan is not { } plan) continue;
            var key = NormalizedPlanKey(plan.Plan);
            if (key.Length == 0) continue;
            pricedCount++;
            distinctKeys.Add(plan.Plan);
            var label = plan.PlanLabel;
            var price = plan.MonthlyPriceUsd ?? 0.0;
            // 有一个价格未知，合计就未知（null 加任何数仍是 null）：只加一部分会让倍数偏高。
            totalPrice += plan.MonthlyPriceUsd;
            counts[label] = counts.GetValueOrDefault(label) + 1;
            maxPrice[label] = Math.Max(maxPrice.GetValueOrDefault(label), price);
        }

        if (pricedCount == 0) return null;

        var orderedLabels = counts.Keys.OrderByDescending(a => maxPrice.GetValueOrDefault(a))
            .ThenBy(a => a, StringComparer.Ordinal)
            .ToList();
        var parts = orderedLabels.Select(label =>
        {
            var count = counts[label];
            return count > 1 ? $"{label} ×{count}" : label;
        });

        return new AntigravityAccountAggregation(
            distinctKeys.Count == 1 ? distinctKeys.First() : "multi",
            string.Join(" + ", parts),
            totalPrice is { } total ? Math.Round(total, 4) : null,
            pricedCount);
    }

    public static IReadOnlyList<AntigravityAccount> ApplyPending(
        IReadOnlyList<AntigravityAccount> accounts,
        IReadOnlyDictionary<string, string> pending,
        IReadOnlyList<KnownPlan> knownPlans)
    {
        if (pending.Count == 0) return accounts;
        return accounts.Select(acc =>
        {
            if (!TryPending(pending, acc.Email, out var raw)) return acc;
            var key = NormalizedPlanKey(raw);
            if (key.Length == 0) return acc with { Plan = null };
            if (acc.Plan is { } current && current.Plan == key) return acc;
            if (knownPlans.FirstOrDefault(p => p.Key == key) is { } known)
            {
                return acc with
                {
                    Plan = new AntigravityAccountPlan(known.Key, known.Label, known.MonthlyPriceUsd),
                };
            }
            return acc with { Plan = new AntigravityAccountPlan(key, key, null) };
        }).ToList();
    }

    /// <summary>
    /// 新报告到达后仍需保留的 pending：报告已显示所选套餐的账号去掉；
    /// 仅靠配置存在的账号在设为 <c>none</c>（清空）后会从新报告里消失，此时若不在 <paramref name="busy"/> 中也一并去掉；
    /// <paramref name="busy"/> 里的账号（还有写入排队或正在写）一律保留，免得旧报告把较新的选择冲掉。
    /// pending / busy 可能是小写 key（CLI 规范），账号邮箱大小写不一，按小写比对。
    /// </summary>
    public static Dictionary<string, string> RemainingPending(
        IReadOnlyDictionary<string, string> pending,
        IReadOnlyList<AntigravityAccount> accounts,
        IReadOnlySet<string>? busy = null)
    {
        var remaining = new Dictionary<string, string>(pending, StringComparer.Ordinal);
        if (pending.Count == 0) return remaining;
        var byEmail = new Dictionary<string, AntigravityAccount>(StringComparer.Ordinal);
        foreach (var acc in accounts) byEmail.TryAdd(acc.Email.ToLowerInvariant(), acc);
        var busyLower = new HashSet<string>(StringComparer.Ordinal);
        foreach (var email in busy ?? new HashSet<string>()) busyLower.Add(email.ToLowerInvariant());

        foreach (var (email, wanted) in pending)
        {
            var normEmail = email.ToLowerInvariant();
            if (busyLower.Contains(normEmail)) continue;
            var wantedKey = NormalizedPlanKey(wanted);
            var done = byEmail.TryGetValue(normEmail, out var acc)
                ? NormalizedPlanKey(acc.Plan?.Plan) == wantedKey
                : wantedKey.Length == 0;
            if (done) remaining.Remove(email);
        }
        return remaining;
    }

    /// <summary>
    /// 整行移除中途失败：还没写成功的账号撤回「无套餐」，重新显示报告里的套餐，也能再次移除。
    /// 已经写成功的（<paramref name="written"/>）和之后又选了别的套餐的保留。
    /// </summary>
    public static Dictionary<string, string> UndoingUnwrittenClears(
        IReadOnlyDictionary<string, string> pending, IReadOnlyList<string> emails, IReadOnlySet<string> written)
    {
        var remaining = new Dictionary<string, string>(pending, StringComparer.Ordinal);
        foreach (var email in emails)
        {
            if (!written.Contains(email) && NormalizedPlanKey(remaining.GetValueOrDefault(email)).Length == 0)
            {
                remaining.Remove(email);
            }
        }
        return remaining;
    }

    private static bool TryPending(IReadOnlyDictionary<string, string> pending, string email, out string value)
    {
        if (pending.TryGetValue(email, out value!)) return true;
        var lower = email.ToLowerInvariant();
        if (!lower.Equals(email, StringComparison.Ordinal) && pending.TryGetValue(lower, out value!))
        {
            return true;
        }
        value = "";
        return false;
    }
}