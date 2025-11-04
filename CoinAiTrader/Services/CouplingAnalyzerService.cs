using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using CoinAiTrade.Services;
using CoinAiTrade.TopCoinSync.Clients;
using CoinAiTrade.TopCoinSync.Models;

namespace CoinAiTrade.TopCoinSync.Services
{
    public sealed class CouplingAnalyzerService
    {
        private readonly CouplingRepository _repo;
        private readonly string _interval;
        private readonly int _lookbackHours;
        private readonly double _thrCoupled;
        private readonly double _thrDecoupled;
        private readonly int _cacheMaxPoints;

        public CouplingAnalyzerService(CouplingRepository repo)
        {
            _repo = repo;
            var cfg = ConfigLoader.Config;
            var c = cfg.GetSection("Coupling");
            _interval = c.GetValue<string>("Interval", "1h");
            _lookbackHours = c.GetValue<int>("LookbackHours", 24);
            _thrCoupled = c.GetValue<double>("CorrCoupled", 0.60);
            _thrDecoupled = c.GetValue<double>("CorrDecoupled", -0.60);
            _cacheMaxPoints = cfg.GetValue<int>("KlinesCache:MaxPoints", _lookbackHours + 6);
        }

        public async Task<int> RunAsync(long listVersion, IEnumerable<TopCoinRow> topRows, CancellationToken ct = default)
        {
            var list = topRows.ToList();
            if (list.Count == 0) return 0;

            // 캐시/마켓 데이터 클라이언트
            var cache = new KlinesRepository();
            using var md = new BinanceMarketDataClient();

            // 1) BTCUSDT 캐시 확보 (최초 24h 백필, 이후 1h 증분)
            await EnsureCacheAsync(cache, md, "BTCUSDT", _interval, _lookbackHours, ct);

            // 2) 각 Pair 캐시 확보(동일 규칙)
            foreach (var row in list)
                await EnsureCacheAsync(cache, md, row.Pair, _interval, _lookbackHours, ct);

            // 3) 시계열 로드
            var (btcCloses, btcQV) = await cache.LoadSeriesAsync("BTCUSDT", _interval, _lookbackHours + 1, ct).ConfigureAwait(false);
            if (btcCloses.Length < 2) throw new InvalidOperationException("BTC klines insufficient.");
            var btcRet = ToLogReturns(btcCloses);

            var results = new List<(string Pair, string Symbol, string WindowLabel, int Samples, decimal? Corr, decimal? Vol, decimal? Liquidity, string Category)>(list.Count);
            var windowLabel = $"{_interval} x {_lookbackHours}";

            foreach (var row in list)
            {
                try
                {
                    var (closes, qv) = await cache.LoadSeriesAsync(row.Pair, _interval, _lookbackHours + 1, ct).ConfigureAwait(false);
                    if (closes.Length < 2) continue;
                    var ret = ToLogReturns(closes);
                    int n = Math.Min(btcRet.Length, ret.Length);
                    if (n < 10) continue;

                    var a = btcRet[^n..];
                    var b = ret[^n..];

                    var corr = Pearson(a, b);
                    var vol = StdDev(b);
                    decimal? liq = qv.Length > 0 ? (decimal?)qv.Sum() : null;

                    string category = "NEUTRAL";
                    if (corr.HasValue)
                    {
                        if (corr.Value >= (decimal)_thrCoupled) category = "COUPLED";
                        else if (corr.Value <= (decimal)_thrDecoupled) category = "DECOUPLED";
                    }

                    results.Add((row.Pair, row.Symbol, windowLabel, n, corr, (decimal?)vol, liq, category));
                }
                catch
                {
                    // 개별 실패는 스킵
                }
            }

            await _repo.UpsertScoresAsync(listVersion, results, ct).ConfigureAwait(false);
            return results.Count;
        }

        private static async Task EnsureCacheAsync(KlinesRepository cache, BinanceMarketDataClient md, string pair, string interval, int lookbackHours, CancellationToken ct)
        {
            // 마지막 OpenTime 체크
            var last = await cache.GetLastOpenTimeAsync(pair, interval, ct).ConfigureAwait(false);
            if (last == null)
            {
                // 최초: lookbackHours + 1개 정도 가져오면 충분 (1h 기준)
                var (cl, qv, ots) = await md.GetKlinesAsync(pair, interval, lookbackHours + 2, ct).ConfigureAwait(false);
                await cache.UpsertAsync(pair, interval, ots, cl, qv, ct).ConfigureAwait(false);
            }
            else
            {
                // 증분: last+1 부터 현재까지
                var (cl, qv, ots) = await md.GetKlinesSinceAsync(pair, interval, last.Value + 1, ct).ConfigureAwait(false);
                if (ots.Count > 0)
                    await cache.UpsertAsync(pair, interval, ots, cl, qv, ct).ConfigureAwait(false);
            }

            // 오래된 봉 정리
            var maxKeep = Math.Max(lookbackHours + 2, ConfigLoader.Config.GetValue<int>("KlinesCache:MaxPoints", lookbackHours + 6));
            await cache.PruneOldAsync(pair, interval, maxKeep, ct).ConfigureAwait(false);
        }

        // ===== 통계 유틸 (이전과 동일) =====
        private static decimal[] ToLogReturns(IReadOnlyList<decimal> closes)
        {
            var ret = new decimal[closes.Count - 1];
            for (int i = 1; i < closes.Count; i++)
            {
                var c0 = closes[i - 1] <= 0 ? 1m : closes[i - 1];
                ret[i - 1] = (decimal)Math.Log((double)(closes[i] / c0));
            }
            return ret;
        }

        private static decimal? Pearson(decimal[] x, decimal[] y)
        {
            int n = Math.Min(x.Length, y.Length);
            if (n < 2) return null;
            double sx = 0, sy = 0; for (int i = 0; i < n; i++) { sx += (double)x[i]; sy += (double)y[i]; }
            double mx = sx / n, my = sy / n;
            double num = 0, vx = 0, vy = 0;
            for (int i = 0; i < n; i++)
            {
                double dx = (double)x[i] - mx, dy = (double)y[i] - my;
                num += dx * dy; vx += dx * dx; vy += dy * dy;
            }
            if (vx <= 0 || vy <= 0) return null;
            double den = Math.Sqrt(vx * vy); if (den == 0) return null;
            return (decimal)(num / den);
        }

        private static double? StdDev(decimal[] x)
        {
            int n = x.Length; if (n < 2) return null;
            double s = 0; for (int i = 0; i < n; i++) s += (double)x[i];
            double m = s / n, v = 0;
            for (int i = 0; i < n; i++) { double d = (double)x[i] - m; v += d * d; }
            v /= (n - 1); return Math.Sqrt(v);
        }
    }
}
