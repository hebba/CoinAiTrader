using System;
using System.Collections.Generic;
using System.Linq;

namespace CoinAiTrader.Trading.Indicators
{
    public static class Volatility
    {
        #region ===== Helpers (decimal math) =====

        // Safe decimal abs
        private static decimal Abs(decimal x) => x < 0m ? -x : x;

        // Decimal sqrt via Newton-Raphson (no double). Good for indicator precision.
        // If x < 0 -> throws ArgumentOutOfRangeException
        public static decimal SqrtDecimal(decimal x, int maxIter = 32, decimal epsilon = 0.0000001m)
        {
            if (x < 0m) throw new ArgumentOutOfRangeException(nameof(x), "Sqrt input must be non-negative");
            if (x == 0m) return 0m;

            // Initial guess: power-of-two scaling or x itself; use x/2 + 1 for stability on large numbers
            decimal g = x / 2m + 1m;
            for (int i = 0; i < maxIter; i++)
            {
                var prev = g;
                g = (g + x / g) / 2m;
                if (Abs(g - prev) <= epsilon) break;
            }
            return g;
        }

        // Rolling window max of decimal list for last 'period' elements ending at i (inclusive)
        private static decimal? RollingMax(IReadOnlyList<decimal> src, int i, int period)
        {
            if (period <= 0 || i < period - 1) return null;
            decimal m = src[i - (period - 1)];
            for (int k = i - (period - 1) + 1; k <= i; k++)
                if (src[k] > m) m = src[k];
            return m;
        }

        // Rolling window min
        private static decimal? RollingMin(IReadOnlyList<decimal> src, int i, int period)
        {
            if (period <= 0 || i < period - 1) return null;
            decimal m = src[i - (period - 1)];
            for (int k = i - (period - 1) + 1; k <= i; k++)
                if (src[k] < m) m = src[k];
            return m;
        }

        #endregion

        #region ===== True Range & ATR (Wilder) =====

        // True Range series (decimal only)
        // tr[i] = max( high[i]-low[i], |high[i]-close[i-1]|, |low[i]-close[i-1]| ), tr[0] = high[0]-low[0]
        public static List<decimal?> TrueRange(
            IReadOnlyList<decimal> high, IReadOnlyList<decimal> low, IReadOnlyList<decimal> close)
        {
            int n = close.Count;
            if (high.Count != n || low.Count != n) throw new ArgumentException("Input length mismatch");
            var tr = new List<decimal?>(new decimal?[n]);
            if (n == 0) return tr;

            tr[0] = high[0] - low[0];
            for (int i = 1; i < n; i++)
            {
                var r1 = high[i] - low[i];
                var r2 = Abs(high[i] - close[i - 1]);
                var r3 = Abs(low[i] - close[i - 1]);
                var max = r1 >= r2 ? (r1 >= r3 ? r1 : r3) : (r2 >= r3 ? r2 : r3);
                tr[i] = max;
            }
            return tr;
        }

        // ATR (Wilder RMA). Returns decimal? list; null until enough history stabilizes? -> 일반적으로 1번째부터 값 생성.
        public static List<decimal?> ATR_Wilder(
            IReadOnlyList<decimal> high, IReadOnlyList<decimal> low, IReadOnlyList<decimal> close, int period = 14)
        {
            int n = close.Count;
            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 0 || n == 0) return res;

            var tr = TrueRange(high, low, close);
            decimal prev = 0m;
            for (int i = 0; i < n; i++)
            {
                var t = tr[i] ?? 0m;
                if (i == 0)
                {
                    prev = t;
                    res[i] = prev;
                }
                else
                {
                    prev = prev - (prev / period) + t / period; // Wilder RMA
                    res[i] = prev;
                }
            }
            return res;
        }

        // Stream-friendly ATR state (Wilder)
        public sealed class AtrWilderState
        {
            private readonly int _period;
            public decimal? Value { get; private set; }

            public AtrWilderState(int period = 14)
            {
                if (period <= 0) throw new ArgumentOutOfRangeException(nameof(period));
                _period = period;
            }

            // prevClose: 이전 종가 (첫 업데이트 시에는 high-low로 처리)
            public decimal Update(decimal high, decimal low, decimal close, decimal? prevClose)
            {
                decimal tr;
                if (prevClose is null)
                {
                    tr = high - low;
                }
                else
                {
                    var r1 = high - low;
                    var r2 = Abs(high - prevClose.Value);
                    var r3 = Abs(low - prevClose.Value);
                    tr = r1 >= r2 ? (r1 >= r3 ? r1 : r3) : (r2 >= r3 ? r2 : r3);
                }

                if (Value is null) Value = tr;
                else Value = Value.Value - (Value.Value / _period) + tr / _period;

                return Value.Value;
            }
        }

        #endregion

        #region ===== Standard Deviation (decimal) =====

        // Rolling population standard deviation (period N). O(N*P) 구현(명확성 우선).
        // variance = (sumSq - sum*sum/N)/N  (음수 라운딩 보호)
        public static List<decimal?> StdDev(IReadOnlyList<decimal> source, int period)
        {
            int n = source.Count;
            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 1 || n == 0) return res;

            for (int i = period - 1; i < n; i++)
            {
                decimal sum = 0m, sumSq = 0m;
                for (int k = i - (period - 1); k <= i; k++)
                {
                    var v = source[k];
                    sum += v;
                    sumSq += v * v;
                }
                var N = (decimal)period;
                var mean = sum / N;
                var varPop = (sumSq - (sum * sum) / N) / N;
                if (varPop < 0m) varPop = 0m; // numeric safety
                res[i] = SqrtDecimal(varPop);
            }
            return res;
        }

        #endregion

        #region ===== Bollinger Bands (Middle/Upper/Lower, Width, %B) =====

        public readonly record struct BollingerPoint(
            decimal? Middle, decimal? Upper, decimal? Lower, decimal? Width, decimal? PercentB);

        // period: e.g., 20 / mult: e.g., 2.0
        public static List<BollingerPoint> BollingerBands(IReadOnlyList<decimal> close, int period = 20, decimal mult = 2m)
        {
            int n = close.Count;
            var res = new List<BollingerPoint>(new BollingerPoint[n]);
            if (period <= 1 || n == 0) return res;

            // SMA
            var sma = SMA(close, period);
            // Stdev
            var sd = StdDev(close, period);

            for (int i = 0; i < n; i++)
            {
                if (sma[i].HasValue && sd[i].HasValue)
                {
                    var mid = sma[i]!.Value;
                    var dev = sd[i]!.Value * mult;
                    var up = mid + dev;
                    var lo = mid - dev;
                    decimal? width = mid != 0m ? (up - lo) / mid : (decimal?)null;
                    decimal? pb = (up != lo) ? ((close[i] - lo) / (up - lo)) : (decimal?)null;

                    res.Add(new BollingerPoint(mid, up, lo, width, pb));
                }
                else
                {
                    res.Add(new BollingerPoint(null, null, null, null, null));
                }
            }
            return res;
        }

        // Simple Moving Average (decimal)
        public static List<decimal?> SMA(IReadOnlyList<decimal> src, int period)
        {
            int n = src.Count;
            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 0 || n == 0) return res;

            decimal sum = 0m;
            for (int i = 0; i < n; i++)
            {
                sum += src[i];
                if (i >= period) sum -= src[i - period];
                if (i >= period - 1) res[i] = sum / period;
            }
            return res;
        }

        #endregion

        #region ===== Donchian Channel (Highest High / Lowest Low) =====

        public readonly record struct DonchianPoint(decimal? Upper, decimal? Lower, decimal? Middle);

        // period: e.g., 20
        public static List<DonchianPoint> DonchianChannel(IReadOnlyList<decimal> high, IReadOnlyList<decimal> low, int period = 20)
        {
            int n = Math.Min(high.Count, low.Count);
            var res = new List<DonchianPoint>(new DonchianPoint[n]);
            if (period <= 0 || n == 0) return res;

            for (int i = 0; i < n; i++)
            {
                var hh = RollingMax(high, i, period);
                var ll = RollingMin(low, i, period);
                if (hh.HasValue && ll.HasValue)
                {
                    var mid = (hh.Value + ll.Value) / 2m;
                    res[i] = new DonchianPoint(hh, ll, mid);
                }
                else res[i] = new DonchianPoint(null, null, null);
            }
            return res;
        }

        #endregion

        #region ===== Keltner Channel (EMA basis ± ATR * mult) =====

        public readonly record struct KeltnerPoint(
            decimal? Basis, decimal? Upper, decimal? Lower, decimal? Width);

        // basisEMA: e.g., 20, atrPeriod: e.g., 10 or 20, mult: e.g., 2.0
        public static List<KeltnerPoint> KeltnerChannel(
            IReadOnlyList<decimal> high, IReadOnlyList<decimal> low, IReadOnlyList<decimal> close,
            int basisEmaPeriod = 20, int atrPeriod = 10, decimal mult = 2m)
        {
            int n = close.Count;
            if (high.Count != n || low.Count != n) throw new ArgumentException("Input length mismatch");
            var res = new List<KeltnerPoint>(new KeltnerPoint[n]);
            if (n == 0) return res;

            // EMA from Trend module (returns decimal?)
            var ema = CoinAiTrader.Trading.Indicators.Trend.EMA(close, basisEmaPeriod);
            var atr = ATR_Wilder(high, low, close, atrPeriod);

            for (int i = 0; i < n; i++)
            {
                if (ema[i].HasValue && atr[i].HasValue)
                {
                    var basis = ema[i]!.Value;
                    var dev = atr[i]!.Value * mult;
                    var up = basis + dev;
                    var lo = basis - dev;
                    decimal? width = basis != 0m ? (up - lo) / basis : (decimal?)null;
                    res[i] = new KeltnerPoint(basis, up, lo, width);
                }
                else res[i] = new KeltnerPoint(null, null, null, null);
            }
            return res;
        }

        #endregion

        #region ===== ATR Percentile (rolling percentile rank) =====

        // Percentile rank of current ATR vs last lookback ATR samples (0..1)
        // If insufficient history -> null
        public static List<decimal?> ATRPercentile(
            IReadOnlyList<decimal?> atrSeries, int lookback = 1000)
        {
            int n = atrSeries.Count;
            var res = new List<decimal?>(new decimal?[n]);
            if (lookback <= 1 || n == 0) return res;

            for (int i = 0; i < n; i++)
            {
                var cur = atrSeries[i];
                if (!cur.HasValue) { res[i] = null; continue; }

                int start = Math.Max(0, i - (lookback - 1));
                int count = 0, leCount = 0;
                for (int k = start; k <= i; k++)
                {
                    var v = atrSeries[k];
                    if (!v.HasValue) continue;
                    count++;
                    if (v.Value <= cur.Value) leCount++;
                }
                if (count <= 1) { res[i] = null; continue; }

                res[i] = (decimal)leCount / (decimal)count; // 0..1
            }
            return res;
        }

        #endregion

        #region ===== Range-based Widths (optional helpers) =====

        // Simple rolling (High-Low)/Middle width over period (no sqrt/log)
        public static List<decimal?> RangeWidth(
            IReadOnlyList<decimal> high, IReadOnlyList<decimal> low, int period = 20)
        {
            int n = Math.Min(high.Count, low.Count);
            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 0 || n == 0) return res;

            for (int i = 0; i < n; i++)
            {
                var hh = RollingMax(high, i, period);
                var ll = RollingMin(low, i, period);
                if (hh.HasValue && ll.HasValue)
                {
                    var mid = (hh.Value + ll.Value) / 2m;
                    var w = mid != 0m ? (hh.Value - ll.Value) / mid : (decimal?)null;
                    res[i] = w;
                }
                else res[i] = null;
            }
            return res;
        }

        #endregion
    }
}
