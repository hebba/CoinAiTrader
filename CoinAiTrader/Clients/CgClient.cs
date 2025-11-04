using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CoinAiTrade.TopCoinSync.Models;

namespace CoinAiTrade.TopCoinSync.Clients
{
    public sealed class CgClient : IDisposable
    {
        private readonly HttpClient _http;
        private bool _disposed;

        public CgClient(TimeSpan? timeout = null)
        {
            _http = new HttpClient
            {
                BaseAddress = new Uri("https://api.coingecko.com"),
                Timeout = timeout ?? TimeSpan.FromSeconds(15)
            };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("coinAiTrade/TopCoinSync");
        }

        public async Task<List<CgMarketItem>> GetTopMarketsAsync(int perPage = 150, CancellationToken ct = default)
        {
            // VS_CURRENCY=usd / order=market_cap_desc / per_page=150 / page=1
            var url = $"/api/v3/coins/markets?vs_currency=usd&order=market_cap_desc&per_page={perPage}&page=1";
            using var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();
            var stream = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var list = await JsonSerializer.DeserializeAsync<List<CgMarketItem>>(stream, opts, ct).ConfigureAwait(false);
            return list ?? new List<CgMarketItem>();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _http.Dispose();
        }
    }
}
