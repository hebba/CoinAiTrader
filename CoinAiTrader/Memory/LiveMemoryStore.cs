using CoinAiTrade.TopCoinSync.Clients; // DepthSnapshot, AggTrade 참조
using System.Collections.Concurrent;
using System.Collections.Generic;
using static CoinAiTrade.TopCoinSync.Clients.BinanceMarketDataClient;

namespace CoinAiTrade.Live.Memory
{
    /// <summary>
    /// 선정된 코인의 TF별 Klines를 메모리에만 보관 (DB 없음)
    /// </summary>
    public sealed class LiveMemoryStore
    {
        public static LiveMemoryStore Instance { get; } = new LiveMemoryStore();

        // symbol -> interval -> list of candles
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, List<KlineCandle>>> _klines
            = new(StringComparer.OrdinalIgnoreCase);

        // 보유 플래그(간단한 활성 집합)
        private readonly ConcurrentDictionary<string, bool> _active
            = new(StringComparer.OrdinalIgnoreCase);

        // symbol -> depth snapshot
        private readonly ConcurrentDictionary<string, DepthSnapshot> _depth
            = new(StringComparer.OrdinalIgnoreCase);

        // symbol -> recent agg trades
        private readonly ConcurrentDictionary<string, List<AggTrade>> _aggTrades
            = new(StringComparer.OrdinalIgnoreCase);

        public void SetDepth(string symbol, DepthSnapshot snapshot)
            => _depth[symbol] = snapshot;

        public DepthSnapshot? GetDepth(string symbol)
            => _depth.TryGetValue(symbol, out var s) ? s : null;

        public void SetAggTrades(string symbol, List<AggTrade> trades)
            => _aggTrades[symbol] = trades;

        public List<AggTrade>? GetAggTrades(string symbol)
            => _aggTrades.TryGetValue(symbol, out var t) ? t : null;

        public void DropSymbol(string symbol)
        {
            _klines.TryRemove(symbol, out _);
            _depth.TryRemove(symbol, out _);       // ← 추가
            _aggTrades.TryRemove(symbol, out _);   // ← 추가
            _active.TryRemove(symbol, out _);
        }



        private LiveMemoryStore() { }

        public IEnumerable<string> GetAllSymbols() => _active.Keys;

        public void MarkActive(string symbol) => _active[symbol] = true;

        public void SetKlines(string symbol, string interval, List<KlineCandle> list)
        {
            var byInterval = _klines.GetOrAdd(symbol,
                _ => new ConcurrentDictionary<string, List<KlineCandle>>(StringComparer.OrdinalIgnoreCase));
            byInterval[interval] = list;
        }

        public IReadOnlyDictionary<string, List<KlineCandle>>? GetKlinesByInterval(string symbol)
            => _klines.TryGetValue(symbol, out var d) ? d : null;

        // 진행중 바 캐시 (symbol->interval->openTimeMs)
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, long>> _klineWorkingKey
            = new(StringComparer.OrdinalIgnoreCase);

        // 오더북 상태(심볼별 lastUpdateId)
        private readonly ConcurrentDictionary<string, long> _obLastId
            = new(StringComparer.OrdinalIgnoreCase);

        // ---- KLINE WS 반영 ----
        public void ApplyKlineUpdate(string symbol, string interval, long openTimeMs, bool isClosed,
            decimal o, decimal h, decimal l, decimal c, decimal v)
        {
            var byInterval = _klines.GetOrAdd(symbol,
                _ => new ConcurrentDictionary<string, List<KlineCandle>>(StringComparer.OrdinalIgnoreCase));

            var list = byInterval.GetOrAdd(interval, _ => new List<KlineCandle>());
            // 진행중 키 보관
            var keyMap = _klineWorkingKey.GetOrAdd(symbol,
                _ => new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase));
            keyMap[interval] = openTimeMs;

            var idx = list.FindIndex(x => x.OpenTimeMs == openTimeMs);
            if (idx < 0)
            {
                list.Add(new KlineCandle
                {
                    Symbol = symbol,
                    Interval = interval,
                    OpenTimeMs = openTimeMs,
                    CloseTimeMs = openTimeMs,
                    Open = o,
                    High = h,
                    Low = l,
                    Close = c,
                    Volume = v
                });
            }
            else
            {
                var k = list[idx];
                list[idx] = new KlineCandle
                {
                    Symbol = symbol,
                    Interval = interval,
                    OpenTimeMs = k.OpenTimeMs,
                    CloseTimeMs = k.CloseTimeMs,
                    Open = o,
                    High = Math.Max(h, k.High),
                    Low = Math.Min(l, k.Low),
                    Close = c,
                    Volume = v
                };
            }

            if (isClosed)
            {
                // 닫힘바 확정: CloseTime 업데이트
                var at = list.FindIndex(x => x.OpenTimeMs == openTimeMs);
                if (at >= 0)
                {
                    var k = list[at];
                    list[at] = new KlineCandle
                    {
                        Symbol = symbol,
                        Interval = interval,
                        OpenTimeMs = k.OpenTimeMs,
                        CloseTimeMs = openTimeMs,
                        Open = k.Open,
                        High = k.High,
                        Low = k.Low,
                        Close = k.Close,
                        Volume = k.Volume
                    };
                }
            }
        }

        // ---- DEPTH 델타 적용 (연속성 체크 with pu/U/u) ----
        public bool TryApplyDepthDelta(string symbol, long pu, long U, long u, List<OrderLevel> bids, List<OrderLevel> asks)
        {
            if (!_obLastId.TryGetValue(symbol, out var last))
                return false; // 스냅샷 선행 필요

            // Futures depthUpdate에는 pu가 제공됨 → pu == lastUpdateId 여야 연속
            if (pu != last) return false;

            // 간단히 스냅샷 리스트를 덮어쓰기식으로 운용(상위 N레벨만)
            if (_depth.TryGetValue(symbol, out var ss))
            {
                // 기존 레벨을 딕셔너리로
                var mapB = ss.Bids.ToDictionary(x => x.Price);
                var mapA = ss.Asks.ToDictionary(x => x.Price);

                foreach (var b in bids)
                {
                    if (b.Quantity <= 0m) mapB.Remove(b.Price);
                    else mapB[b.Price] = b;
                }
                foreach (var a in asks)
                {
                    if (a.Quantity <= 0m) mapA.Remove(a.Price);
                    else mapA[a.Price] = a;
                }

                ss = new DepthSnapshot
                {
                    Symbol = ss.Symbol,
                    LastUpdateId = u, // 업데이트 후 u로 전진
                    Bids = mapB.Values.OrderByDescending(x => x.Price).Take(ss.Bids.Count).ToList(),
                    Asks = mapA.Values.OrderBy(x => x.Price).Take(ss.Asks.Count).ToList()
                };
                _depth[symbol] = ss;
                _obLastId[symbol] = u;
                return true;
            }
            return false;
        }

        public void ResetDepthBySnapshot(string symbol, DepthSnapshot snap)
        {
            _depth[symbol] = snap;
            _obLastId[symbol] = snap.LastUpdateId;
        }

    }

    // DTO: 모든 수치 decimal, 시간은 ms epoch(long) 고정
    public sealed class KlineCandle
    {
        public string Symbol { get; init; } = "";
        public string Interval { get; init; } = "";
        public long OpenTimeMs { get; init; }
        public long CloseTimeMs { get; init; }
        public decimal Open { get; init; }
        public decimal High { get; init; }
        public decimal Low { get; init; }
        public decimal Close { get; init; }
        public decimal Volume { get; init; }
    }
}
