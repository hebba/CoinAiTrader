using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CoinAiTrade.TopCoinSync.Models;

namespace CoinAiTrade.TopCoinSync.Clients
{
    public sealed class BinanceClient : IDisposable
    {
        private readonly HttpClient _http;
        private bool _disposed;

        public BinanceClient(TimeSpan? timeout = null)
        {
            _http = new HttpClient
            {
                BaseAddress = new Uri("https://api.binance.com"),
                Timeout = timeout ?? TimeSpan.FromSeconds(15)
            };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("coinAiTrade/TopCoinSync");
        }

        public async Task<BinanceExchangeInfo> GetExchangeInfoAsync(CancellationToken ct = default)
        {
            using var res = await _http.GetAsync("/api/v3/exchangeInfo", ct).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();
            var stream = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var info = await JsonSerializer.DeserializeAsync<BinanceExchangeInfo>(stream, opts, ct).ConfigureAwait(false);
            return info ?? new BinanceExchangeInfo();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _http.Dispose();
        }
    }
}
