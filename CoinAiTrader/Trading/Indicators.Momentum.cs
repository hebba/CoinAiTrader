// File: Indicators.Momentum.cs
// Target: .NET 8 (C# 12)
// Note: Momentum/oscillator indicators implemented with decimal-only math (no double).
//       Safe null handling, division-by-zero guards, and simple stream-friendly states included.

using System;
using System.Collections.Generic;

namespace CoinAiTrader.Trading.Indicators
{
    public static class Momentum
    {
        #region ===== Helpers (decimal-only) =====

        private static decimal Abs(decimal x) => x < 0m ? -x : x;

        // Simple SMA returning decimal? (null until window filled)
        private static List<decimal?> SMA(IReadOnlyList<decimal> src, int period)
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

        // Wilder RMA stream helper
        private sealed class WilderRmaState
        {
            private readonly int _period;
            public decimal? Value { get; private set; }
            public WilderRmaState(int period)
            {
                if (period <= 0) throw new ArgumentOutOfRangeException(nameof(period));
                _period = period;
            }
            public decimal Update(decimal input)
            {
                Value = Value is null ? input : (Value.Value - (Value.Value / _period) + input / _period);
                return Value.Value;
            }
        }

        // EMA (series)
        private static List<decimal?> EMA(IReadOnlyList<decimal> src, int period)
        {
            int n = src.Count;
            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 0 || n == 0) return res;

            decimal k = 2m / (period + 1m);
            decimal? prev = null;
            for (int i = 0; i < n; i++)
            {
                var v = src[i];
                prev = prev is null ? v : prev + (v - prev.Value) * k;
                res[i] = prev;
            }
            return res;
        }

        private sealed class EmaState
        {
            private readonly decimal _k;
            public decimal? Value { get; private set; }
            public EmaState(int period)
            {
                if (period <= 0) throw new ArgumentOutOfRangeException(nameof(period));
                _k = 2m / (period + 1m);
            }
            public decimal Update(decimal v)
            {
                Value = Value is null ? v : Value + (v - Value.Value) * _k;
                return Value.Value;
            }
        }

        private static decimal? SafeDiv(decimal num, decimal den)
            => den == 0m ? (decimal?)null : (num / den);

        private static decimal? SafeDiv100(decimal num, decimal den)
            => den == 0m ? (decimal?)null : (100m * num / den);

        private static (decimal? hh, decimal? ll) RollingHighLow(IReadOnlyList<decimal> high, IReadOnlyList<decimal> low, int i, int period)
        {
            if (period <= 0 || i < period - 1) return (null, null);
            decimal hh = high[i - (period - 1)];
            decimal ll = low[i - (period - 1)];
            for (int k = i - (period - 1) + 1; k <= i; k++)
            {
                if (high[k] > hh) hh = high[k];
                if (low[k] < ll) ll = low[k];
            }
            return (hh, ll);
        }

        #endregion

        #region ===== RSI (Wilder) =====

        // Standard RSI (Wilder), returns 0..100
        public static List<decimal?> RSI(IReadOnlyList<decimal> close, int period = 14)
        {
            int n = close.Count;
            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 0 || n == 0) return res;

            decimal? prev = null;
            var avgGain = new WilderRmaState(period);
            var avgLoss = new WilderRmaState(period);

            for (int i = 0; i < n; i++)
            {
                if (prev is null)
                {
                    res[i] = null;
                    prev = close[i];
                    continue;
                }

                var chg = close[i] - prev.Value;
                var gain = chg > 0m ? chg : 0m;
                var loss = chg < 0m ? -chg : 0m;

                var g = avgGain.Update(gain);
                var l = avgLoss.Update(loss);

                if (l == 0m)
                {
                    res[i] = g == 0m ? (decimal?)50m : 100m; // no losses
                }
                else
                {
                    var rs = g / l;
                    res[i] = 100m - (100m / (1m + rs));
                }

                prev = close[i];
            }

            // 앞쪽 period-1 구간은 통상 null 유지 (상관없음)
            return res;
        }

        // Stream-friendly RSI
        public sealed class RsiState
        {
            private readonly WilderRmaState _g;
            private readonly WilderRmaState _l;
            private decimal? _prev;
            public decimal? Value { get; private set; }

            public RsiState(int period = 14)
            {
                _g = new WilderRmaState(period);
                _l = new WilderRmaState(period);
            }

            public decimal? Update(decimal close)
            {
                if (_prev is null) { _prev = close; Value = null; return Value; }

                var chg = close - _prev.Value;
                var gain = chg > 0m ? chg : 0m;
                var loss = chg < 0m ? -chg : 0m;

                var g = _g.Update(gain);
                var l = _l.Update(loss);

                if (l == 0m) Value = g == 0m ? 50m : 100m;
                else Value = 100m - (100m / (1m + (g / l)));

                _prev = close;
                return Value;
            }
        }

        #endregion

        #region ===== Stochastic (%K, %D) =====

        public readonly record struct StochPoint(decimal? K, decimal? D);

        // %K = 100 * (close - LL) / (HH - LL), %D = SMA(%K, d)
        public static List<StochPoint> Stochastic(
            IReadOnlyList<decimal> high, IReadOnlyList<decimal> low, IReadOnlyList<decimal> close,
            int kPeriod = 14, int dPeriod = 3)
        {
            int n = close.Count;
            if (high.Count != n || low.Count != n) throw new ArgumentException("Input length mismatch");

            var kSeries = new List<decimal?>(new decimal?[n]);
            var res = new List<StochPoint>(new StochPoint[n]);
            if (kPeriod <= 0 || dPeriod <= 0 || n == 0) return res;

            for (int i = 0; i < n; i++)
            {
                var (hh, ll) = RollingHighLow(high, low, i, kPeriod);
                if (hh.HasValue && ll.HasValue && hh.Value != ll.Value)
                    kSeries[i] = 100m * (close[i] - ll.Value) / (hh.Value - ll.Value);
                else
                    kSeries[i] = null;
            }

            // %D = SMA(%K, d)
            var dSeries = new List<decimal?>(new decimal?[n]);
            decimal sum = 0m;
            int count = 0; // valid count in window (ignore nulls)

            // For SMA on series with nulls, use only valid values; if all nulls, result null
            var queue = new Queue<decimal>();
            for (int i = 0; i < n; i++)
            {
                if (kSeries[i].HasValue)
                {
                    queue.Enqueue(kSeries[i]!.Value);
                    sum += kSeries[i]!.Value;
                    count++;
                }

                if (i >= dPeriod)
                {
                    // remove item i - dPeriod
                    var old = kSeries[i - dPeriod];
                    if (old.HasValue)
                    {
                        sum -= old.Value;
                        queue.Dequeue();
                        count--;
                    }
                }

                dSeries[i] = count > 0 ? (sum / count) : (decimal?)null; // null-safe SMA
                res[i] = new StochPoint(kSeries[i], dSeries[i]);
            }

            return res;
        }

        #endregion

        #region ===== Stochastic RSI (StochRSI) =====

        public readonly record struct StochRsiPoint(decimal? K, decimal? D);

        // Steps: 1) RSI(close, rsiPeriod) -> rsi[]
        //        2) Stochastic over rsi[] with kPeriod, dPeriod (0..100 scale)
        public static List<StochRsiPoint> StochRSI(
            IReadOnlyList<decimal> close, int rsiPeriod = 14, int kPeriod = 14, int dPeriod = 3)
        {
            int n = close.Count;
            var res = new List<StochRsiPoint>(new StochRsiPoint[n]);
            if (rsiPeriod <= 0 || kPeriod <= 0 || dPeriod <= 0 || n == 0) return res;

            var rsi = RSI(close, rsiPeriod); // 0..100 (nullable)
            // Build dense array for high/low on RSI with null-aware handling
            var rsiDense = new List<decimal>(n);
            for (int i = 0; i < n; i++) rsiDense.Add(rsi[i] ?? 0m);

            // Rolling HH/LL over RSI values but treat missing as window-incomplete
            var kSeries = new List<decimal?>(new decimal?[n]);
            for (int i = 0; i < n; i++)
            {
                if (i < kPeriod - 1 || rsi[i] is null) { kSeries[i] = null; continue; }

                decimal hh = rsi[i]!.Value, ll = rsi[i]!.Value;
                bool complete = true;
                for (int k = i - (kPeriod - 1); k <= i; k++)
                {
                    if (!rsi[k].HasValue) { complete = false; break; }
                    var v = rsi[k]!.Value;
                    if (v > hh) hh = v;
                    if (v < ll) ll = v;
                }

                if (!complete || hh == ll) { kSeries[i] = null; continue; }
                kSeries[i] = 100m * (rsi[i]!.Value - ll) / (hh - ll);
            }

            // %D = SMA(%K, d)
            var dSeries = new List<decimal?>(new decimal?[n]);
            decimal sum = 0m; int cnt = 0;
            var q = new Queue<decimal>();
            for (int i = 0; i < n; i++)
            {
                if (kSeries[i].HasValue)
                {
                    q.Enqueue(kSeries[i]!.Value);
                    sum += kSeries[i]!.Value;
                    cnt++;
                }
                if (i >= dPeriod)
                {
                    var old = kSeries[i - dPeriod];
                    if (old.HasValue) { sum -= old.Value; q.Dequeue(); cnt--; }
                }
                dSeries[i] = cnt > 0 ? (sum / cnt) : (decimal?)null;
                res[i] = new StochRsiPoint(kSeries[i], dSeries[i]);
            }

            return res;
        }

        #endregion

        #region ===== CCI (Commodity Channel Index) =====

        public static List<decimal?> CCI(IReadOnlyList<decimal> high, IReadOnlyList<decimal> low, IReadOnlyList<decimal> close, int period = 20)
        {
            int n = close.Count;
            if (high.Count != n || low.Count != n) throw new ArgumentException("Input length mismatch");

            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 1 || n == 0) return res;

            // Typical Price
            var tp = new List<decimal>(n);
            for (int i = 0; i < n; i++) tp.Add((high[i] + low[i] + close[i]) / 3m);

            // SMA(tp)
            var smaTp = SMA(tp, period);

            // Mean deviation over window
            for (int i = 0; i < n; i++)
            {
                if (i < period - 1 || !smaTp[i].HasValue) { res[i] = null; continue; }
                decimal md = 0m;
                for (int k = i - (period - 1); k <= i; k++)
                    md += Abs(tp[k] - smaTp[i]!.Value);

                var cci = md == 0m ? (decimal?)null : ((tp[i] - smaTp[i]!.Value) / (0.015m * (md / period)));
                res[i] = cci;
            }
            return res;
        }

        #endregion

        #region ===== Williams %R =====

        // %R = -100 * (HH - close) / (HH - LL)  -> range -100..0
        public static List<decimal?> WilliamsR(IReadOnlyList<decimal> high, IReadOnlyList<decimal> low, IReadOnlyList<decimal> close, int period = 14)
        {
            int n = close.Count;
            if (high.Count != n || low.Count != n) throw new ArgumentException("Input length mismatch");
            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 0 || n == 0) return res;

            for (int i = 0; i < n; i++)
            {
                var (hh, ll) = RollingHighLow(high, low, i, period);
                if (hh.HasValue && ll.HasValue && hh.Value != ll.Value)
                    res[i] = -100m * (hh.Value - close[i]) / (hh.Value - ll.Value);
                else
                    res[i] = null;
            }
            return res;
        }

        #endregion

        #region ===== ROC (Rate of Change) =====

        // ROC = (close[i] - close[i-n]) / close[i-n] * 100
        public static List<decimal?> ROC(IReadOnlyList<decimal> close, int period = 10)
        {
            int n = close.Count;
            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 0 || n == 0) return res;

            for (int i = 0; i < n; i++)
            {
                int j = i - period;
                if (j < 0) { res[i] = null; continue; }
                var den = close[j];
                res[i] = den == 0m ? (decimal?)null : 100m * (close[i] - den) / den;
            }
            return res;
        }

        #endregion

        #region ===== TSI (True Strength Index) =====

        public static List<decimal?> TSI(IReadOnlyList<decimal> close, int r = 25, int s = 13)
        {
            int n = close.Count;
            var res = new List<decimal?>(new decimal?[n]);
            if (r <= 0 || s <= 0 || n == 0) return res;

            var mom = new List<decimal>(n);
            mom.Add(0m);
            for (int i = 1; i < n; i++) mom.Add(close[i] - close[i - 1]);

            var ema1 = EMA(mom, r);
            var ema2 = EMA(MapNullableToDense(ema1), s);

            var absMom = new List<decimal>(n);
            absMom.Add(0m);
            for (int i = 1; i < n; i++) absMom.Add(Abs(mom[i]));

            var ema1a = EMA(absMom, r);
            var ema2a = EMA(MapNullableToDense(ema1a), s);

            for (int i = 0; i < n; i++)
            {
                if (ema2[i].HasValue && ema2a[i].HasValue && ema2a[i]!.Value != 0m)
                    res[i] = 100m * ema2[i]!.Value / ema2a[i]!.Value;
                else
                    res[i] = null;
            }
            return res;
        }

        private static List<decimal> MapNullableToDense(IReadOnlyList<decimal?> src)
        {
            int n = src.Count;
            var dst = new List<decimal>(n);
            for (int i = 0; i < n; i++) dst.Add(src[i] ?? 0m);
            return dst;
        }

        #endregion

        #region ===== MFI (Money Flow Index) =====

        // MFI 0..100. Typical Price * Volume 로 양/음 MF를 분리해 누계 후 비율 계산
        public static List<decimal?> MFI(
            IReadOnlyList<decimal> high, IReadOnlyList<decimal> low, IReadOnlyList<decimal> close, IReadOnlyList<decimal> volume,
            int period = 14)
        {
            int n = close.Count;
            if (high.Count != n || low.Count != n || volume.Count != n) throw new ArgumentException("Input length mismatch");

            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 0 || n == 0) return res;

            // Typical Price
            var tp = new List<decimal>(n);
            for (int i = 0; i < n; i++) tp.Add((high[i] + low[i] + close[i]) / 3m);

            // Raw Money Flow = TP * Volume
            var rmf = new List<decimal>(n);
            for (int i = 0; i < n; i++) rmf.Add(tp[i] * volume[i]);

            // Positive/Negative MF (가격 상승/하락에 따라 분류)
            var pos = new List<decimal>(n);
            var neg = new List<decimal>(n);
            pos[0] = 0m; neg[0] = 0m;
            for (int i = 1; i < n; i++)
            {
                if (tp[i] > tp[i - 1]) { pos[i] = rmf[i]; neg[i] = 0m; }
                else if (tp[i] < tp[i - 1]) { pos[i] = 0m; neg[i] = rmf[i]; }
                else { pos[i] = 0m; neg[i] = 0m; }
            }

            // Rolling sum over 'period'
            decimal sPos = 0m, sNeg = 0m;
            var qPos = new Queue<decimal>();
            var qNeg = new Queue<decimal>();

            for (int i = 0; i < n; i++)
            {
                qPos.Enqueue(pos[i]); sPos += pos[i];
                qNeg.Enqueue(neg[i]); sNeg += neg[i];

                if (i >= period)
                {
                    sPos -= qPos.Dequeue();
                    sNeg -= qNeg.Dequeue();
                }

                if (i >= period - 1)
                {
                    if (sNeg == 0m)
                    {
                        res[i] = sPos == 0m ? (decimal?)50m : 100m; // no negative flow
                    }
                    else
                    {
                        var mr = sPos / sNeg;
                        res[i] = 100m - (100m / (1m + mr));
                    }
                }
                else res[i] = null;
            }

            return res;
        }

        #endregion
    }
}
