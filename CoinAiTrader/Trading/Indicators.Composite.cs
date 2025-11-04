using System;
using System.Collections.Generic;

namespace CoinAiTrader.Trading.Indicators
{
    public static class Composite
    {
        #region ===== Helpers =====

        private static decimal Abs(decimal x) => x < 0m ? -x : x;

        private static decimal Clamp01(decimal x)
            => x < 0m ? 0m : (x > 1m ? 1m : x);

        private static decimal Clamp(decimal x, decimal lo, decimal hi)
        {
            if (lo > hi) (lo, hi) = (hi, lo);
            return x < lo ? lo : (x > hi ? hi : x);
        }

        // Normalize signed value v to [-1..+1] by symmetric cap (cap > 0)
        private static decimal NormalizeSigned(decimal v, decimal cap)
        {
            if (cap <= 0m) return 0m;
            var r = v / cap;
            if (r < -1m) r = -1m;
            if (r > 1m) r = 1m;
            return r;
        }

        // Weighted mean of nullable decimals in [0..1]; ignore nulls.
        private static decimal? WeightedMean01((decimal? val, decimal w)[] items)
        {
            decimal wsum = 0m, acc = 0m;
            foreach (var (val, w) in items)
            {
                if (!val.HasValue || w <= 0m) continue;
                acc += Clamp01(val.Value) * w;
                wsum += w;
            }
            if (wsum == 0m) return null;
            return acc / wsum;
        }

        // Directional combiner: inputs are in [-1..+1]; output also [-1..+1].
        private static decimal? WeightedMeanSigned((decimal? val, decimal w)[] items)
        {
            decimal wsum = 0m, acc = 0m;
            foreach (var (val, w) in items)
            {
                if (!val.HasValue || w <= 0m) continue;
                var v = val.Value;
                if (v < -1m) v = -1m;
                if (v > 1m) v = 1m;
                acc += v * w;
                wsum += w;
            }
            if (wsum == 0m) return null;
            var outv = acc / wsum;
            return outv < -1m ? -1m : (outv > 1m ? 1m : outv);
        }

        // Convert signed [-1..+1] to [0..1]
        private static decimal SignedTo01(decimal x) => 0.5m + 0.5m * Clamp(x, -1m, 1m);

        // Convert 0..100 to 0..1
        private static decimal? To01_100(decimal? x) => x.HasValue ? Clamp01(x.Value / 100m) : (decimal?)null;

        // Safely get min common length of series
        private static int MinLen(params int[] lens)
        {
            if (lens.Length == 0) return 0;
            int m = int.MaxValue;
            foreach (var L in lens) if (L < m) m = L;
            return m == int.MaxValue ? 0 : (m < 0 ? 0 : m);
        }

        #endregion

        #region ===== TrendScore (directional 0..1) =====
        // Inputs:
        //  - macdHist: MACD histogram (decimal?) — directional
        //  - adx: ADX 0..100 (decimal?) — strength only (no direction)
        //  - emaSlope: Linear regression slope (or EMA slope 등) — directional
        // Normalization:
        //  - macdHist, emaSlope -> signed in [-1..+1] via caps
        //  - adx -> strength in [0..1] via adx/50 (cap at 1)
        // Output:
        //  - Score in 0..1 ( >0.5 = bullish, <0.5 = bearish )
        public static List<decimal?> TrendScore(
            IReadOnlyList<decimal?> macdHist, IReadOnlyList<decimal?> adx, IReadOnlyList<decimal?> emaSlope,
            decimal macdCap = 0.005m, decimal slopeCap = 0.002m,
            decimal wDirMacd = 0.5m, decimal wDirSlope = 0.5m, decimal wStrengthAdx = 1.0m)
        {
            int n = MinLen(macdHist.Count, adx.Count, emaSlope.Count);
            var res = new List<decimal?>(new decimal?[n]);
            for (int i = 0; i < n; i++)
            {
                decimal? dirMacd = macdHist[i].HasValue ? NormalizeSigned(macdHist[i]!.Value, macdCap) : (decimal?)null;
                decimal? dirSlope = emaSlope[i].HasValue ? NormalizeSigned(emaSlope[i]!.Value, slopeCap) : (decimal?)null;

                var dir = WeightedMeanSigned(new[] { (dirMacd, wDirMacd), (dirSlope, wDirSlope) });
                var strength = adx[i].HasValue ? Clamp01(adx[i]!.Value / 50m) : (decimal?)null; // ADX 50≈강한 추세

                if (!dir.HasValue && !strength.HasValue) { res[i] = null; continue; }

                // If one missing, assume neutral half
                var dir01 = dir.HasValue ? SignedTo01(dir.Value) : 0.5m;
                var str01 = strength ?? 0.5m;

                // Combine: push toward extremes with strength weight
                var score = 0.5m + (dir01 - 0.5m) * Clamp01(str01 * wStrengthAdx);
                res[i] = Clamp01(score);
            }
            return res;
        }
        #endregion

        #region ===== VolatilityScore (0..1) =====
        // Inputs (provide any you have; others can be null-filled lists with same length):
        //  - atrPercentile: ATRPercentile (0..1)
        //  - bbWidth: Bollinger width normalized by middle (approx 0..N) -> scaled by widthCap
        //  - rangeWidth: Donchian-based width normalized by middle
        // Output: 0..1 (높을수록 변동성 큼)
        public static List<decimal?> VolatilityScore(
            IReadOnlyList<decimal?> atrPercentile, IReadOnlyList<decimal?> bbWidth, IReadOnlyList<decimal?> rangeWidth,
            decimal widthCap = 0.05m, decimal wAtr = 0.5m, decimal wBBW = 0.3m, decimal wRangeW = 0.2m)
        {
            int n = MinLen(atrPercentile.Count, bbWidth.Count, rangeWidth.Count);
            var res = new List<decimal?>(new decimal?[n]);
            for (int i = 0; i < n; i++)
            {
                decimal? sAtr = atrPercentile[i]; // already 0..1
                decimal? sBBW = bbWidth[i].HasValue ? Clamp01(bbWidth[i]!.Value / widthCap) : (decimal?)null;
                decimal? sRng = rangeWidth[i].HasValue ? Clamp01(rangeWidth[i]!.Value / widthCap) : (decimal?)null;

                var score = WeightedMean01(new[] { (sAtr, wAtr), (sBBW, wBBW), (sRng, wRangeW) });
                res[i] = score.HasValue ? Clamp01(score.Value) : (decimal?)null;
            }
            return res;
        }
        #endregion

        #region ===== MomentumScore (directional 0..1) =====
        // Inputs:
        //  - rsi: 0..100
        //  - stochK: 0..100
        //  - tsi: roughly -100..+100 (or -x..+x). Use tsiCap to normalize.
        // Output: 0..1 ( >0.5 강세 모멘텀 )
        public static List<decimal?> MomentumScore(
            IReadOnlyList<decimal?> rsi, IReadOnlyList<decimal?> stochK, IReadOnlyList<decimal?> tsi,
            decimal tsiCap = 50m, decimal wRsi = 0.4m, decimal wStoch = 0.3m, decimal wTsi = 0.3m)
        {
            int n = MinLen(rsi.Count, stochK.Count, tsi.Count);
            var res = new List<decimal?>(new decimal?[n]);
            for (int i = 0; i < n; i++)
            {
                decimal? rsi01 = To01_100(rsi[i]);
                decimal? stoch01 = To01_100(stochK[i]);

                decimal? tsiSigned = tsi[i].HasValue ? NormalizeSigned(tsi[i]!.Value, tsiCap) : (decimal?)null;
                decimal? tsi01 = tsiSigned.HasValue ? SignedTo01(tsiSigned.Value) : (decimal?)null;

                var score = WeightedMean01(new[] { (rsi01, wRsi), (stoch01, wStoch), (tsi01, wTsi) });
                res[i] = score.HasValue ? Clamp01(score.Value) : (decimal?)null;
            }
            return res;
        }
        #endregion

        #region ===== LiquidityScoreSeries (0..1) =====
        // If you have per-bar snapshot LiquidityScore from Flow.LiquidityScore(...), pipe it here.
        // Otherwise, you can approximate with spreadPct & depth proxies mapped to 0..1.
        public static List<decimal?> LiquidityScoreSeries(IReadOnlyList<decimal?> score)
        {
            var res = new List<decimal?>(score.Count);
            for (int i = 0; i < score.Count; i++)
                res.Add(score[i].HasValue ? Clamp01(score[i]!.Value) : (decimal?)null);
            return res;
        }
        #endregion

        #region ===== RiskFactor (0..1) =====
        // Higher = 위험 높음. 기본적으로 변동성↑, 유동성↓일 때 커짐.
        // RF = clamp01( volScore * (1 - liqScore) ) ^ gamma  (gamma>=1로 볼록화)
        public static List<decimal?> RiskFactor(
            IReadOnlyList<decimal?> volScore, IReadOnlyList<decimal?> liqScore, decimal gamma = 1.0m)
        {
            int n = MinLen(volScore.Count, liqScore.Count);
            var res = new List<decimal?>(new decimal?[n]);
            if (gamma <= 0m) gamma = 1m;

            for (int i = 0; i < n; i++)
            {
                if (!volScore[i].HasValue || !liqScore[i].HasValue) { res[i] = null; continue; }
                var v = Clamp01(volScore[i]!.Value);
                var l = Clamp01(liqScore[i]!.Value);
                var rf = Clamp01(v * (1m - l));

                // pow with decimal: repeated multiply (gamma integer) or exp(log) 필요.
                // gamma가 정수 아니라면 근사치로 n회 sqrt 반복 등 필요하지만, 기본 1.0 사용 권장.
                if (gamma > 1m)
                {
                    // 소수 gamma 지원 없이 정수만 처리 (optional)
                    var gInt = (int)decimal.Truncate(gamma);
                    if (gInt < 1) gInt = 1;
                    decimal acc = 1m;
                    for (int k = 0; k < gInt; k++) acc *= rf;
                    rf = acc;
                }
                res[i] = rf;
            }
            return res;
        }
        #endregion

        #region ===== Market Regime Classifier =====
        public enum MarketRegime
        {
            Unknown = 0,
            Range,          // 변동성 낮고 방향성 약함
            Uptrend,        // 방향성 ↑, 강도 충분
            Downtrend,      // 방향성 ↓, 강도 충분
            Volatile,       // 변동성 매우 높음 (방향 불확실)
            BreakoutUp,     // 변동성↑ + 강한 상방 방향
            BreakoutDown    // 변동성↑ + 강한 하방 방향
        }

        public readonly record struct RegimePoint(MarketRegime Regime, decimal? TrendScore, decimal? VolScore, decimal? MomScore);

        // Classify per bar using thresholds on composite scores.
        // thresh:
        //  - tStrong: trendScore deviates from 0.5 by >= tStrong => 강한 방향성
        //  - tWeak:   trendScore deviates by < tWeak           => 약한 방향 (거의 중립)
        //  - vHigh:   volScore >= vHigh => 높은 변동성
        //  - vLow:    volScore <= vLow  => 낮은 변동성
        public static List<RegimePoint> ClassifyRegime(
            IReadOnlyList<decimal?> trendScore, IReadOnlyList<decimal?> volScore, IReadOnlyList<decimal?> momScore,
            decimal tStrong = 0.15m, decimal tWeak = 0.05m, decimal vHigh = 0.70m, decimal vLow = 0.30m)
        {
            int n = MinLen(trendScore.Count, volScore.Count, momScore.Count);
            var res = new List<RegimePoint>(new RegimePoint[n]);

            for (int i = 0; i < n; i++)
            {
                var ts = trendScore[i];
                var vs = volScore[i];
                var ms = momScore[i];

                if (!ts.HasValue || !vs.HasValue)
                {
                    res[i] = new RegimePoint(MarketRegime.Unknown, ts, vs, ms);
                    continue;
                }

                var d = ts.Value - 0.5m; // 방향성 편차
                var ad = Abs(d);

                MarketRegime r;
                if (vs.Value >= vHigh)
                {
                    if (ad >= tStrong)
                        r = d > 0m ? MarketRegime.BreakoutUp : MarketRegime.BreakoutDown;
                    else
                        r = MarketRegime.Volatile;
                }
                else if (vs.Value <= vLow)
                {
                    if (ad <= tWeak)
                        r = MarketRegime.Range;
                    else
                        r = d > 0m ? MarketRegime.Uptrend : MarketRegime.Downtrend;
                }
                else
                {
                    // 중간 변동성: 모멘텀에 약간 가중
                    if (ad >= tStrong)
                        r = d > 0m ? MarketRegime.Uptrend : MarketRegime.Downtrend;
                    else if (ms.HasValue && (Abs(ms.Value - 0.5m) >= tStrong))
                        r = (ms.Value > 0.5m) ? MarketRegime.Uptrend : MarketRegime.Downtrend;
                    else
                        r = MarketRegime.Range;
                }

                res[i] = new RegimePoint(r, ts, vs, ms);
            }
            return res;
        }
        #endregion
    }
}
