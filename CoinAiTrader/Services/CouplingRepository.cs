using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using CoinAiTrade.Services;

namespace CoinAiTrade.TopCoinSync.Services
{
    public sealed class CouplingRepository
    {
        private readonly string _connStr;
        public CouplingRepository()
        {
            _connStr = ConfigLoader.GetConnString("coinAiTrade");
        }

        public async Task UpsertScoresAsync(
            long listVersion,
            IEnumerable<(string Pair, string Symbol, string WindowLabel, int Samples, decimal? Corr, decimal? Vol, decimal? Liquidity, string Category)> rows,
            CancellationToken ct = default)
        {
            await using var conn = new SqlConnection(_connStr);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            using var tx = conn.BeginTransaction();

            const string mergeSql = @"
MERGE dbo.CoinCouplingScores AS T
USING (SELECT @ListVersion AS ListVersion, @Pair AS Pair) AS S
ON (T.ListVersion = S.ListVersion AND T.Pair = S.Pair)
WHEN MATCHED THEN
  UPDATE SET Symbol=@Symbol, WindowLabel=@WindowLabel, Samples=@Samples,
             CorrBTC=@CorrBTC, CorrAbs=@CorrAbs, Volatility=@Volatility,
             LiquidityUSD=@LiquidityUSD, Category=@Category, ComputedAt=SYSDATETIME()
WHEN NOT MATCHED THEN
  INSERT (ListVersion, Pair, Symbol, WindowLabel, Samples, CorrBTC, CorrAbs, Volatility, LiquidityUSD, Category)
  VALUES (@ListVersion, @Pair, @Symbol, @WindowLabel, @Samples, @CorrBTC, @CorrAbs, @Volatility, @LiquidityUSD, @Category);";

            foreach (var r in rows)
            {
                await using var cmd = new SqlCommand(mergeSql, conn, tx) { CommandTimeout = 30 };
                cmd.Parameters.AddWithValue("@ListVersion", listVersion);
                cmd.Parameters.AddWithValue("@Pair", r.Pair);
                cmd.Parameters.AddWithValue("@Symbol", r.Symbol);
                cmd.Parameters.AddWithValue("@WindowLabel", r.WindowLabel);
                cmd.Parameters.AddWithValue("@Samples", r.Samples);
                cmd.Parameters.AddWithValue("@CorrBTC", (object?)r.Corr ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@CorrAbs", (object?)(r.Corr.HasValue ? Math.Abs((double)r.Corr.Value) : (double?)null) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Volatility", (object?)r.Vol ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@LiquidityUSD", (object?)r.Liquidity ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Category", r.Category);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            tx.Commit();
        }
    }
}
