using System;
using System.Threading;
using System.Threading.Tasks;
using CoinAiTrade.TopCoinSync.Services;

namespace CoinAiTrade.Services
{
    public static class TopCoinSyncRunner
    {
        public static async Task RunOnceAsync(CancellationToken ct = default)
        {
            var started = DateTime.UtcNow;

            // 1) Top100 동기화
            var repo = new TopCoinsRepository();
            var sync = new TopCoinSyncService(repo);
            int saved = await sync.RunAsync(ct).ConfigureAwait(false);

            long v = GetCurrentKstListVersion();

            // 2) Coupling 분석 (캐시 사용)
            var topRows = await repo.LoadTopRowsAsync(v, ct).ConfigureAwait(false);
            var coupRepo = new CouplingRepository();
            var analyzer = new CouplingAnalyzerService(coupRepo);
            int analyzed = await analyzer.RunAsync(v, topRows, ct).ConfigureAwait(false);

            // 3) 추천 생성 (정렬/랭킹)
            var rec = new TradeRecommenderService();
            int recommended = await rec.RunAsync(v, ct).ConfigureAwait(false);

            var ms = (DateTime.UtcNow - started).TotalMilliseconds;
            System.Diagnostics.Debug.WriteLine($"[TopCoinSyncRunner] saved={saved}, analyzed={analyzed}, recommended={recommended}, elapsed={ms:F0}ms");

            var exporter = new SelectionExporterService();
            await exporter.ExportJsonAndPrintAsync(ct);
        }

        private static long GetCurrentKstListVersion()
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Seoul");
            var nowKst = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);
            return long.Parse(nowKst.ToString("yyyyMMddHH"));
        }
    }
}
