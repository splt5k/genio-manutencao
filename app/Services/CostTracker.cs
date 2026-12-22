using System.Globalization;

namespace Genio.Services;

public sealed record TurnCostRecord(
    long SessionEpoch,
    long TurnId,
    string ModelTier,
    int InputTokens,
    int OutputTokens,
    double EstimatedUsd,
    bool IsEstimated,
    bool Interrupted,
    DateTime Utc);

/// <summary>
/// Rastreia tokens e custo estimado por turno, por problema e por sessao.
/// </summary>
public sealed class CostTracker
{
    // Precos transparentes por 1 milhao de tokens (USD)
    public const double FastInputPerM = 0.30;
    public const double FastOutputPerM = 1.20;
    public const double AdvancedInputPerM = 2.00;
    public const double AdvancedOutputPerM = 8.00;

    private readonly object _lock = new();
    private readonly List<TurnCostRecord> _history = new();

    public int TotalInputTokens { get; private set; }
    public int TotalOutputTokens { get; private set; }
    public int TotalTokens => TotalInputTokens + TotalOutputTokens;
    public double TotalCostUsd { get; private set; }
    public double ProblemCostUsd { get; private set; }
    public bool AnyEstimated { get; private set; }
    public int TurnsCount { get; private set; }
    public int InterruptedCount { get; private set; }

    public IReadOnlyList<TurnCostRecord> History
    {
        get
        {
            lock (_lock) return _history.ToList();
        }
    }

    public static double EstimateCostUsd(string tier, int inputTokens, int outputTokens)
    {
        bool advanced = string.Equals(tier, "advanced", StringComparison.OrdinalIgnoreCase);
        double inPrice = advanced ? AdvancedInputPerM : FastInputPerM;
        double outPrice = advanced ? AdvancedOutputPerM : FastOutputPerM;
        int safeIn = Math.Max(0, inputTokens);
        int safeOut = Math.Max(0, outputTokens);
        return (safeIn * inPrice + safeOut * outPrice) / 1_000_000.0;
    }

    public TurnCostRecord RecordTurn(
        long epoch,
        long turnId,
        string tier,
        int? realInput,
        int? realOutput,
        string promptSent,
        string responseText,
        bool interrupted)
    {
        string normalizedTier = string.Equals(tier, "advanced", StringComparison.OrdinalIgnoreCase) ? "advanced" : "fast";
        bool estimated = interrupted || realInput == null || realOutput == null;

        int inTok = realInput ?? ContextBuilder.EstimateTokens(promptSent);
        int outTok = realOutput ?? ContextBuilder.EstimateTokens(responseText);
        if (inTok < 0) inTok = 0;
        if (outTok < 0) outTok = 0;

        double usd = EstimateCostUsd(normalizedTier, inTok, outTok);
        var rec = new TurnCostRecord(epoch, turnId, normalizedTier, inTok, outTok, usd, estimated, interrupted, DateTime.UtcNow);

        lock (_lock)
        {
            _history.Add(rec);
            TotalInputTokens += inTok;
            TotalOutputTokens += outTok;
            TotalCostUsd += usd;
            ProblemCostUsd += usd;
            if (estimated) AnyEstimated = true;
            TurnsCount++;
            if (interrupted) InterruptedCount++;
        }

        return rec;
    }

    public void ResetProblem()
    {
        lock (_lock) ProblemCostUsd = 0;
    }

    public void ResetSession()
    {
        lock (_lock)
        {
            _history.Clear();
            TotalInputTokens = 0;
            TotalOutputTokens = 0;
            TotalCostUsd = 0;
            ProblemCostUsd = 0;
            AnyEstimated = false;
            TurnsCount = 0;
            InterruptedCount = 0;
        }
    }

    public string FormatFooter()
    {
        int total;
        double usd;
        bool anyEst;
        lock (_lock)
        {
            total = TotalTokens;
            usd = TotalCostUsd;
            anyEst = AnyEstimated;
        }

        if (total == 0)
            return "0 tokens · Local (grátis)";

        string tokStr = FormatTokens(total);
        string usdStr = usd.ToString("0.0000", CultureInfo.InvariantCulture).Replace('.', ',');
        return anyEst
            ? $"{tokStr} tokens · US$ {usdStr} (estimado)"
            : $"{tokStr} tokens · US$ {usdStr}";
    }

    public static string FormatTokens(int tokens)
    {
        string raw = Math.Max(0, tokens).ToString(CultureInfo.InvariantCulture);
        if (raw.Length <= 3) return raw;
        var chars = new List<char>(raw.Length + raw.Length / 3);
        int count = 0;
        for (int i = raw.Length - 1; i >= 0; i--)
        {
            if (count > 0 && count % 3 == 0) chars.Add('.');
            chars.Add(raw[i]);
            count++;
        }
        chars.Reverse();
        return new string(chars.ToArray());
    }
}
