using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using CoinAiTrade.Services;

namespace CoinAiTrade.TopCoinSync.Services
{
    public sealed class TradeRecommenderService
    {
        private readonly string _conn;
        private readonly int _topN;
        private readonly int[] _split;
        private readonly int _minSamples;
        private readonly double _wAbsCorr;
        private readonly double _wLogLiq;
        private readonly double _volMidPenalty;

        public TradeRecommenderService()
        {
            _conn = ConfigLoader.GetConnString("coinAiTrade");
            var cfg = ConfigLoader.Config;
            _topN = cfg.GetValue<int>("Recommender:TopN", 6);
            var splitStr = cfg.GetValue<string>("Recommender:BucketSplit", "3,2,1");
            _split = splitStr.Split(',').Select(s => int.TryParse(s, out var v) ? v : 0).ToArray();
            if (_split.Length != 3) _split = new[] { 3, 2, 1 };
            _minSamples = cfg.GetValue<int>("Recommender:MinSamples", 16);
            _wAbsCorr = cfg.GetValue<double>("Recommender:Weights:AbsCorr", 0.60);
            _wLogLiq = cfg.GetValue<double>("Recommender:Weights:LogLiquidity", 0.35);
            _volMidPenalty = cfg.GetValue<double>("Recommender:Weights:VolMidPenalty", 0.05);
        }

        public async Task<int> RunAsync(long listVersion, CancellationToken ct = default)
        {
            // 1) 소스 데이터 읽기 (CouplingScores + RuleTopCoins join)
            var rows = await LoadScoresAsync(listVersion, ct).ConfigureAwait(false);
            if (rows.Count == 0) return 0;

            // 2) 스코어 계산 준비 (정규화 파라미터)
            var liqs = rows.Select(r => r.Liq ?? 0m).ToArray();
            double minLiq = (double)liqs.Min();
            double maxLiq = Math.Max((double)liqs.Max(), minLiq + 1e-9);
            Func<decimal?, double> normLogLiq = v => Math.Log(1d + (double)(v ?? 0m));
            double minLog = rows.Min(r => normLogLiq(r.Liq));
            double maxLog = rows.Max(r => normLogLiq(r.Liq));
            double rangeLog = Math.Max(maxLog - minLog, 1e-9);

            var vols = rows.Select(r => r.Vol ?? 0m).ToArray();
            double midVol = vols.Average(v => (double)v);
            double volStd = Math.Sqrt(vols.Select(v => Math.Pow((double)v - midVol, 2)).Average()) + 1e-9;

            // 3) 스코어 산출
            foreach (var r in rows)
            {
                double absCorr = Math.Abs((double)(r.Corr ?? 0m));
                double logLiqN = (normLogLiq(r.Liq) - minLog) / rangeLog; // 0~1
                double volZ = ((double)(r.Vol ?? 0m) - midVol) / volStd;   // 중앙에서 멀수록 페널티

                double score = _wAbsCorr * absCorr + _wLogLiq * logLiqN - _volMidPenalty * Math.Abs(volZ);
                r.Score = (decimal)score;
            }

            // 버킷 정렬
            var coupled = rows.Where(r => r.Category == "COUPLED" && r.Samples >= _minSamples).OrderByDescending(r => r.Score).ToList();
            var neutral = rows.Where(r => r.Category == "NEUTRAL" && r.Samples >= _minSamples).OrderByDescending(r => r.Score).ToList();
            var decouple = rows.Where(r => r.Category == "DECOUPLED" && r.Samples >= _minSamples).OrderByDescending(r => r.Score).ToList();

            var selected = new List<RecRow>(_topN);

            // 1차 배분(기존 BucketSplit 반영)
            int wantCoupled = _split.ElementAtOrDefault(0);
            int wantNeutral = _split.ElementAtOrDefault(1);
            int wantDecoup = _split.ElementAtOrDefault(2);

            selected.AddRange(coupled.Take(wantCoupled));
            coupled = coupled.Skip(wantCoupled).ToList();

            selected.AddRange(neutral.Take(wantNeutral));
            neutral = neutral.Skip(wantNeutral).ToList();

            selected.AddRange(decouple.Take(wantDecoup));
            decouple = decouple.Skip(wantDecoup).ToList();

            // 2차: 남은 슬롯은 점수 높은 순으로 채움
            if (selected.Count < _topN)
            {
                var rest = coupled.Concat(neutral).Concat(decouple)
                                  .OrderByDescending(r => r.Score)
                                  .ToList();
                selected.AddRange(rest.Take(_topN - selected.Count));
            }

            // 3) ✅ ANTI 최소 N 보장 (SelectionExport:AntiTopN을 읽어서 보장)
            int antiMin = Microsoft.Extensions.Configuration.ConfigurationBinder.GetValue<int>(
                            CoinAiTrade.Services.ConfigLoader.Config, "SelectionExport:AntiTopN", 3);

            // 현재 선택된 Anti(NEUTRAL+DECOUPLED) 개수
            int currentAnti = selected.Count(r => r.Category == "NEUTRAL" || r.Category == "DECOUPLED");

            if (currentAnti < antiMin)
            {
                // Anti 풀에서 추가 확보 (선택되지 않은 neutral/decouple 중 상위)
                var antiPoolExtra = neutral.Concat(decouple)
                                           .OrderByDescending(r => r.Score)
                                           .ToList();

                int need = antiMin - currentAnti;
                var toAdd = antiPoolExtra.Take(need).ToList();

                // 총량 유지 위해, 추가만큼 COUPLED에서 점수 낮은 것부터 제거
                if (toAdd.Count > 0)
                {
                    var coupledInSelected = selected.Where(r => r.Category == "COUPLED")
                                                    .OrderBy(r => r.Score) // 낮은 점수부터 제거
                                                    .ToList();

                    int canRemove = Math.Min(coupledInSelected.Count, toAdd.Count);
                    for (int i = 0; i < canRemove; i++)
                        selected.Remove(coupledInSelected[i]);

                    // COUPLED 제거로 생긴 슬롯 + 원래 남은 슬롯에 ANTI 추가
                    // (총량 유지가 최우선. COUPLED가 부족해서 못 빼면, 전체 개수가 antiMin에 못 미칠 수 있음)
                    selected.AddRange(toAdd.Take(canRemove));
                }

                // 그래도 부족하면 로그 남김(데이터 자체가 부족)
                currentAnti = selected.Count(r => r.Category == "NEUTRAL" || r.Category == "DECOUPLED");
                if (currentAnti < antiMin)
                {
                    System.Diagnostics.Debug.WriteLine($"[Recommender] Anti 부족: requested={antiMin}, selected={currentAnti} (데이터/샘플 부족)");
                }
            }

            // 최종 TopN으로 컷(혹시 넘어갔으면 점수 높은 순 유지)
            if (selected.Count > _topN)
            {
                selected = selected.OrderByDescending(r => r.Score).Take(_topN).ToList();
            }

            // Rank & Reason 부여
            for (int i = 0; i < selected.Count; i++)
            {
                selected[i].Rank = i + 1;
                selected[i].Reason = $"score={selected[i].Score:F4}, |corr|={Math.Abs((double)(selected[i].Corr ?? 0m)):F3}, liq≈{(double)(selected[i].Liq ?? 0m):N0}, vol={selected[i].Vol:F4}";
            }

            // 저장
            await UpsertAsync(listVersion, selected, ct).ConfigureAwait(false);
            return selected.Count;
        }

        private sealed class RecRow
        {
            public string Pair = "";
            public string Symbol = "";
            public string Category = "";
            public int Samples;
            public decimal? Corr;
            public decimal? Vol;
            public decimal? Liq;
            public decimal Score;
            public int Rank;
            public string Reason = "";
        }

        private async Task<List<RecRow>> LoadScoresAsync(long v, CancellationToken ct)
        {
            var list = new List<RecRow>(64);
            await using var c = new SqlConnection(_conn);
            await c.OpenAsync(ct).ConfigureAwait(false);
            const string sql = @"
SELECT rtc.Pair, rtc.Symbol, ccs.Category, ccs.Samples, ccs.CorrBTC, ccs.Volatility, ccs.LiquidityUSD
FROM dbo.RuleTopCoins rtc
LEFT JOIN dbo.CoinCouplingScores ccs
  ON ccs.ListVersion = rtc.ListVersion AND ccs.Pair = rtc.Pair
WHERE rtc.ListVersion=@v;";
            await using var cmd = new SqlCommand(sql, c);
            cmd.Parameters.AddWithValue("@v", v);
            await using var rd = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await rd.ReadAsync(ct).ConfigureAwait(false))
            {
                list.Add(new RecRow
                {
                    Pair = rd.GetString(0),
                    Symbol = rd.GetString(1),
                    Category = rd.IsDBNull(2) ? "NEUTRAL" : rd.GetString(2),
                    Samples = rd.IsDBNull(3) ? 0 : rd.GetInt32(3),
                    Corr = rd.IsDBNull(4) ? (decimal?)null : rd.GetDecimal(4),
                    Vol = rd.IsDBNull(5) ? (decimal?)null : rd.GetDecimal(5),
                    Liq = rd.IsDBNull(6) ? (decimal?)null : rd.GetDecimal(6)
                });
            }
            return list;
        }

        private async Task UpsertAsync(long v, List<RecRow> rows, CancellationToken ct)
        {
            await using var c = new SqlConnection(_conn);
            await c.OpenAsync(ct).ConfigureAwait(false);
            using var tx = c.BeginTransaction();

            const string merge = @"
MERGE dbo.CoinRecommendations AS T
USING (SELECT @v AS ListVersion, @Pair AS Pair) AS S
ON (T.ListVersion=S.ListVersion AND T.Pair=S.Pair)
WHEN MATCHED THEN
  UPDATE SET Symbol=@Symbol, Bucket=@Bucket, Score=@Score, Rank=@Rank, Reason=@Reason, CreatedAt=SYSDATETIME()
WHEN NOT MATCHED THEN
  INSERT (ListVersion, Pair, Symbol, Bucket, Score, Rank, Reason)
  VALUES (@v, @Pair, @Symbol, @Bucket, @Score, @Rank, @Reason);";

            foreach (var r in rows)
            {
                await using var cmd = new SqlCommand(merge, c, tx);
                cmd.Parameters.AddWithValue("@v", v);
                cmd.Parameters.AddWithValue("@Pair", r.Pair);
                cmd.Parameters.AddWithValue("@Symbol", r.Symbol);
                cmd.Parameters.AddWithValue("@Bucket", r.Category);
                cmd.Parameters.AddWithValue("@Score", r.Score);
                cmd.Parameters.AddWithValue("@Rank", r.Rank);
                cmd.Parameters.AddWithValue("@Reason", (object)r.Reason ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            tx.Commit();
        }
    }
}
