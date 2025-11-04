using System;
using System.Collections.Generic;

namespace CoinAiTrader.Trading.Indicators
{
    public static class Flow
    {
        #region ===== Common helpers =====

        private static decimal Abs(decimal x) => x < 0m ? -x : x;
        private static decimal Max3(decimal a, decimal b, decimal c) => (a >= b ? (a >= c ? a : c) : (b >= c ? b : c));
        private static decimal Min3(decimal a, decimal b, decimal c) => (a <= b ? (a <= c ? a : c) : (b <= c ? b : c));

        private static decimal? SafeDiv(decimal num, decimal den) => den == 0m ? (decimal?)null : num / den;
        private static decimal? SafeDiv100(decimal num, decimal den) => den == 0m ? (decimal?)null : 100m * num / den;

        #endregion

        #region ===== OBV (On-Balance Volume) =====
        // OBV using close[] & volume[] from klines (base volume).
        public static List<decimal?> OBV(IReadOnlyList<decimal> close, IReadOnlyList<decimal> volume)
        {
            int n = close.Count;
            if (volume.Count != n) throw new ArgumentException("Input length mismatch");
            var res = new List<decimal?>(new decimal?[n]);
            if (n == 0) return res;

            decimal obv = 0m;
            res[0] = 0m; // baseline (can be set to null if preferred)
            for (int i = 1; i < n; i++)
            {
                if (close[i] > close[i - 1]) obv += volume[i];
                else if (close[i] < close[i - 1]) obv -= volume[i];
                // equal: no change
                res[i] = obv;
            }
            return res;
        }
        #endregion

        #region ===== CVD (Cumulative Volume Delta) & Aggressive Buy Ratio =====
        // CVD from kline fields: volume(base) and takerBuyBase (aggressive buys)
        // delta_i = takerBuyBase - (volume - takerBuyBase) = 2*takerBuyBase - volume
        public static List<decimal?> CVD_FromKline(IReadOnlyList<decimal> volumeBase, IReadOnlyList<decimal> takerBuyBase)
        {
            int n = volumeBase.Count;
            if (takerBuyBase.Count != n) throw new ArgumentException("Input length mismatch");
            var res = new List<decimal?>(new decimal?[n]);
            if (n == 0) return res;

            decimal cum = 0m;
            for (int i = 0; i < n; i++)
            {
                var delta = 2m * takerBuyBase[i] - volumeBase[i];
                cum += delta;
                res[i] = cum;
            }
            return res;
        }

        // Aggressive Buy Ratio (0..1). For percent use SafeDiv100.
        public static List<decimal?> AggressiveBuyRatio(IReadOnlyList<decimal> volumeBase, IReadOnlyList<decimal> takerBuyBase)
        {
            int n = volumeBase.Count;
            if (takerBuyBase.Count != n) throw new ArgumentException("Input length mismatch");
            var res = new List<decimal?>(new decimal?[n]);
            for (int i = 0; i < n; i++)
                res[i] = SafeDiv(takerBuyBase[i], volumeBase[i]);
            return res;
        }

        // Stream states
        public sealed class CvdState
        {
            public decimal Value { get; private set; }
            public decimal Update(decimal volumeBase, decimal takerBuyBase)
            {
                var delta = 2m * takerBuyBase - volumeBase;
                Value += delta;
                return Value;
            }
        }

        public sealed class AggBuyRatioState
        {
            public decimal? Value { get; private set; }
            public decimal? Update(decimal volumeBase, decimal takerBuyBase)
            {
                Value = volumeBase == 0m ? (decimal?)null : takerBuyBase / volumeBase;
                return Value;
            }
        }
        #endregion

        #region ===== TVI (Tick Volume Imbalance) =====
        // TVI = (UpVol - DownVol) / (UpVol + DownVol); Up/Down decided by price change.
        // If close[i] > close[i-1] -> UpVol += volume[i]; if < -> DownVol += volume[i]; equal -> ignore or split(ignored here).
        public static List<decimal?> TVI(IReadOnlyList<decimal> close, IReadOnlyList<decimal> volume)
        {
            int n = close.Count;
            if (volume.Count != n) throw new ArgumentException("Input length mismatch");
            var res = new List<decimal?>(new decimal?[n]);
            if (n == 0) return res;

            decimal up = 0m, down = 0m;
            res[0] = null; // first bar no direction
            for (int i = 1; i < n; i++)
            {
                if (close[i] > close[i - 1]) up += volume[i];
                else if (close[i] < close[i - 1]) down += volume[i];

                var den = up + down;
                res[i] = den == 0m ? (decimal?)null : (up - down) / den;
            }
            return res;
        }
        #endregion

        #region ===== VWAP & Anchored VWAP =====
        // Periodic rolling VWAP over 'period' bars. Uses close * volume (typical can be used too).
        public static List<decimal?> VWAP(IReadOnlyList<decimal> close, IReadOnlyList<decimal> volume, int period = 20)
        {
            int n = close.Count;
            if (volume.Count != n) throw new ArgumentException("Input length mismatch");
            var res = new List<decimal?>(new decimal?[n]);
            if (period <= 0 || n == 0) return res;

            decimal sumPV = 0m, sumV = 0m;
            var qPV = new Queue<decimal>();
            var qV = new Queue<decimal>();

            for (int i = 0; i < n; i++)
            {
                var pv = close[i] * volume[i];
                sumPV += pv; sumV += volume[i];
                qPV.Enqueue(pv); qV.Enqueue(volume[i]);

                if (i >= period)
                {
                    sumPV -= qPV.Dequeue();
                    sumV -= qV.Dequeue();
                }

                res[i] = sumV == 0m ? (decimal?)null : sumPV / sumV;
            }
            return res;
        }

        // Anchored VWAP from a fixed start index (inclusive). Returns for all i >= anchor.
        public static List<decimal?> AnchoredVWAP(IReadOnlyList<decimal> close, IReadOnlyList<decimal> volume, int anchorIndex)
        {
            int n = close.Count;
            if (volume.Count != n) throw new ArgumentException("Input length mismatch");
            var res = new List<decimal?>(new decimal?[n]);
            if (n == 0) return res;
            if (anchorIndex < 0 || anchorIndex >= n) return res;

            decimal sumPV = 0m, sumV = 0m;
            for (int i = 0; i < n; i++)
            {
                if (i < anchorIndex) { res[i] = null; continue; }
                sumPV += close[i] * volume[i];
                sumV += volume[i];
                res[i] = sumV == 0m ? (decimal?)null : sumPV / sumV;
            }
            return res;
        }
        #endregion

        #region ===== Orderbook-based Liquidity =====
        // Simple order book level
        public readonly record struct Level(decimal Price, decimal Qty); // Qty in BASE, Price in QUOTE/BASE

        // Snapshot of top-of-book (you can pass more levels as needed)
        public readonly record struct OrderBookSnapshot(
            decimal BestBid, decimal BestAsk,
            IReadOnlyList<Level> Bids,   // sorted desc by price
            IReadOnlyList<Level> Asks    // sorted asc by price
        );

        // Spread metrics: absolute spread and percentage vs mid.
        public readonly record struct SpreadMetrics(decimal SpreadAbs, decimal? SpreadPct, decimal Mid);

        public static SpreadMetrics ComputeSpread(decimal bestBid, decimal bestAsk)
        {
            var mid = (bestBid + bestAsk) / 2m;
            var spread = bestAsk - bestBid;
            var pct = mid == 0m ? (decimal?)null : spread / mid;
            return new SpreadMetrics(spread, pct, mid);
        }

        // Sum notional depth within +/- bandPct of mid (e.g., 0.001m = 0.1%)
        public static (decimal bidNotional, decimal askNotional) DepthNotionalWithinBand(OrderBookSnapshot ob, decimal bandPct)
        {
            var mid = (ob.BestBid + ob.BestAsk) / 2m;
            var lo = mid * (1m - bandPct);
            var hi = mid * (1m + bandPct);

            decimal bidNotional = 0m, askNotional = 0m;

            // Bids: include levels with price >= lo (and <= mid by definition)
            foreach (var lv in ob.Bids)
            {
                if (lv.Price < lo) break;
                bidNotional += lv.Price * lv.Qty;
            }
            // Asks: include levels with price <= hi
            foreach (var lv in ob.Asks)
            {
                if (lv.Price > hi) break;
                askNotional += lv.Price * lv.Qty;
            }
            return (bidNotional, askNotional);
        }

        // Depth ratio: (bidNotional - askNotional) / (bidNotional + askNotional)  -> -1..+1
        public static decimal? DepthImbalance(decimal bidNotional, decimal askNotional)
        {
            var den = bidNotional + askNotional;
            if (den == 0m) return null;
            return (bidNotional - askNotional) / den;
        }

        // Estimate slippage (price impact) for a market order of size 'qtyBase'.
        // Returns averageFillPrice and impactPct vs mid (positive = worse for taker).
        public static (decimal? avgFillPrice, decimal? impactPct) EstimateSlippage(
            OrderSide side, decimal qtyBase, OrderBookSnapshot ob)
        {
            if (qtyBase <= 0m) return (null, null);

            var (levels, bestOpp) = side == OrderSide.Buy
                ? (ob.Asks, ob.BestAsk)
                : (ob.Bids, ob.BestBid);

            decimal remaining = qtyBase;
            decimal cost = 0m; // quote spent/received
            foreach (var lv in levels)
            {
                if (remaining <= 0m) break;
                var take = lv.Qty >= remaining ? remaining : lv.Qty;
                cost += lv.Price * take;
                remaining -= take;
            }
            if (remaining > 0m) return (null, null); // insufficient depth

            var avg = cost / qtyBase;
            var mid = (ob.BestBid + ob.BestAsk) / 2m;
            var impact = mid == 0m ? (decimal?)null :
                         (side == OrderSide.Buy ? (avg - mid) / mid : (mid - avg) / mid);
            return (avg, impact);
        }

        public enum OrderSide { Buy, Sell }

        // Liquidity Score (0..1): simple composite using spread, depth band, and impact.
        // You provide weights to fit your taste. Higher is better.
        public static decimal? LiquidityScore(
            OrderBookSnapshot ob,
            decimal bandPct,
            decimal testQtyBase,
            decimal wSpread = 0.4m, decimal wDepth = 0.3m, decimal wImpact = 0.3m)
        {
            var spread = ComputeSpread(ob.BestBid, ob.BestAsk);
            var (bidNot, askNot) = DepthNotionalWithinBand(ob, bandPct);
            var depthDen = bidNot + askNot;

            // Normalize parts into 0..1
            // SpreadScore: smaller spread -> closer to 1. Use a soft cap with bandPct * mid.
            decimal? spreadScore = null;
            if (spread.SpreadPct.HasValue)
            {
                var cap = bandPct; // reference bandwidth
                var s = spread.SpreadPct.Value;
                if (s <= 0m) spreadScore = 1m;
                else
                {
                    var t = s / cap;            // 0..inf
                    var val = 1m / (1m + t);    // 1..0
                    spreadScore = val;
                }
            }

            // DepthScore: more notional within band -> closer to 1. Normalize vs testQtyBase * mid (one-take worth)
            decimal? depthScore = null;
            var mid = spread.Mid;
            var refNot = testQtyBase * mid;     // one test order worth of notional
            if (refNot > 0m)
            {
                var t = depthDen / refNot;      // 0..inf
                depthScore = 1m - (1m / (1m + t)); // 0..1, increasing
            }

            // ImpactScore: smaller impact -> closer to 1 (buy&sell average)
            decimal? impactScore = null;
            var buy = EstimateSlippage(OrderSide.Buy, testQtyBase, ob);
            var sell = EstimateSlippage(OrderSide.Sell, testQtyBase, ob);
            if (buy.impactPct.HasValue && sell.impactPct.HasValue)
            {
                var imp = (buy.impactPct.Value + sell.impactPct.Value) / 2m; // >=0
                var cap = bandPct; // reference
                var t = imp / cap;  // 0..inf
                impactScore = 1m / (1m + t); // 1..0
            }

            // Combine (if any nulls, reduce sum of weights accordingly)
            decimal sumW = 0m, acc = 0m;
            if (spreadScore.HasValue) { sumW += wSpread; acc += wSpread * spreadScore.Value; }
            if (depthScore.HasValue) { sumW += wDepth; acc += wDepth * depthScore.Value; }
            if (impactScore.HasValue) { sumW += wImpact; acc += wImpact * impactScore.Value; }

            if (sumW == 0m) return null;
            return acc / sumW;
        }

        #endregion

        #region ===== Volume Profile (POC/VAH/VAL) – Lite (optional) =====
        // Simple fixed-bin volume profile over a window of bars (close, volume). No doubles used.
        public readonly record struct VolumeProfilePoint(decimal Price, decimal Vol); // bucket center & total vol

        public static List<VolumeProfilePoint> VolumeProfileLite(
            IReadOnlyList<decimal> close, IReadOnlyList<decimal> volume,
            int startIndex, int endIndex, int bins)
        {
            int n = close.Count;
            if (volume.Count != n) throw new ArgumentException("Input length mismatch");
            if (n == 0 || bins <= 0) return new List<VolumeProfilePoint>();

            if (startIndex < 0) startIndex = 0;
            if (endIndex >= n) endIndex = n - 1;
            if (startIndex > endIndex) return new List<VolumeProfilePoint>();

            decimal lo = close[startIndex], hi = close[startIndex];
            for (int i = startIndex + 1; i <= endIndex; i++)
            {
                if (close[i] < lo) lo = close[i];
                if (close[i] > hi) hi = close[i];
            }
            if (hi == lo) hi = lo + 1m; // avoid zero width

            var buckets = new decimal[bins];
            var centers = new decimal[bins];
            var width = (hi - lo) / bins;

            for (int b = 0; b < bins; b++)
                centers[b] = lo + (b + 0.5m) * width;

            for (int i = startIndex; i <= endIndex; i++)
            {
                var idxDec = (close[i] - lo) / width;
                int b = (int)decimal.Truncate(idxDec);
                if (b < 0) b = 0;
                if (b >= bins) b = bins - 1;
                buckets[b] += volume[i];
            }

            var result = new List<VolumeProfilePoint>(bins);
            for (int b = 0; b < bins; b++)
                result.Add(new VolumeProfilePoint(centers[b], buckets[b]));
            return result;
        }
        #endregion
    }
}
