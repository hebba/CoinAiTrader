using System;
using System.Data;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using CoinAiTrade.Services;

namespace CoinAiTrade.TopCoinSync.Services
{
    public sealed class SelectionExporterService
    {
        private readonly string _conn;
        private readonly int _coupledN;
        private readonly int _antiN;
        private readonly string _jsonPath;

        public SelectionExporterService()
        {
            _conn = ConfigLoader.GetConnString("coinAiTrade");
            var cfg = ConfigLoader.Config.GetSection("SelectionExport");
            _coupledN = cfg.GetValue<int>("CoupledTopN", 3);
            _antiN = cfg.GetValue<int>("AntiTopN", 3);
            _jsonPath = cfg.GetValue<string>("OutputJsonPath", "selected_coins.json");
        }

        public async Task<(DataTable table, long? listVersion)> LoadLatestAsync(CancellationToken ct = default)
        {
            var dt = new DataTable();
            long? v = null;

            await using var c = new SqlConnection(_conn);
            await c.OpenAsync(ct).ConfigureAwait(false);

            // 최신 ListVersion 가져오기
            await using (var cmdV = new SqlCommand("SELECT MAX(ListVersion) FROM dbo.CoinRecommendations;", c))
            {
                var obj = await cmdV.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (obj != null && obj != DBNull.Value)
                    v = Convert.ToInt64(obj);
            }

            await using var cmd = new SqlCommand("dbo.usp_CoinSelectedLatest", c);
            cmd.CommandType = CommandType.StoredProcedure;
            cmd.Parameters.AddWithValue("@CoupledTopN", _coupledN);
            cmd.Parameters.AddWithValue("@AntiTopN", _antiN);

            await using var rd = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            dt.Load(rd);
            return (dt, v);
        }

        public async Task ExportJsonAndPrintAsync(CancellationToken ct = default)
        {
            var (dt, v) = await LoadLatestAsync(ct).ConfigureAwait(false);
            if (dt.Rows.Count == 0 || v == null)
            {
                Console.WriteLine("[Selection] No data to export.");
                System.Diagnostics.Debug.WriteLine("[Selection] No data to export.");
                return;
            }

            foreach (var r in dt.Select("Pair = 'BTCUSDT' OR Symbol = 'BTC'"))
                dt.Rows.Remove(r);
            dt.AcceptChanges();

            // 콘솔/디버그 출력 (그룹별)
            Console.WriteLine($"[Selection] ListVersion={v}");
            System.Diagnostics.Debug.WriteLine($"[Selection] ListVersion={v}");

            void printRow(DataRow r)
            {
                var line = $"{r["GroupType"],8}  #{r["Rank"],2}  {r["Pair"],12}  {r["Symbol"],8}  score={r["Score"]}  {r["Reason"]}";
                Console.WriteLine(line);
                System.Diagnostics.Debug.WriteLine(line);
            }

            foreach (DataRow r in dt.Select("GroupType='COUPLED'", "Rank ASC")) printRow(r);
            foreach (DataRow r in dt.Select("GroupType='ANTI'", "Rank ASC")) printRow(r);

            // JSON 내보내기 (다른 방에서 바로 로드용)
            var model = new
            {
                ListVersion = v,
                Coupled = dt.Select("GroupType='COUPLED'", "Rank ASC")
                            .Select(r => new {
                                Rank = (int)r["Rank"],
                                Pair = (string)r["Pair"],
                                Symbol = (string)r["Symbol"],
                                Score = Convert.ToDecimal(r["Score"]),
                                Reason = r["Reason"] as string
                            }),
                Anti = dt.Select("GroupType='ANTI'", "Rank ASC")
                         .Select(r => new {
                             Rank = (int)r["Rank"],
                             Pair = (string)r["Pair"],
                             Symbol = (string)r["Symbol"],
                             Score = Convert.ToDecimal(r["Score"]),
                             Reason = r["Reason"] as string
                         })
            };

            var opts = new JsonSerializerOptions { WriteIndented = true };
            var json = JsonSerializer.Serialize(model, opts);

            var path = Path.GetFullPath(_jsonPath);
            await File.WriteAllTextAsync(path, json, ct).ConfigureAwait(false);

            Console.WriteLine($"[Selection] Exported JSON → {path}");
            System.Diagnostics.Debug.WriteLine($"[Selection] Exported JSON → {path}");
        }
    }
}
