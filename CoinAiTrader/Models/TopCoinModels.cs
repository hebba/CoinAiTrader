using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace CoinAiTrade.TopCoinSync.Models
{
    // ===== Coingecko =====
    public sealed class CgMarketItem
    {
        [JsonPropertyName("market_cap_rank")] public int? MarketCapRank { get; set; }
        [JsonPropertyName("symbol")] public string? Symbol { get; set; }     // e.g. "btc" (lowercase)
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("market_cap")] public decimal? MarketCap { get; set; }
        [JsonPropertyName("total_volume")] public decimal? TotalVolume { get; set; }
        [JsonPropertyName("price_change_percentage_24h")] public decimal? Change24h { get; set; }
    }

    // ===== Binance exchangeInfo =====
    public sealed class BinanceExchangeInfo
    {
        [JsonPropertyName("symbols")] public List<BinanceSymbol> Symbols { get; set; } = new();
    }

    public sealed class BinanceSymbol
    {
        [JsonPropertyName("symbol")] public string? Symbol { get; set; }     // e.g. "BTCUSDT"
        [JsonPropertyName("status")] public string? Status { get; set; }     // TRADING/...
        [JsonPropertyName("baseAsset")] public string? BaseAsset { get; set; }  // e.g. "BTC"
        [JsonPropertyName("quoteAsset")] public string? QuoteAsset { get; set; } // e.g. "USDT"
    }

    // ===== 내부 선정 결과 =====
    public sealed class TopCoinRow
    {
        public long ListVersion { get; set; }  // KST yyyyMMddHH
        public int Rank { get; set; }  // 1..100
        public int? CgRank { get; set; }  // 1..150
        public string Symbol { get; set; } = "";
        public string BaseAsset { get; set; } = "";
        public string QuoteAsset { get; set; } = "USDT";
        public string Pair { get; set; } = ""; // e.g., BTCUSDT
        public string Name { get; set; } = "";
        public decimal? MarketCapUSD { get; set; }
        public decimal? Volume24hUSD { get; set; }
        public decimal? Change24hPct { get; set; }
        public bool ListedBinance { get; set; } = true;
        public string Status { get; set; } = "TRADING";
        public string Source { get; set; } = "CG+BINANCE";
    }
}
