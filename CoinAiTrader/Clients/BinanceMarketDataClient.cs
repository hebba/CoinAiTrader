using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CoinAiTrade.TopCoinSync.Clients
{
    public sealed class BinanceMarketDataClient : IDisposable
    {
        private readonly HttpClient _http;
        private bool _disposed;
        public BinanceMarketDataClient(TimeSpan? timeout = null)
        {
            _http = new HttpClient
            {
                BaseAddress = new Uri("https://api.binance.com"),
                Timeout = timeout ?? TimeSpan.FromSeconds(20)
            };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("coinAiTrade/KlinesCache");
        }

        // limit 기반 조회 (기존)
        public async Task<(List<decimal> closes, List<decimal> quoteVolumes, List<long> openTimes)>
            GetKlinesAsync(string symbol, string interval, int limit, CancellationToken ct = default)
        {
            var url = $"/api/v3/klines?symbol={symbol}&interval={interval}&limit={limit}";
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
                var url = $"/api/v3/klines?symbol={symbol}&interval={interval}&startTime={cursor}&limit=1000";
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
    }
}
