using CoinAiTrade.Live.Services;
using CoinAiTrade.Services;
using CoinAiTrade.Services;
using CoinAiTrade.TopCoinSync.Services;
using Microsoft.Extensions.Configuration; // GetValue 확장메서드
using System.Data;

namespace CoinAiTrader
{
    public partial class Form1 : Form
    {
        private SchedulerService? _scheduler;
        private System.Windows.Forms.Timer? _autoRefreshTimer;

        private LiveDataCollectorService? _liveCollector;


        public Form1()
        {
            InitializeComponent();
            this.Shown += MainForm_ShownAsync;
            this.FormClosing += MainForm_FormClosingAsync;

        }

        private void Form1_Load(object sender, EventArgs e)
        {

        }

        private async void MainForm_ShownAsync(object? sender, EventArgs e)
        {
            //try
            //{
            //    ToggleUi(false);
            //    // 1) 전역 서비스 초기화 (DB 포함)
            //    await AppServices.InitAsync();

            //    // 2) 연결 테스트
            //    var ok = await AppServices.Db!.TestConnectionAsync();
            //    if (!ok)
            //    {
            //        MessageBox.Show("DB 연결 실패", "DB", MessageBoxButtons.OK, MessageBoxIcon.Error);
            //        return;
            //    }

            //    // 3) 샘플 쿼리: RuleTopCoins 상위 10개 로드 (있으면)
            //    var dt = await AppServices.Db.ExecuteQueryAsync(@"
            //        SELECT TOP 10 ListVersion, Rank, Symbol, Pair, MarketCapUSD
            //        FROM dbo.RuleTopCoins
            //        ORDER BY Rank ASC
            //    ");

            //    // 예: dataGridView1이 있다면 바인딩
            //    if (this.Controls["dataGridView1"] is DataGridView grid)
            //    {
            //        grid.AutoGenerateColumns = true;
            //        grid.DataSource = dt;
            //    }
            //    Console.WriteLine("DB 커넥션 성공!!");
            //}
            //catch (Exception ex)
            //{
            //    MessageBox.Show(ex.Message, "오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
            //}
            //finally
            //{
            //    ToggleUi(true);
            //}

            try
            {
                ToggleUi(false);

                // 1) 전역 서비스 초기화 (DB 포함)
                await AppServices.InitAsync();

                // 2) 구성값 로드
                var config = ConfigLoader.Config;
                bool enabled = config.GetValue<bool>("TopCoinSync:Enabled", true);
                int intervalHours = config.GetValue<int>("TopCoinSync:IntervalHours", 1);
                bool alignToHour = config.GetValue<bool>("TopCoinSync:AlignToHour", true);
                int startOffsetMinutes = config.GetValue<int>("TopCoinSync:StartOffsetMinutes", 3);
                bool runImmediately = config.GetValue<bool>("TopCoinSync:RunImmediately", false);
                

                if (Global.VERBOSE_LOG)
                    Console.WriteLine("[BOOT] appsettings.json loaded.");

                if (enabled)
                {
                    // 3) 스케줄러 시작
                    _scheduler = new SchedulerService(
                        job: TopCoinSyncRunner.RunOnceAsync,
                        intervalHours: intervalHours,
                        alignToHour: alignToHour,
                        startOffsetMinutes: startOffsetMinutes,
                        runImmediately: runImmediately
                    );
                    _scheduler.Start();

                    _liveCollector = new CoinAiTrade.Live.Services.LiveDataCollectorService(ConfigLoader.Config);
                    await _liveCollector.StartAsync();
                }

                // (선택) 즉시 수동 실행 버튼 연결 예:
                if (this.Controls["button1"] is Button btn)
                {
                    btn.Click += async (_, __) =>
                    {
                        btn.Enabled = false;
                        try
                        {
                            await TopCoinSyncRunner.RunOnceAsync();
                            MessageBox.Show("TopCoinSync 수동 실행 완료.", "OK",
                                MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show(ex.Message, "오류",
                                MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                        finally { btn.Enabled = true; }
                    };
                }

                // UI 이벤트 와이어링
                WireCouplingUi();

                // 최초 1회 바인딩
                await BindCouplingAsync();

                // ② 추천 결과도 같이 표시
                await BindRecommendationsAsync();

                SetupAutoRefreshTimer();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "초기화 오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                ToggleUi(true);
            }
        }

        private async void MainForm_FormClosingAsync(object? sender, FormClosingEventArgs e)
        {
            try
            {
                if (_scheduler != null)
                    await _scheduler.StopAsync();
            }
            catch { /* ignore */ }
        }

        private async Task BindCouplingAsync(string? category = null)
        {
            try
            {
                var repo = new TopCoinsRepository();
                var v = await repo.GetLatestListVersionAsync();
                if (v == null)
                {
                    MessageBox.Show("RuleTopCoins 최신 버전을 찾을 수 없습니다.", "데이터 없음", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                // UI에서 카테고리 선택값 가져오기 (컨트롤이 없으면 매개변수 category 사용)
                if (this.Controls["cboCouplingCategory"] is ComboBox cb && cb.SelectedItem != null)
                {
                    category = cb.SelectedItem.ToString();
                }

                var dt = await repo.LoadCouplingViewAsync(v.Value, category);
                if (this.Controls["dataGridViewCoupling"] is DataGridView grid)
                {
                    grid.AutoGenerateColumns = true;
                    grid.DataSource = dt;
                    FormatCouplingGrid(grid);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "바인딩 오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void FormatCouplingGrid(DataGridView grid)
        {
            // 가독성 포맷
            if (grid.Columns.Contains("MarketCapUSD")) grid.Columns["MarketCapUSD"].DefaultCellStyle.Format = "#,0";
            if (grid.Columns.Contains("Volume24hUSD")) grid.Columns["Volume24hUSD"].DefaultCellStyle.Format = "#,0";
            if (grid.Columns.Contains("CorrBTC")) grid.Columns["CorrBTC"].DefaultCellStyle.Format = "0.000";
            if (grid.Columns.Contains("CorrAbs")) grid.Columns["CorrAbs"].DefaultCellStyle.Format = "0.000";
            if (grid.Columns.Contains("Volatility")) grid.Columns["Volatility"].DefaultCellStyle.Format = "0.0000";
            if (grid.Columns.Contains("LiquidityUSD")) grid.Columns["LiquidityUSD"].DefaultCellStyle.Format = "#,0";

            // 컬럼 넓이 & 정렬
            foreach (DataGridViewColumn c in grid.Columns)
            {
                if (c.Name is "Rank" or "Samples") c.Width = 70;
                else if (c.Name is "Symbol" or "Category") c.Width = 100;
                else if (c.Name is "Pair") c.Width = 120;
                else c.Width = Math.Max(100, c.Width);

                if (c.ValueType == typeof(decimal) || c.ValueType == typeof(double) || c.ValueType == typeof(int))
                    c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            }

            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            grid.AllowUserToOrderColumns = true;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        }

        // 선택: 버튼/콤보에 이벤트 연결 (폼 초기화 시 한 번만 셋업)
        private void WireCouplingUi()
        {
            if (this.Controls["btnReloadCoupling"] is Button btn)
            {
                btn.Click += async (_, __) =>
                {
                    btn.Enabled = false;
                    try { await BindCouplingAsync(); }
                    finally { btn.Enabled = true; }
                };
            }

            if (this.Controls["cboCouplingCategory"] is ComboBox cb)
            {
                if (cb.Items.Count == 0)
                    cb.Items.AddRange(new object[] { "ALL", "COUPLED", "DECOUPLED", "NEUTRAL" });
                if (cb.SelectedIndex < 0) cb.SelectedIndex = 0;

                cb.SelectedIndexChanged += async (_, __) =>
                {
                    await BindCouplingAsync(); // 카테고리 바뀌면 즉시 필터링
                };
            }
        }

        private void SetupAutoRefreshTimer()
        {
            _autoRefreshTimer = new System.Windows.Forms.Timer();
            _autoRefreshTimer.Interval = 30_000; // 30초마다 체크
            _autoRefreshTimer.Tick += async (_, __) =>
            {
                try
                {
                    var repo = new TopCoinsRepository();
                    var latest = await repo.GetLatestListVersionAsync();
                    if (latest == null) return;

                    // 화면에 바인딩된 버전이 다르면 새로 바인딩
                    if (this.Controls["dataGridViewCoupling"] is DataGridView grid)
                    {
                        // 현재 바운드된 DataTable에서 ListVersion 확인 (없으면 무조건 리로드)
                        bool needReload = true;
                        if (grid.DataSource is DataTable dt && dt.Columns.Contains("Rank"))
                        {
                            // ListVersion 컬럼을 추가해두지 않았으므로, 단순히 새로고침 (가벼움)
                            needReload = true;
                        }
                        if (needReload) await BindCouplingAsync();
                    }
                }
                catch { /* ignore */ }
            };
            _autoRefreshTimer.Start();
        }

        private async Task BindRecommendationsAsync()
        {
            try
            {
                var repo = new TopCoinsRepository();
                var v = await repo.GetLatestListVersionAsync();
                if (v == null) return;

                using var c = new Microsoft.Data.SqlClient.SqlConnection(CoinAiTrade.Services.ConfigLoader.GetConnString("coinAiTrade"));
                await c.OpenAsync();
                var dt = new System.Data.DataTable();
                using var cmd = new Microsoft.Data.SqlClient.SqlCommand(@"
SELECT Pair, Symbol, Bucket, Score, Rank, Reason
FROM dbo.CoinRecommendations
WHERE ListVersion=@v
ORDER BY Rank ASC;", c);
                cmd.Parameters.AddWithValue("@v", v.Value);
                using var rd = await cmd.ExecuteReaderAsync();
                dt.Load(rd);

                if (this.Controls["dataGridViewRecs"] is DataGridView grid)
                {
                    grid.AutoGenerateColumns = true;
                    grid.DataSource = dt;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public void RefreshRecommendationsUI()
        {
            // fire-and-forget
            _ = BindRecommendationsAsync();
        }


        private void ToggleUi(bool enabled)
        {
            foreach (Control c in this.Controls) c.Enabled = enabled;
            this.Cursor = enabled ? Cursors.Default : Cursors.WaitCursor;
        }

        private async void Form1_FormClosing(object sender, FormClosingEventArgs e)
        {
            try
            {
                if (_scheduler != null)
                    await _scheduler.StopAsync();
                _liveCollector?.Stop();
            }
            catch { /* ignore */ }
        }
    }
}
