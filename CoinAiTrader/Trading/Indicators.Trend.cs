using System;
using System.Collections.Generic;
using System.Linq;

namespace CoinAiTrader.Trading.Indicators
{
    #region Data Models
    public readonly record struct Kline(
        long OpenTime,   // ms UTC
        decimal Open,
        decimal High,
        decimal Low,
        decimal Close,
        decimal Volume
    );
    #endregion

    public static class Trend
    {
        // =========================
        // ========== SMA ==========
        // =========================
        public static List<decimal?> SMA(IReadOnlyList<decimal> source, int period)
        {
            var n = source.Count;
            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 0 || n == 0) return res;

            decimal sum = 0m;
            for (int i = 0; i < n; i++)
            {
                sum += source[i];
                if (i >= period) sum -= source[i - period];
                if (i >= period - 1) res[i] = sum / period;
            }
            return res;
        }

        // =========================
        // =========== EMA =========
        // =========================
        public static List<decimal?> EMA(IReadOnlyList<decimal> source, int period)
        {
            var n = source.Count;
            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 0 || n == 0) return res;

            decimal k = 2m / (period + 1m);
            decimal? prev = null;
            for (int i = 0; i < n; i++)
            {
                var price = source[i];
                prev = (prev is null) ? price : (price - prev.Value) * k + prev.Value;
                res[i] = prev;
            }
            return res;
        }

        // Stream-friendly EMA
        public sealed class EmaState
        {
            private readonly decimal _k;
            public int Period { get; }
            public decimal? Value { get; private set; }
            public EmaState(int period)
            {
                if (period <= 0) throw new ArgumentOutOfRangeException(nameof(period));
                Period = period;
                _k = 2m / (period + 1m);
            }
            public decimal Update(decimal price)
            {
                Value = Value is null ? price : (price - Value.Value) * _k + Value.Value;
                return Value.Value;
            }
        }

        // =========================
        // =========== WMA =========
        // =========================
        public static List<decimal?> WMA(IReadOnlyList<decimal> source, int period)
        {
            var n = source.Count;
            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 0 || n == 0) return res;

            decimal weightSum = period * (period + 1) / 2;
            for (int i = period - 1; i < n; i++)
            {
                decimal wsum = 0m;
                for (int j = 0; j < period; j++)
                {
                    int idx = i - j;
                    int w = period - j;
                    wsum += source[idx] * w;
                }
                res[i] = wsum / weightSum;
            }
            return res;
        }

        // =========================
        // =========== HMA =========
        // =========================
        // HMA(n) = WMA( 2*WMA(n/2) - WMA(n), sqrt(n) )
        public static List<decimal?> HMA(IReadOnlyList<decimal> source, int period)
        {
            if (period <= 1) return source.Select<decimal, decimal?>(v => v).ToList();

            int nHalf = period / 2;
            int nSqrt = (int)Math.Round(Math.Sqrt(period));

            var wmaN = WMA(source, period);
            var wmaHalf = WMA(source, nHalf);

            var diff = new decimal?[source.Count];
            for (int i = 0; i < source.Count; i++)
            {
                if (wmaHalf[i].HasValue && wmaN[i].HasValue)
                    diff[i] = 2m * wmaHalf[i].Value - wmaN[i].Value;
            }

            // Build a dense array for WMA input (missing -> 0, but we shift start to ensure correctness)
            var cleaned = new List<decimal>(source.Count);
            for (int i = 0; i < source.Count; i++)
                cleaned.Add(diff[i] ?? 0m);

            var hmaRaw = WMA(cleaned, nSqrt);
            // null out positions that don't have enough history
            for (int i = 0; i < hmaRaw.Count; i++)
            {
                if (!diff[i].HasValue) hmaRaw[i] = null;
            }
            return hmaRaw;
        }

        // =========================
        // ========== MACD =========
        // =========================
        public sealed record MacdPoint(decimal? Macd, decimal? Signal, decimal? Hist);

        public static List<MacdPoint> MACD(IReadOnlyList<decimal> source, int fast = 12, int slow = 26, int signal = 9)
        {
            if (fast <= 0 || slow <= 0 || signal <= 0) throw new ArgumentOutOfRangeException();
            var emaFast = EMA(source, fast);
            var emaSlow = EMA(source, slow);

            var macdLine = new decimal?[source.Count];
            for (int i = 0; i < source.Count; i++)
                macdLine[i] = (emaFast[i].HasValue && emaSlow[i].HasValue) ? emaFast[i] - emaSlow[i] : null;

            // build dense for EMA of MACD
            var dense = macdLine.Select(x => x ?? 0m).ToList();
            var signalLine = EMA(dense, signal);

            var res = new List<MacdPoint>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                decimal? macd = macdLine[i];
                decimal? sig = macd.HasValue ? signalLine[i] : null;
                decimal? hist = (macd.HasValue && sig.HasValue) ? macd - sig : null;
                res.Add(new MacdPoint(macd, sig, hist));
            }
            return res;
        }

        // Stream-friendly MACD (close-only)
        public sealed class MacdState
        {
            private readonly EmaState _fast;
            private readonly EmaState _slow;
            private readonly EmaState _signal;
            public decimal? Macd { get; private set; }
            public decimal? Signal { get; private set; }
            public decimal? Hist => (Macd.HasValue && Signal.HasValue) ? Macd - Signal : null;

            public MacdState(int fast = 12, int slow = 26, int signal = 9)
            {
                if (fast <= 0 || slow <= 0 || signal <= 0) throw new ArgumentOutOfRangeException();
                _fast = new EmaState(fast);
                _slow = new EmaState(slow);
                _signal = new EmaState(signal);
            }

            public (decimal? macd, decimal? signal, decimal? hist) Update(decimal close)
            {
                var ef = _fast.Update(close);
                var es = _slow.Update(close);
                Macd = ef - es;
                Signal = Macd is null ? null : _signal.Update(Macd.Value);
                return (Macd, Signal, Hist);
            }
        }

        // =========================
        // ========== DMI/ADX ======
        // =========================
        public sealed record DmiAdxPoint(decimal? PlusDI, decimal? MinusDI, decimal? ADX);

        public static List<DmiAdxPoint> DMI_ADX(
    IReadOnlyList<decimal> high, IReadOnlyList<decimal> low, IReadOnlyList<decimal> close, int period = 14)
        {
            int n = close.Count;
            if (high.Count != n || low.Count != n) throw new ArgumentException("Input length mismatch");
            var res = new List<DmiAdxPoint>(new DmiAdxPoint[n]);

            if (period <= 0 || n == 0) return res;

            static decimal WilderRmaStep(decimal prev, decimal input, int len) => prev - (prev / len) + input;

            decimal prevTR = 0m, prevPlusDM = 0m, prevMinusDM = 0m;
            decimal? plusDI = null, minusDI = null;
            decimal? adx = null;

            for (int i = 1; i < n; i++)
            {
                decimal upMove = high[i] - high[i - 1];
                decimal downMove = low[i - 1] - low[i];

                decimal plusDMRaw = (upMove > downMove && upMove > 0m) ? upMove : 0m;
                decimal minusDMRaw = (downMove > upMove && downMove > 0m) ? downMove : 0m;

                // TR을 전부 decimal로 계산
                decimal range1 = high[i] - low[i];
                decimal range2 = (high[i] - close[i - 1]);
                if (range2 < 0m) range2 = -range2;
                decimal range3 = (low[i] - close[i - 1]);
                if (range3 < 0m) range3 = -range3;

                decimal tr = Math.Max(range1, Math.Max(range2, range3));

                if (i == 1)
                {
                    prevTR = tr;
                    prevPlusDM = plusDMRaw;
                    prevMinusDM = minusDMRaw;
                }
                else
                {
                    prevTR = WilderRmaStep(prevTR, tr, period);
                    prevPlusDM = WilderRmaStep(prevPlusDM, plusDMRaw, period);
                    prevMinusDM = WilderRmaStep(prevMinusDM, minusDMRaw, period);
                }

                if (prevTR > 0m)
                {
                    plusDI = 100m * (prevPlusDM / prevTR);
                    minusDI = 100m * (prevMinusDM / prevTR);

                    var sum = (plusDI ?? 0m) + (minusDI ?? 0m);
                    var diff = (plusDI ?? 0m) - (minusDI ?? 0m);
                    if (diff < 0m) diff = -diff;

                    var dx = (sum == 0m) ? 0m : (100m * diff / sum);

                    // ADX = RMA(DX, period)
                    if (!adx.HasValue) adx = dx;
                    else adx = adx.Value - (adx.Value / period) + dx / period;

                    res[i] = new DmiAdxPoint(plusDI, minusDI, adx);
                }
                else
                {
                    res[i] = new DmiAdxPoint(null, null, adx);
                }
            }
            return res;
        }
        // =========================
        // ======== SuperTrend =====
        // =========================
        public sealed record SuperTrendPoint(decimal? Upper, decimal? Lower, decimal? Value, bool? IsUp);

        public static List<SuperTrendPoint> SuperTrend(
            IReadOnlyList<decimal> high, IReadOnlyList<decimal> low, IReadOnlyList<decimal> close,
            int atrPeriod = 10, decimal multiplier = 3m)
        {
            int n = close.Count;
            if (high.Count != n || low.Count != n) throw new ArgumentException("Input length mismatch");
            var result = new List<SuperTrendPoint>(new SuperTrendPoint[n]);

            // ATR (Wilder RMA)
            var atr = ATR_Wilder(high, low, close, atrPeriod);

            decimal? upperBand = null, lowerBand = null;
            decimal? prevUpper = null, prevLower = null;
            bool? isUp = null;
            decimal? stValue = null;

            for (int i = 0; i < n; i++)
            {
                if (!atr[i].HasValue)
                {
                    result[i] = new SuperTrendPoint(null, null, null, null);
                    continue;
                }

                var hl2 = (high[i] + low[i]) / 2m;
                upperBand = hl2 + multiplier * atr[i].Value;
                lowerBand = hl2 - multiplier * atr[i].Value;

                // Final upper/lower bands
                if (i > 0 && prevUpper.HasValue && prevLower.HasValue)
                {
                    var pu = prevUpper.Value;
                    var pl = prevLower.Value;

                    upperBand = (upperBand < pu || close[i - 1] > pu) ? upperBand : pu;
                    lowerBand = (lowerBand > pl || close[i - 1] < pl) ? lowerBand : pl;
                }

                // Trend direction
                if (isUp is null)
                {
                    isUp = close[i] >= lowerBand;
                }
                else
                {
                    if (close[i] > prevUpper) isUp = true;
                    else if (close[i] < prevLower) isUp = false;
                }

                stValue = isUp.Value ? lowerBand : upperBand;

                result[i] = new SuperTrendPoint(upperBand, lowerBand, stValue, isUp);

                prevUpper = upperBand;
                prevLower = lowerBand;
            }

            return result;
        }

        private static List<decimal?> ATR_Wilder(IReadOnlyList<decimal> high, IReadOnlyList<decimal> low, IReadOnlyList<decimal> close, int period)
        {
            int n = close.Count;
            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 0 || n == 0) return res;

            decimal prev = 0m;
            for (int i = 1; i < n; i++)
            {
                decimal range1 = high[i] - low[i];
                decimal range2 = high[i] - close[i - 1];
                if (range2 < 0m) range2 = -range2;
                decimal range3 = low[i] - close[i - 1];
                if (range3 < 0m) range3 = -range3;

                decimal tr = Math.Max(range1, Math.Max(range2, range3));

                if (i == 1) prev = tr;
                else prev = prev - (prev / period) + tr;

                res[i] = prev;
            }
            return res;
        }

        // Stream-friendly SuperTrend minimal state (uses external ATR state)
        public sealed class SuperTrendState
        {
            private readonly int _atrPeriod;
            private readonly decimal _mult;
            private decimal? _prevUpper, _prevLower;
            private bool? _isUp;
            private AtrWilderState _atr;

            public decimal? Upper { get; private set; }
            public decimal? Lower { get; private set; }
            public decimal? Value { get; private set; }
            public bool? IsUp => _isUp;

            public SuperTrendState(int atrPeriod = 10, decimal multiplier = 3m)
            {
                if (atrPeriod <= 0) throw new ArgumentOutOfRangeException(nameof(atrPeriod));
                _atrPeriod = atrPeriod;
                _mult = multiplier;
                _atr = new AtrWilderState(atrPeriod);
            }

            public SuperTrendPoint Update(decimal high, decimal low, decimal close, decimal prevClose)
            {
                var atr = _atr.Update(high, low, prevClose);
                if (atr is null)
                    return new SuperTrendPoint(null, null, null, null);

                var hl2 = (high + low) / 2m;
                var upper = hl2 + _mult * atr.Value;
                var lower = hl2 - _mult * atr.Value;

                if (_prevUpper.HasValue && _prevLower.HasValue)
                {
                    var pu = _prevUpper.Value;
                    var pl = _prevLower.Value;

                    upper = (upper < pu || close > pu) ? upper : pu;
                    lower = (lower > pl || close < pl) ? lower : pl;
                }

                if (_isUp is null) _isUp = close >= lower;
                else
                {
                    if (_prevUpper.HasValue && close > _prevUpper.Value) _isUp = true;
                    else if (_prevLower.HasValue && close < _prevLower.Value) _isUp = false;
                }

                var st = _isUp.Value ? lower : upper;

                Upper = upper;
                Lower = lower;
                Value = st;

                _prevUpper = upper;
                _prevLower = lower;

                return new SuperTrendPoint(Upper, Lower, Value, _isUp);
            }
        }

        public sealed class AtrWilderState
        {
            private readonly int _period;
            public decimal? Value { get; private set; }

            public AtrWilderState(int period)
            {
                if (period <= 0) throw new ArgumentOutOfRangeException(nameof(period));
                _period = period;
            }

            public decimal? Update(decimal high, decimal low, decimal prevClose)
            {
                decimal tr = Math.Max((double)(high - low),
                           Math.Max(Math.Abs((double)(high - prevClose)),
                                    Math.Abs((double)(low - prevClose)))) is double d ? (decimal)d : 0m;

                if (Value is null) Value = tr;
                else Value = Value.Value - (Value.Value / _period) + tr;

                return Value;
            }
        }

        // =========================
        // === Linear Reg Slope ====
        // =========================
        // Ordinary Least Squares slope over window N (x = 0..N-1, y = close)
        public static List<decimal?> LinearRegressionSlope(IReadOnlyList<decimal> source, int period)
        {
            int n = source.Count;
            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 1 || n == 0) return res;

            // Precompute sums of x, x^2
            // x: 0..period-1
            decimal sumX = (period - 1) * period / 2m;                              // Σx
            decimal sumX2 = (period - 1) * period * (2 * period - 1) / 6m;          // Σx^2
            decimal denom = (period * sumX2 - sumX * sumX);
            if (denom == 0) return res;

            // rolling sumY, sumXY
            decimal sumY = 0m, sumXY = 0m;

            for (int i = 0; i < n; i++)
            {
                var y = source[i];
                // Shift window: multiply previous x indices by +1, then add new x=0 term
                // Easier path: recompute sumXY each window — but O(N*P). We'll do rolling:
                // Keep a deque of last P values.
                // Implementation: for simplicity & clarity, recompute when needed.

                if (i >= period - 1)
                {
                    sumY = 0m; sumXY = 0m;
                    for (int k = 0; k < period; k++)
                    {
                        var yy = source[i - (period - 1) + k];
                        sumY += yy;
                        sumXY += yy * k;
                    }
                    var slope = (period * sumXY - sumX * sumY) / denom;
                    res[i] = slope;
                }
            }
            return res;
        }
    }
}
