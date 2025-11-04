using CoinAiTrade.Services;
using CoinAiTrade.TopCoinSync.Models;
using Microsoft.Data.SqlClient;
using System;
using System.Collections.Generic;
using System.Data;
using System.Threading;
using System.Threading.Tasks;

namespace CoinAiTrade.TopCoinSync.Services
{
    public sealed class TopCoinsRepository
    {
        private readonly string _connStr;

        public TopCoinsRepository()
        {
            _connStr = ConfigLoader.GetConnString("coinAiTrade");
        }

        public async Task ReplaceCurrentWithAsync(long listVersion, List<TopCoinRow> rows, CancellationToken ct = default)
        {
            await using var conn = new SqlConnection(_connStr);
            await conn.OpenAsync(ct).ConfigureAwait(false);

            // ★ 여기! 비동기 대신 동기 BeginTransaction() 사용 → SqlTransaction 타입 확정
            using var tx = conn.BeginTransaction();  // SqlTransaction

            try
            {
                await ExecAsync(conn, tx, "DELETE FROM dbo.RuleTopCoins;", null, ct).ConfigureAwait(false);

                const string insertSql = @"
INSERT INTO dbo.RuleTopCoins
(ListVersion, Rank, CGRank, Symbol, BaseAsset, QuoteAsset, Pair, Name, MarketCapUSD, Volume24hUSD, Change24hPct, ListedBinance, Status, Source, RefreshedAt)
VALUES
(@ListVersion, @Rank, @CGRank, @Symbol, @BaseAsset, @QuoteAsset, @Pair, @Name, @MarketCapUSD, @Volume24hUSD, @Change24hPct, @ListedBinance, @Status, @Source, SYSDATETIME());";

                foreach (var r in rows)
                {
                    await ExecAsync(conn, tx, insertSql, p =>
                    {
                        p.AddWithValue("@ListVersion", r.ListVersion);
                        p.AddWithValue("@Rank", r.Rank);
                        p.AddWithValue("@CGRank", (object?)r.CgRank ?? DBNull.Value);
                        p.AddWithValue("@Symbol", r.Symbol);
                        p.AddWithValue("@BaseAsset", r.BaseAsset);
                        p.AddWithValue("@QuoteAsset", r.QuoteAsset);
                        p.AddWithValue("@Pair", r.Pair);
                        p.AddWithValue("@Name", (object?)r.Name ?? DBNull.Value);
                        p.AddWithValue("@MarketCapUSD", (object?)r.MarketCapUSD ?? DBNull.Value);
                        p.AddWithValue("@Volume24hUSD", (object?)r.Volume24hUSD ?? DBNull.Value);
                        p.AddWithValue("@Change24hPct", (object?)r.Change24hPct ?? DBNull.Value);
                        p.AddWithValue("@ListedBinance", r.ListedBinance);
                        p.AddWithValue("@Status", r.Status);
                        p.AddWithValue("@Source", r.Source);
                    }, ct).ConfigureAwait(false);
                }

                const string insertHistSql = @"
INSERT INTO dbo.RuleTopCoinsHistory
(ListVersion, Rank, CGRank, Symbol, BaseAsset, QuoteAsset, Pair, Name, MarketCapUSD, Volume24hUSD, Change24hPct, ListedBinance, Status, Source, RefreshedAt, ArchivedAt)
VALUES
(@ListVersion, @Rank, @CGRank, @Symbol, @BaseAsset, @QuoteAsset, @Pair, @Name, @MarketCapUSD, @Volume24hUSD, @Change24hPct, @ListedBinance, @Status, @Source, SYSDATETIME(), SYSDATETIME());";

                foreach (var r in rows)
                {
                    await ExecAsync(conn, tx, insertHistSql, p =>
                    {
                        p.AddWithValue("@ListVersion", r.ListVersion);
                        p.AddWithValue("@Rank", r.Rank);
                        p.AddWithValue("@CGRank", (object?)r.CgRank ?? DBNull.Value);
                        p.AddWithValue("@Symbol", r.Symbol);
                        p.AddWithValue("@BaseAsset", r.BaseAsset);
                        p.AddWithValue("@QuoteAsset", r.QuoteAsset);
                        p.AddWithValue("@Pair", r.Pair);
                        p.AddWithValue("@Name", (object?)r.Name ?? DBNull.Value);
                        p.AddWithValue("@MarketCapUSD", (object?)r.MarketCapUSD ?? DBNull.Value);
                        p.AddWithValue("@Volume24hUSD", (object?)r.Volume24hUSD ?? DBNull.Value);
                        p.AddWithValue("@Change24hPct", (object?)r.Change24hPct ?? DBNull.Value);
                        p.AddWithValue("@ListedBinance", r.ListedBinance);
                        p.AddWithValue("@Status", r.Status);
                        p.AddWithValue("@Source", r.Source);
                    }, ct).ConfigureAwait(false);
                }

                // 동기 Commit으로 충분 (원하면 CommitAsync로 바꿔도 됨)
                tx.Commit();
            }
            catch
            {
                try { tx.Rollback(); } catch { /* ignore */ }
                throw;
            }
        }

        // 최신 ListVersion 조회
        public async Task<long?> GetLatestListVersionAsync(CancellationToken ct = default)
        {
            await using var conn = new SqlConnection(_connStr);
            await conn.OpenAsync(ct).ConfigureAwait(false);

            const string sql = @"SELECT MAX(ListVersion) FROM dbo.RuleTopCoins;";
            await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 30 };
            var val = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (val == null || val == DBNull.Value) return null;
            return Convert.ToInt64(val);
        }

        // 커플링 뷰 조회 (RuleTopCoins × CoinCouplingScores join)
        // category: null/""/ALL -> 전체, 그 외 "COUPLED" | "DECOUPLED" | "NEUTRAL"
        public async Task<DataTable> LoadCouplingViewAsync(long listVersion, string? category = null, CancellationToken ct = default)
        {
            var dt = new DataTable();

            await using var conn = new SqlConnection(_connStr);
            await conn.OpenAsync(ct).ConfigureAwait(false);

            string sql = @"
SELECT 
    rtc.Rank,
    rtc.Symbol,
    rtc.Pair,
    rtc.MarketCapUSD,
    rtc.Volume24hUSD,
    ccs.WindowLabel,
    ccs.Samples,
    ccs.CorrBTC,
    ccs.CorrAbs,
    ccs.Volatility,
    ccs.LiquidityUSD,
    ccs.Category
FROM dbo.RuleTopCoins AS rtc
LEFT JOIN dbo.CoinCouplingScores AS ccs
    ON ccs.ListVersion = rtc.ListVersion
   AND ccs.Pair        = rtc.Pair
WHERE rtc.ListVersion = @v
/**CATEGORY**/
ORDER BY 
    CASE WHEN ccs.Category = 'COUPLED' THEN 0
         WHEN ccs.Category = 'DECOUPLED' THEN 1
         WHEN ccs.Category = 'NEUTRAL' THEN 2
         ELSE 3 END,
    ISNULL(ccs.CorrAbs, 0) DESC, rtc.Rank ASC;";

            if (!string.IsNullOrWhiteSpace(category) && !category.Equals("ALL", StringComparison.OrdinalIgnoreCase))
            {
                sql = sql.Replace("/**CATEGORY**/", "AND ccs.Category = @cat");
            }
            else
            {
                sql = sql.Replace("/**CATEGORY**/", "");
            }

            await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 45 };
            cmd.Parameters.AddWithValue("@v", listVersion);
            if (sql.Contains("@cat"))
                cmd.Parameters.AddWithValue("@cat", category!.ToUpperInvariant());

            await using var rd = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            dt.Load(rd);
            return dt;
        }

        public async Task<CoinAiTrade.TopCoinSync.Models.TopCoinRow[]> LoadTopRowsAsync(long listVersion, CancellationToken ct = default)
        {
            var list = new List<CoinAiTrade.TopCoinSync.Models.TopCoinRow>(100);

            await using var conn = new SqlConnection(_connStr);
            await conn.OpenAsync(ct).ConfigureAwait(false);

            const string sql = @"
SELECT ListVersion, Rank, CGRank, Symbol, BaseAsset, QuoteAsset, Pair, Name, MarketCapUSD, Volume24hUSD, Change24hPct, ListedBinance, Status, Source
FROM dbo.RuleTopCoins
WHERE ListVersion = @v
ORDER BY Rank ASC;";

            await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = 30 };
            cmd.Parameters.AddWithValue("@v", listVersion);

            await using var rd = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await rd.ReadAsync(ct).ConfigureAwait(false))
            {
                list.Add(new CoinAiTrade.TopCoinSync.Models.TopCoinRow
                {
                    ListVersion = rd.GetInt64(0),
                    Rank = rd.GetInt32(1),
                    CgRank = rd.IsDBNull(2) ? (int?)null : rd.GetInt32(2),
                    Symbol = rd.GetString(3),
                    BaseAsset = rd.IsDBNull(4) ? "" : rd.GetString(4),
                    QuoteAsset = rd.IsDBNull(5) ? "USDT" : rd.GetString(5),
                    Pair = rd.IsDBNull(6) ? "" : rd.GetString(6),
                    Name = rd.IsDBNull(7) ? "" : rd.GetString(7),
                    MarketCapUSD = rd.IsDBNull(8) ? (decimal?)null : rd.GetDecimal(8),
                    Volume24hUSD = rd.IsDBNull(9) ? (decimal?)null : rd.GetDecimal(9),
                    Change24hPct = rd.IsDBNull(10) ? (decimal?)null : rd.GetDecimal(10),
                    ListedBinance = rd.GetBoolean(11),
                    Status = rd.IsDBNull(12) ? "" : rd.GetString(12),
                    Source = rd.IsDBNull(13) ? "" : rd.GetString(13),
                });
            }

            return list.ToArray();
        }

        private static async Task<int> ExecAsync(SqlConnection conn, SqlTransaction tx, string sql, Action<SqlParameterCollection>? bind, CancellationToken ct)
        {
            await using var cmd = new SqlCommand(sql, conn, tx) { CommandTimeout = 30 };
            bind?.Invoke(cmd.Parameters);
            return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }
}
