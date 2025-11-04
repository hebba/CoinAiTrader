using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics; // ← (선택) 중복 로깅용
using CoinAiTrade.TopCoinSync.Clients;
using CoinAiTrade.TopCoinSync.Models;

namespace CoinAiTrade.TopCoinSync.Services
{
    public sealed class TopCoinSyncService
    {
        private readonly TopCoinsRepository _repo;   // ← 필드 추가

        public TopCoinSyncService(TopCoinsRepository repo)
        {
            _repo = repo ?? throw new ArgumentNullException(nameof(repo));
        }

        // ====== 공개 진입점 ======
        public async Task<int> RunAsync(CancellationToken ct = default)
        {
            var version = GetKstListVersion(); // KST yyyyMMddHH (long)
            // 1) 원본 수집
            using var cg = new CgClient();
            using var bn = new BinanceClient();

            var cgList = await cg.GetTopMarketsAsync(250, ct).ConfigureAwait(false);
            var exInfo = await bn.GetExchangeInfoAsync(ct).ConfigureAwait(false);

            // 2) Binance: TRADING & USDT 페어만
            var tradingUsdt = exInfo.Symbols
                .Where(s => s.Status?.Equals("TRADING", StringComparison.OrdinalIgnoreCase) == true)
                .Where(s => string.Equals(s.QuoteAsset, "USDT", StringComparison.OrdinalIgnoreCase))
                .Where(s => !IsLeverageOrIndexToken(s.Symbol))   // e.g., BULL/BEAR/UP/DOWN/3L/3S
                .ToList();

            // base -> 대표 pair 선택(USDT만이라 보통 1개)
            var baseToPair = tradingUsdt
                .GroupBy(s => (s.BaseAsset ?? "").ToUpperInvariant())
                .ToDictionary(g => g.Key, g =>
                {
                    // 대표 페어: 동일 BaseAsset에서는 대개 1개. 혹시 다중이면 알파벳순 고정.
                    var best = g.OrderBy(x => x.Symbol).First();
                    return new { best.BaseAsset, best.QuoteAsset, best.Symbol, best.Status };
                });

            // 3) CG와 교차: symbol(base) 매칭 (대문자 비교)
            var mapped = new List<TopCoinRow>(120);
            foreach (var item in cgList)
            {
                if (item.MarketCapRank is null || item.MarketCapRank <= 0) continue;
                var cgSymbol = (item.Symbol ?? "").Trim();
                if (string.IsNullOrWhiteSpace(cgSymbol)) continue;

                var baseSymbol = cgSymbol.ToUpperInvariant();
                if (!baseToPair.TryGetValue(baseSymbol, out var pair)) continue;

                // 최종 레코드 구성
                mapped.Add(new TopCoinRow
                {
                    ListVersion = version,
                    CgRank = item.MarketCapRank,
                    Symbol = baseSymbol,
                    BaseAsset = pair.BaseAsset ?? baseSymbol,
                    QuoteAsset = "USDT",
                    Pair = pair.Symbol ?? (baseSymbol + "USDT"),
                    Name = item.Name ?? baseSymbol,
                    MarketCapUSD = item.MarketCap,
                    Volume24hUSD = item.TotalVolume,
                    Change24hPct = item.Change24h,
                    ListedBinance = true,
                    Status = pair.Status ?? "TRADING",
                    Source = "CG+BINANCE"
                });
            }

            // 🔧 (추가) Pair 기준 중복 제거: 동일 Pair가 여러 번 나오면 시총 큰 것, 다음으론 CGRank 좋은 것 우선
            //      → UX_RuleTopCoins_Pair(고유) 위반 방지
            // (선택) 중복 로깅
            var dupPairs = mapped.GroupBy(x => x.Pair).Where(g => g.Count() > 1).ToList();
            foreach (var g in dupPairs)
            {
                Debug.WriteLine($"[TopCoinSync] duplicate pair {g.Key}: " +
                    string.Join(", ", g.Select(x => $"{x.Symbol}(cap={x.MarketCapUSD}, rank={x.CgRank})")));
            }

            var deduped = mapped
                .GroupBy(x => x.Pair)
                .Select(g => g
                    .OrderByDescending(x => x.MarketCapUSD ?? 0m) // 1순위: 시총 큰 것
                    .ThenBy(x => x.CgRank ?? int.MaxValue)        // 2순위: CGRank 좋은 것(숫자 낮음)
                    .First())
                .ToList();

            // 4) 시총 내림차순 → Top 100  (※ mapped 대신 deduped 사용)
            var top100 = deduped
                .Where(x => x.MarketCapUSD.HasValue && x.MarketCapUSD.Value > 0)
                .OrderByDescending(x => x.MarketCapUSD!.Value)
                .Take(100)
                .ToList();

            // Rank 채우기
            for (int i = 0; i < top100.Count; i++)
                top100[i].Rank = i + 1;

            // 검증: 최소 커버리지 보장(예: 70개 이하이면 실패로 간주)
            if (top100.Count < 70)
                throw new InvalidOperationException($"교집합 결과가 비정상적으로 적습니다. (count={top100.Count})");

            // 5) 저장
            await _repo.ReplaceCurrentWithAsync(version, top100, ct).ConfigureAwait(false);

            return top100.Count;
        }

        // ====== 도우미 ======
        private static long GetKstListVersion()
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Seoul");
            var nowKst = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);
            // yyyyMMddHH -> long
            return long.Parse(nowKst.ToString("yyyyMMddHH"));
        }

        private static readonly Regex LeveragePattern = new Regex("(UP|DOWN|BULL|BEAR|\\d+L|\\d+S)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static bool IsLeverageOrIndexToken(string? symbol)
        {
            if (string.IsNullOrEmpty(symbol)) return false;
            // 일부 거래쌍 네이밍이 예외적일 수 있으니 보수적으로 후방 매칭
            return LeveragePattern.IsMatch(symbol);
        }
    }
}
