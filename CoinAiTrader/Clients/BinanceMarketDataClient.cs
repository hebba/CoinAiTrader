using CoinAiTrader;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CoinAiTrade.TopCoinSync.Clients
{
    // ===== USD-M Futures exchangeInfo (심볼 리스트) =====
    public sealed class FuturesSymbolInfo
    {
        public string Symbol { get; init; } = "";
        public string Status { get; init; } = "";
        public string QuoteAsset { get; init; } = "";
        public string ContractType { get; init; } = "";
    }
    public sealed class BinanceMarketDataClient : IDisposable
    {
        private readonly HttpClient _http;
        private bool _disposed;
        public BinanceMarketDataClient(TimeSpan? timeout = null)
        {
            _http = new HttpClient
            {
                BaseAddress = new Uri("https://fapi.binance.com"),
                Timeout = timeout ?? TimeSpan.FromSeconds(20)
            };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("coinAiTrade/KlinesCache");
        }

        public async Task<HashSet<string>> GetUsdmPerpTradableSymbolsAsync(CancellationToken ct = default)
        {
            var url = $"fapi/v1/exchangeInfo";
            //if (Global.VERBOSE_LOG) Console.WriteLine($"[exchangeInfo] {_http.BaseAddress}{url}");

            using var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();
            await using var s = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(s, cancellationToken: ct).ConfigureAwait(false);

            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (doc.RootElement.TryGetProperty("symbols", out var arr))
            {
                foreach (var e in arr.EnumerateArray())
                {
                    var symbol = e.GetProperty("symbol").GetString() ?? "";
                    var status = e.GetProperty("status").GetString() ?? "";
                    var quoteAsset = e.GetProperty("quoteAsset").GetString() ?? "";
                    var contractType = e.GetProperty("contractType").GetString() ?? "";

                    // USD-M 선물 중 "USDT" 견적, PERPETUAL, TRADING 만 허용
                    if (!string.IsNullOrEmpty(symbol)
                        && status.Equals("TRADING", StringComparison.OrdinalIgnoreCase)
                        && quoteAsset.Equals("USDT", StringComparison.OrdinalIgnoreCase)
                        && contractType.Equals("PERPETUAL", StringComparison.OrdinalIgnoreCase))
                    {
                        set.Add(symbol);
                    }
                }
            }
            return set;
        }

        // limit 기반 조회 (기존)
        public async Task<(List<decimal> closes, List<decimal> quoteVolumes, List<long> openTimes)>
            GetKlinesAsync(string symbol, string interval, int limit, CancellationToken ct = default)
        {
            var url = $"fapi/v1/klines?symbol={symbol}&interval={interval}&limit={limit}";

            //if (Global.VERBOSE_LOG) Console.WriteLine($"[klines] {_http.BaseAddress}{url}");

            using var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();
            await using var s = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

            using var doc = await JsonDocument.ParseAsync(s, cancellationToken: ct).ConfigureAwait(false);
            return ParseKlines(doc);
        }

        // startTime 기반 증분 조회 (끝까지 자동 페이징)
        public async Task<(List<decimal> closes, List<decimal> quoteVolumes, List<long> openTimes)>
            GetKlinesSinceAsync(string symbol, string interval, long startTimeMs, CancellationToken ct = default)
        {
            var closes = new List<decimal>();
            var qv = new List<decimal>();
            var ots = new List<long>();

            long cursor = startTimeMs;
            while (!ct.IsCancellationRequested)
            {
                var url = $"fapi/v1/klines?symbol={symbol}&interval={interval}&startTime={cursor}&limit=1000";
                //if (Global.VERBOSE_LOG) Console.WriteLine($"[klines] {_http.BaseAddress}{url}");
                using var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
                res.EnsureSuccessStatusCode();
                await using var s = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(s, cancellationToken: ct).ConfigureAwait(false);

                var (cl2, q2, o2) = ParseKlines(doc);
                if (o2.Count == 0) break;

                closes.AddRange(cl2);
                qv.AddRange(q2);
                ots.AddRange(o2);

                // 다음 페이지 기준: 마지막 closeTime + 1ms
                cursor = o2[^1] + 1;
                if (cl2.Count < 1000) break; // 마지막 페이지
            }
            return (closes, qv, ots);
        }

        private static (List<decimal> closes, List<decimal> quoteVolumes, List<long> openTimes) ParseKlines(JsonDocument doc)
        {
            var closes = new List<decimal>();
            var qv = new List<decimal>();
            var ots = new List<long>();

            foreach (var k in doc.RootElement.EnumerateArray())
            {
                long openTime = k[0].GetInt64(); // ms epoch
                var closeStr = k[4].GetString();
                var qvStr = k[7].GetString();

                if (decimal.TryParse(closeStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var c) &&
                    decimal.TryParse(qvStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var q))
                {
                    ots.Add(openTime);
                    closes.Add(c);
                    qv.Add(q);
                }
            }
            return (closes, qv, ots);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _http.Dispose();
        }

        // ========== NEW: Depth Snapshot ==========
        public sealed class DepthSnapshot
        {
            public string Symbol { get; init; } = "";
            public long LastUpdateId { get; init; }
            public List<OrderLevel> Bids { get; init; } = new();
            public List<OrderLevel> Asks { get; init; } = new();
        }

        public sealed class OrderLevel
        {
            public decimal Price { get; init; }
            public decimal Quantity { get; init; }
        }

        public async Task<DepthSnapshot> GetDepthSnapshotAsync(string symbol, int limit, CancellationToken ct = default)
        {
            var url = $"fapi/v1/depth?symbol={symbol}&limit={limit}";
            //if (Global.VERBOSE_LOG) Console.WriteLine($"[depth] {_http.BaseAddress}{url}");
            using var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();
            await using var s = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(s, cancellationToken: ct).ConfigureAwait(false);

            long lastUpdateId = doc.RootElement.GetProperty("lastUpdateId").GetInt64();
            var bids = new List<OrderLevel>();
            var asks = new List<OrderLevel>();

            foreach (var b in doc.RootElement.GetProperty("bids").EnumerateArray())
            {
                // ["price","qty"]
                var price = decimal.Parse(b[0].GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture);
                var qty = decimal.Parse(b[1].GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture);
                if (qty > 0m) bids.Add(new OrderLevel { Price = price, Quantity = qty });
            }
            foreach (var a in doc.RootElement.GetProperty("asks").EnumerateArray())
            {
                var price = decimal.Parse(a[0].GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture);
                var qty = decimal.Parse(a[1].GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture);
                if (qty > 0m) asks.Add(new OrderLevel { Price = price, Quantity = qty });
            }

            return new DepthSnapshot
            {
                Symbol = symbol,
                LastUpdateId = lastUpdateId,
                Bids = bids,
                Asks = asks
            };
        }

        // ========== NEW: AggTrades ==========
        public sealed class AggTrade
        {
            public string Symbol { get; init; } = "";
            public long AggId { get; init; }          // a
            public decimal Price { get; init; }       // p
            public decimal Quantity { get; init; }    // q
            public long FirstTradeId { get; init; }   // f
            public long LastTradeId { get; init; }    // l
            public long TradeTimeMs { get; init; }    // T
            public bool IsBuyerMaker { get; init; }   // m
        }

        public async Task<List<AggTrade>> GetAggTradesAsync(string symbol, int limit, CancellationToken ct = default)
        {
            var url = $"fapi/v1/aggTrades?symbol={symbol}&limit={limit}";
            //if (Global.VERBOSE_LOG) Console.WriteLine($"[AggTrades] {_http.BaseAddress}{url}");
            using var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();
            await using var s = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(s, cancellationToken: ct).ConfigureAwait(false);

            var list = new List<AggTrade>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var price = decimal.Parse(e.GetProperty("p").GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture);
                var qty = decimal.Parse(e.GetProperty("q").GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture);

                list.Add(new AggTrade
                {
                    Symbol = symbol,
                    AggId = e.GetProperty("a").GetInt64(),
                    Price = price,
                    Quantity = qty,
                    FirstTradeId = e.GetProperty("f").GetInt64(),
                    LastTradeId = e.GetProperty("l").GetInt64(),
                    TradeTimeMs = e.GetProperty("T").GetInt64(),
                    IsBuyerMaker = e.GetProperty("m").GetBoolean()
                });
            }
            return list;
        }

    }
}
