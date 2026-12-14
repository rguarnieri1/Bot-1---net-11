using BotCripto.Models;

namespace BotCripto.Strategies;

public class EmaRibbonTrendFollowingStrategy
{
    // Configurazione scelta il 14/12/2026: la migliore per P&L tra 60.000 combinazioni provate su 8 anni (candele 6h).
    // I periodi sono ordinati dalla EMA più veloce alla più lenta (negli Indicators restano le chiavi EMA5/10/20/30:
    // indicano rispettivamente la 1ª, 2ª, 3ª e 4ª EMA del ribbon).
    private readonly int[] _emaPeriods = { 8, 21, 34, 55 };
    private const int BtcRegimeEmaPeriod = 100;
    private const decimal StopBuffer = 0.08m;       // stop 8% oltre EMA34/estremo della candela
    // Regime di mercato: true se BTC chiude sopra la sua EMA100 sull'ultima candela, false se sotto,
    // null se i dati BTC non sono sufficienti.
    public static bool? IsBtcBullish(List<Candle> btcCandles)
    {
        var ema = TechnicalIndicators.CalculateEMA(btcCandles.Select(c => c.Close).ToList(), BtcRegimeEmaPeriod);
        if (ema.Count == 0)
            return null;
        return btcCandles.Last().Close > ema.Last();
    }

    // Filtro "mercato laterale" sulla singola moneta: la chiusura deve essere almeno il 7% lontana dalla propria
    // EMA a 20 periodi (in valore assoluto), altrimenti la moneta è laterale e il segnale viene scartato.
    private const int SidewaysEmaPeriod = 20;
    private const decimal MinDistanceFromEma = 0.07m;

    private static bool IsSideways(List<Candle> candles)
    {
        var ema = TechnicalIndicators.CalculateEMA(candles.Select(c => c.Close).ToList(), SidewaysEmaPeriod);
        return ema.Count == 0 || ema.Last() <= 0
            || Math.Abs(candles.Last().Close - ema.Last()) / ema.Last() < MinDistanceFromEma;
    }

    // btcBullish: regime BTC (vedi IsBtcBullish). Long solo con BTC rialzista, short solo con BTC ribassista;
    // se il regime è sconosciuto (null) il segnale viene scartato.
    public AnalysisResult Analyze(string symbol, List<Candle> candles, bool? btcBullish)
    {
        var result = new AnalysisResult
        {
            Symbol = symbol,
            StrategyName = "EMA Ribbon Trend Following + Candle Confirmation",
            IsSignal = false,
            Signal = "No Signal",
            AnalysisTime = DateTime.UtcNow
        };

        if (candles.Count < 60)
        {
            result.Rejection = RejectionReason.InsufficientData;
            return result;
        }

        var closes = candles.Select(c => c.Close).ToList();
        var volumes = candles.Select(c => c.Volume).ToList();
        var highs = candles.Select(c => c.High).ToList();
        var lows = candles.Select(c => c.Low).ToList();

        // 1️⃣ CALCULATE EMA RIBBON
        var emaRibbon = new Dictionary<int, List<decimal>>();
        foreach (var period in _emaPeriods)
        {
            emaRibbon[period] = TechnicalIndicators.CalculateEMA(closes, period);
        }

        // Verifica che tutte le EMA siano state calcolate
        if (emaRibbon.Values.Any(ema => ema.Count == 0))
        {
            result.Rejection = RejectionReason.InsufficientData;
            return result;
        }

        var currentPrice = closes.Last();
        var lastEma5 = emaRibbon[_emaPeriods[0]].Last();   // EMA più veloce
        var lastEma10 = emaRibbon[_emaPeriods[1]].Last();
        var lastEma20 = emaRibbon[_emaPeriods[2]].Last();  // usata anche per lo stop
        var lastEma30 = emaRibbon[_emaPeriods[3]].Last();  // EMA più lenta

        result.Indicators["EMA5"] = lastEma5;
        result.Indicators["EMA10"] = lastEma10;
        result.Indicators["EMA20"] = lastEma20;
        result.Indicators["EMA30"] = lastEma30;
        result.CurrentPrice = currentPrice;

        // 2️⃣ TREND FILTER - Ribbon Alignment Check
        // Uptrend: EMA5 > EMA10 > EMA20 > EMA30
        // Downtrend: EMA5 < EMA10 < EMA20 < EMA30
        bool isUptrendAligned = lastEma5 > lastEma10 && lastEma10 > lastEma20 && lastEma20 > lastEma30;
        bool isDowntrendAligned = lastEma5 < lastEma10 && lastEma10 < lastEma20 && lastEma20 < lastEma30;

        if (!isUptrendAligned && !isDowntrendAligned)
        {
            result.Signal = "Rejected - EMA Ribbon not aligned (no clear trend)";
            result.Rejection = RejectionReason.TrendNotAligned;
            return result;
        }

        result.Indicators["Trend"] = isUptrendAligned ? 1 : -1;
        var trendType = isUptrendAligned ? "UPTREND" : "DOWNTREND";

        // 3️⃣ VOLUME - nessuna soglia minima: si scartano solo i simboli senza volume
        var avgVolume = volumes.TakeLast(20).Average();
        var recentVolume = volumes.Last();

        if (avgVolume <= 0)
        {
            result.Signal = "Rejected - No volume data";
            result.Rejection = RejectionReason.NoVolumeData;
            return result;
        }

        result.Indicators["Volume"] = recentVolume;
        result.Indicators["AvgVolume"] = avgVolume;
        result.Indicators["VolumeRatio"] = recentVolume / avgVolume;

        // 4️⃣ CANDLE CONFIRMATION - la candela deve andare nella direzione del trend
        var lastCandle = candles.Last();

        var lastCandleBody = isUptrendAligned ? lastCandle.Close - lastCandle.Open : lastCandle.Open - lastCandle.Close;
        var lastCandleRange = lastCandle.High - lastCandle.Low;

        if (lastCandleBody <= 0 || lastCandleRange <= 0)
        {
            result.Signal = isUptrendAligned ? "Rejected - Last candle not bullish" : "Rejected - Last candle not bearish";
            result.Rejection = RejectionReason.CandleNotStrong;
            return result;
        }

        var bodyStrength = lastCandleBody / lastCandleRange;
        result.Indicators["CandleBodyStrength"] = bodyStrength;

        // 5️⃣ RSI - registrato per informazione, non scarta segnali
        var rsi = TechnicalIndicators.CalculateRSI(closes);
        if (rsi.Count < 1)
        {
            result.Rejection = RejectionReason.InsufficientData;
            return result;
        }

        result.Indicators["RSI"] = rsi.Last();
        // 7️⃣ BTC REGIME FILTER - segui la direzione del mercato
        if (btcBullish == null || btcBullish != isUptrendAligned)
        {
            result.Signal = "Rejected - Against BTC regime";
            result.Rejection = RejectionReason.AgainstBtcRegime;
            return result;
        }

        // 8️⃣ SIDEWAYS FILTER - filtro mercato laterale (sulla moneta, non su BTC)
        if (IsSideways(candles))
        {
            result.Signal = "Rejected - Sideways (close within 7% of EMA20)";
            result.Rejection = RejectionReason.Sideways;
            return result;
        }

        // ✅ SIGNAL GENERATED
        if (isUptrendAligned)
        {
            result.IsSignal = true;
            result.Signal = "🟢 BUY - EMA Ribbon Bullish (Trend + Candle + Volume)";
            result.Indicators["StopLoss"] = Math.Min(lastEma20, lastCandle.Low) * (1 - StopBuffer);
        }
        else
        {
            result.IsSignal = true;
            result.Signal = "🔴 SELL - EMA Ribbon Bearish (Trend + Candle + Volume)";
            result.Indicators["StopLoss"] = Math.Max(lastEma20, lastCandle.High) * (1 + StopBuffer);
        }

        result.Indicators["SignalStrength"] = Math.Min(1m, bodyStrength + (recentVolume / avgVolume - 1) * 0.5m);

        return result;
    }
}
