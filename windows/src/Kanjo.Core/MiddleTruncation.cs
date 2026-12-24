namespace Kanjo.Core;

/// <summary>
/// 中部省略（Swift 的 <c>truncationMode(.middle)</c>）的纯逻辑：算出「前段…后段」，
/// 以及把显示文字上的选区换算回原文（复制跨过省略号的选区时拿到完整内容）。
/// </summary>
public static class MiddleTruncation
{
    public const string Ellipsis = "\u2026";

    /// <summary><see cref="Head"/> / <see cref="Tail"/> 是原文两端保留的字符数。</summary>
    public readonly record struct Fitted(string Display, int Head, int Tail, bool Truncated);

    public static Fitted Fit(string text, double width, Func<string, double> measure)
    {
        if (text.Length == 0 || measure(text) <= width) return new Fitted(text, text.Length, 0, false);

        var best = new Fitted(Ellipsis, 0, 0, true);
        var lo = 0;
        var hi = text.Length - 1;
        while (lo <= hi)
        {
            var keep = (lo + hi) / 2;
            var tail = keep / 2;
            var head = keep - tail;
            // 代理对不能从中间切开。
            if (head > 0 && char.IsHighSurrogate(text[head - 1])) head--;
            if (tail > 0 && char.IsLowSurrogate(text[text.Length - tail])) tail--;
            var candidate = text[..head] + Ellipsis + text[(text.Length - tail)..];
            if (measure(candidate) <= width)
            {
                best = new Fitted(candidate, head, tail, true);
                lo = keep + 1;
            }
            else
            {
                hi = keep - 1;
            }
        }
        return best;
    }

    /// <summary>显示文字上的选区 [<paramref name="start"/>, <paramref name="end"/>) 对应的原文。</summary>
    public static string SourceText(string full, Fitted fitted, int start, int end)
    {
        int Map(int position)
        {
            position = Math.Clamp(position, 0, fitted.Display.Length);
            if (!fitted.Truncated || position <= fitted.Head) return position;
            // 省略号之后：从原文尾段往回数。
            return full.Length - fitted.Tail + (position - fitted.Head - Ellipsis.Length);
        }

        var a = Map(Math.Min(start, end));
        var b = Map(Math.Max(start, end));
        return full[a..b];
    }
}
