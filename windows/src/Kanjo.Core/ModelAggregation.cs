namespace Kanjo.Core;

/// <summary>
/// 模型聚合工具：纯函数，负责聚合报告或项目中的模型用量。
/// - All 范围：直接从各项目的 by_model 汇总（精确值）；
/// - 非 All 范围：优先使用按日模型数据，旧报告回退到会话。
/// </summary>
public static class ModelAggregation
{
    /// <summary>
    /// 单个项目在当前范围内的模型。All 范围直接用项目 by_model（精确值）；
    /// 其余范围与全局「按模型」视图使用相同的聚合逻辑。
    /// </summary>
    public static IReadOnlyList<ModelCost> Aggregate(FilteredProject fp, RangeSpec spec)
    {
        if (spec.IsAll) return fp.Project.ByModel;
        var empty = new FilteredBucket(0, 0, 0, RoList<Session>.Empty, null, null);
        var single = new FilteredReport(spec, new RoList<FilteredProject>(new[] { fp }), empty, empty,
            fp.Cost, fp.Tokens, fp.Sessions, fp.FirstActive, fp.LastActive, fp.Credits);
        return Aggregate(single);
    }

    public static IReadOnlyList<ModelCost> Aggregate(FilteredReport report)
    {
        var map = new Dictionary<string, ModelCost>(StringComparer.Ordinal);

        void Merge(ModelCost model)
        {
            map[model.Id] = map.TryGetValue(model.Id, out var existing)
                ? existing with
                {
                    Cost = existing.Cost + model.Cost,
                    Credits = existing.Credits + model.Credits,
                    Tokens = existing.Tokens + model.Tokens,
                    Estimated = existing.Estimated || model.Estimated,
                }
                : model;
        }

        void MergeDays(RoList<ModelDayCost> rows)
        {
            foreach (var row in rows.Where(report.Spec.Includes))
                Merge(row.Usage);
        }

        if (report.Spec.IsAll)
        {
            foreach (var fp in report.Projects)
                foreach (var model in fp.Project.ByModel)
                    Merge(model);
        }

        // Keep session-based allocation for reports that predate daily model rows.
        {
            void ProcessGroup(IReadOnlyList<Session> sessions, double targetCost, long targetTokens, double targetCredits)
            {
                if (sessions.Count == 0) return;
                if (!(targetCost > 0) && targetTokens <= 0 && !(targetCredits > 0)) return;

                var rawCosts = new List<double>(sessions.Count);
                var rawTokens = new List<double>(sessions.Count);
                var rawCredits = new List<double>(sessions.Count);
                foreach (var s in sessions)
                {
                    var (c, t, cr) = report.Spec.InRangeUsage(s);
                    rawCosts.Add(c);
                    rawTokens.Add(t);
                    rawCredits.Add(cr);
                }

                var sumRawCosts = rawCosts.Sum();
                List<double> sessionCosts;
                if (sumRawCosts > 0)
                {
                    sessionCosts = rawCosts.Select(c => targetCost * (c / sumRawCosts)).ToList();
                }
                else
                {
                    var eq = targetCost / sessions.Count;
                    sessionCosts = Enumerable.Repeat(eq, sessions.Count).ToList();
                }

                var sumRawCredits = rawCredits.Sum();
                List<double> sessionCredits;
                if (sumRawCredits > 0)
                {
                    sessionCredits = rawCredits.Select(cr => targetCredits * (cr / sumRawCredits)).ToList();
                }
                else
                {
                    var eq = targetCredits / sessions.Count;
                    sessionCredits = Enumerable.Repeat(eq, sessions.Count).ToList();
                }

                var sessionTokenTotals = Apportion(targetTokens, rawTokens);

                for (var idx = 0; idx < sessions.Count; idx++)
                {
                    var s = sessions[idx];
                    if (s.Models.Count == 0) continue;
                    var sCost = sessionCosts[idx];
                    var sCredits = sessionCredits[idx];
                    var sTotalTokens = sessionTokenTotals[idx];
                    if (!(sCost > 0) && sTotalTokens <= 0 && !(sCredits > 0)) continue;

                    var origInp = (double)s.Tokens.Input;
                    var origOut = (double)s.Tokens.Output;
                    var origCr = (double)s.Tokens.CacheRead;
                    var origCw = (double)s.Tokens.CacheWrite;
                    var origSum = origInp + origOut + origCr + origCw;

                    var splitFields = origSum > 0
                        ? Apportion(sTotalTokens, [origInp, origOut, origCr, origCw])
                        : new List<long> { 0, 0, 0, 0 };

                    long scaledThinking = s.Tokens.Total > 0
                        ? (long)Math.Round(s.Tokens.Thinking * ((double)sTotalTokens / s.Tokens.Total), MidpointRounding.AwayFromZero)
                        : 0;

                    var sScaledTokens = new Tokens(
                        splitFields[0], splitFields[1], splitFields[2], splitFields[3],
                        scaledThinking, sTotalTokens);

                    var count = s.Models.Count;
                    if (count == 1)
                    {
                        var model = s.Models[0];
                        Merge(new ModelCost(model, s.Agent, sCost, sScaledTokens, false, sCredits));
                    }
                    else
                    {
                        var shareCost = sCost / count;
                        var shareCredits = sCredits / count;
                        for (var i = 0; i < s.Models.Count; i++)
                        {
                            var model = s.Models[i];

                            long SplitField(long value)
                            {
                                var b = value / count;
                                var rem = value % count;
                                return i == 0 ? b + rem : b;
                            }

                            var splitInp = SplitField(sScaledTokens.Input);
                            var splitOut = SplitField(sScaledTokens.Output);
                            var splitCr = SplitField(sScaledTokens.CacheRead);
                            var splitCw = SplitField(sScaledTokens.CacheWrite);
                            var splitTh = SplitField(sScaledTokens.Thinking);
                            long splitTotal;
                            if (sScaledTokens.Input + sScaledTokens.Output + sScaledTokens.CacheRead + sScaledTokens.CacheWrite > 0)
                            {
                                splitTotal = splitInp + splitOut + splitCr + splitCw;
                            }
                            else
                            {
                                splitTotal = SplitField(sScaledTokens.Total);
                            }

                            var shareTokens = new Tokens(splitInp, splitOut, splitCr, splitCw, splitTh, splitTotal);
                            Merge(new ModelCost(model, s.Agent, shareCost, shareTokens, false, shareCredits)); // 「预估」只指价格未知，拆分会话不算
                        }
                    }
                }
            }

            foreach (var fp in report.Spec.IsAll ? [] : report.Projects)
            {
                if (fp.Project.ByModelByDay is { } rows)
                {
                    MergeDays(rows);
                    continue;
                }
                // 按 (项目, agent) 分配：每个 agent 只分它自己在范围内的花费、token 与 credits；
                // 没有范围内会话的 agent（或 ByAgent 缺失）留下的余量才按旧办法摊到项目全部会话上。
                var restCost = fp.Cost;
                var restTokens = fp.Tokens;
                var restCredits = fp.Credits;
                foreach (var a in fp.ByAgent)
                {
                    var own = fp.SessionsDetail.Where(s => s.Agent == a.Agent).ToList();
                    if (own.Count == 0) continue;
                    ProcessGroup(own, a.Cost, a.Tokens.Total, a.Credits);
                    restCost -= a.Cost;
                    restTokens -= a.Tokens.Total;
                    restCredits -= a.Credits;
                }
                ProcessGroup(fp.SessionsDetail, restCost > 1e-9 ? restCost : 0, Math.Max(0, restTokens), restCredits > 1e-9 ? restCredits : 0);
            }
            foreach (var bucket in new[] { report.Unattributed, report.Excluded })
            {
                if (bucket.ByModelByDay is { } rows)
                    MergeDays(rows);
                else
                    ProcessGroup(bucket.SessionsDetail, bucket.Cost, bucket.Tokens, bucket.Credits);
            }
        }

        // 按总 token 数降序排列；相等时按花费降序，再按模型名称升序。
        return map.Values
            .Where(m => m.Tokens.Total > 0 || m.Cost > 0 || m.Credits > 0)
            .OrderByDescending(m => m.Tokens.Total)
            .ThenByDescending(m => m.Cost)
            .ThenBy(m => m.Model, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// 最大余额法（Hamilton-Hare）按比例分配整数 token，保证分配后之和严格等于 total。
    /// </summary>
    public static List<long> Apportion(long total, IReadOnlyList<double> weights)
    {
        if (weights.Count == 0) return [];
        if (total <= 0) return Enumerable.Repeat(0L, weights.Count).ToList();

        var sumW = weights.Sum();
        List<double> normalized;
        if (sumW > 0)
        {
            normalized = weights.Select(w => w / sumW).ToList();
        }
        else
        {
            var eq = 1.0 / weights.Count;
            normalized = Enumerable.Repeat(eq, weights.Count).ToList();
        }

        var quotas = normalized.Select(w => total * w).ToList();
        var integers = quotas.Select(q => (long)Math.Floor(q)).ToList();
        var remainders = quotas.Select((q, index) => (Index: index, Remainder: q - integers[index])).ToList();
        var currentSum = integers.Sum();
        var leftover = total - currentSum;

        remainders.Sort((a, b) =>
        {
            if (Math.Abs(a.Remainder - b.Remainder) > 1e-9) return b.Remainder.CompareTo(a.Remainder);
            return a.Index.CompareTo(b.Index);
        });

        for (var i = 0; i < Math.Min(leftover, remainders.Count); i++)
        {
            integers[remainders[i].Index] += 1;
        }
        return integers;
    }
}
