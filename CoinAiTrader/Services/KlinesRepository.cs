using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using CoinAiTrade.Services;

namespace CoinAiTrade.TopCoinSync.Services
{
    public sealed class KlinesRepository
    {
        private readonly string _conn;
        public KlinesRepository() => _conn = ConfigLoader.GetConnString("coinAiTrade");

        public async Task<long?> GetLastOpenTimeAsync(string pair, string interval, CancellationToken ct = default)
        {
            await using var c = new SqlConnection(_conn);
            await c.OpenAsync(ct).ConfigureAwait(false);
            const string sql = @"SELECT MAX([OpenTimeMs]) FROM dbo.[CoinKlinesCache] WHERE [Pair]=@p AND [Interval]=@i;";
            await using var cmd = new SqlCommand(sql, c);
            cmd.Parameters.AddWithValue("@p", pair);
            cmd.Parameters.AddWithValue("@i", interval);
            var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (v == null || v == DBNull.Value) return null;
            return Convert.ToInt64(v);
        }

        public async Task UpsertAsync(string pair, string interval, IReadOnlyList<long> openTimes, IReadOnlyList<decimal> closes, IReadOnlyList<decimal> qv, CancellationToken ct = default)
        {
            if (openTimes.Count != closes.Count || openTimes.Count != qv.Count)
                throw new ArgumentException("Klines length mismatch.");

            await using var c = new SqlConnection(_conn);
            await c.OpenAsync(ct).ConfigureAwait(false);
            using var tx = c.BeginTransaction();

            const string merge = @"
MERGE dbo.[CoinKlinesCache] AS T
USING (SELECT @Pair AS [Pair], @Interval AS [Interval], @OpenTimeMs AS [OpenTimeMs]) AS S
ON (T.[Pair]=S.[Pair] AND T.[Interval]=S.[Interval] AND T.[OpenTimeMs]=S.[OpenTimeMs])
WHEN MATCHED THEN
  UPDATE SET [Close]=@Close, [QuoteAssetVolume]=@Qv
WHEN NOT MATCHED THEN
  INSERT ([Pair], [Interval], [OpenTimeMs], [Close], [QuoteAssetVolume])
  VALUES (@Pair, @Interval, @OpenTimeMs, @Close, @Qv);";


            for (int i = 0; i < openTimes.Count; i++)
            {
                await using var cmd = new SqlCommand(merge, c, tx);
                cmd.Parameters.AddWithValue("@Pair", pair);
                cmd.Parameters.AddWithValue("@Interval", interval);
                cmd.Parameters.AddWithValue("@OpenTimeMs", openTimes[i]);
                cmd.Parameters.AddWithValue("@Close", closes[i]);
                cmd.Parameters.AddWithValue("@Qv", qv[i]);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            tx.Commit();
        }

        public async Task PruneOldAsync(string pair, string interval, int keepLastN, CancellationToken ct = default)
        {
            await using var c = new SqlConnection(_conn);
            await c.OpenAsync(ct).ConfigureAwait(false);
            // 가장 최근 N개만 남긴다.
            const string sql = @"
WITH cte AS (
  SELECT [Pair],[Interval],[OpenTimeMs],
         ROW_NUMBER() OVER (PARTITION BY [Pair],[Interval] ORDER BY [OpenTimeMs] DESC) AS rn
  FROM dbo.[CoinKlinesCache]
  WHERE [Pair]=@p AND [Interval]=@i
)
DELETE T
FROM dbo.[CoinKlinesCache] AS T
JOIN cte ON T.[Pair]=cte.[Pair] AND T.[Interval]=cte.[Interval] AND T.[OpenTimeMs]=cte.[OpenTimeMs]
WHERE cte.rn > @n;";

            await using var cmd = new SqlCommand(sql, c);
            cmd.Parameters.AddWithValue("@p", pair);
            cmd.Parameters.AddWithValue("@i", interval);
            cmd.Parameters.AddWithValue("@n", keepLastN);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        public async Task<(decimal[] closes, decimal[] qv)> LoadSeriesAsync(string pair, string interval, int maxPoints, CancellationToken ct = default)
        {
            await using var c = new SqlConnection(_conn);
            await c.OpenAsync(ct).ConfigureAwait(false);
            const string sql = @"
SELECT TOP (@n) [Close], ISNULL([QuoteAssetVolume],0)
FROM dbo.[CoinKlinesCache]
WHERE [Pair]=@p AND [Interval]=@i
ORDER BY [OpenTimeMs] DESC;";

            await using var cmd = new SqlCommand(sql, c);
            cmd.Parameters.AddWithValue("@n", maxPoints);
            cmd.Parameters.AddWithValue("@p", pair);
            cmd.Parameters.AddWithValue("@i", interval);
            var closes = new List<decimal>();
            var qvs = new List<decimal>();
            await using var rd = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await rd.ReadAsync(ct).ConfigureAwait(false))
            {
                closes.Add(rd.GetDecimal(0));
                qvs.Add(rd.GetDecimal(1));
            }
            closes.Reverse();
            qvs.Reverse();
            return (closes.ToArray(), qvs.ToArray());
        }
    }
}
