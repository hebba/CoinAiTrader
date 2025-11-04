using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace CoinAiTrader.Objects
{
    public class BinanceKline
    {
        public string Symbol { get; set; }
        public string Interval { get; set; }
        public DateTime OpenTime { get; set; }
        public DateTime CloseTime { get; set; }
        public decimal Open { get; set; }
        public decimal High { get; set; }
        public decimal Low { get; set; }
        public decimal Close { get; set; }
        public decimal Volume { get; set; }
        public decimal QuoteVolume { get; set; }
        public int Trades { get; set; }
        public decimal TakerBuyBase { get; set; }
        public decimal TakerBuyQuote { get; set; }
        public bool IsClosed { get; set; }
    }

}
