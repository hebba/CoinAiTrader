using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CoinAiTrade.Services
{
    public sealed class SchedulerService : IAsyncDisposable
    {
        private readonly Func<CancellationToken, Task> _job;
        private readonly int _intervalHours;
        private readonly bool _alignToHour;
        private readonly int _startOffsetMinutes;
        private readonly bool _runImmediately;

        private readonly SemaphoreSlim _mutex = new(1, 1);
        private CancellationTokenSource? _cts;
        private Task? _loopTask;

        public SchedulerService(
            Func<CancellationToken, Task> job,
            int intervalHours,
            bool alignToHour = true,
            int startOffsetMinutes = 3,
            bool runImmediately = false)
        {
            if (intervalHours <= 0) throw new ArgumentOutOfRangeException(nameof(intervalHours));
            _job = job ?? throw new ArgumentNullException(nameof(job));
            _intervalHours = intervalHours;
            _alignToHour = alignToHour;
            _startOffsetMinutes = Math.Max(0, Math.Min(55, startOffsetMinutes));
            _runImmediately = runImmediately;
        }

        public void Start()
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
        }

        public async Task StopAsync()
        {
            if (_cts == null) return;
            _cts.Cancel();
            try
            {
                if (_loopTask != null)
                    await _loopTask.ConfigureAwait(false);
            }
            catch { /* ignore */ }
            finally
            {
                _loopTask = null;
                _cts.Dispose();
                _cts = null;
            }
        }

        private async Task RunLoopAsync(CancellationToken ct)
        {
            // 첫 실행 지연 계산
            if (_runImmediately == false)
            {
                var delay = _alignToHour
                    ? GetDelayUntilNextAligned(_intervalHours, _startOffsetMinutes)
                    : TimeSpan.FromHours(_intervalHours);

                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            else
            {
                // 즉시 1회
                await SafeRunOnce(ct).ConfigureAwait(false);
            }

            // 이후 반복
            while (!ct.IsCancellationRequested)
            {
                // 정렬 모드면 매 루프마다 다음 정렬 시각까지 딜레이 재계산
                var delay = _alignToHour
                    ? GetDelayUntilNextAligned(_intervalHours, _startOffsetMinutes)
                    : TimeSpan.FromHours(_intervalHours);

                await Task.Delay(delay, ct).ConfigureAwait(false);
                await SafeRunOnce(ct).ConfigureAwait(false);
            }
        }

        private async Task SafeRunOnce(CancellationToken ct)
        {
            if (!await _mutex.WaitAsync(0, ct).ConfigureAwait(false))
                return; // 이미 실행 중이면 스킵(중복 방지)

            try
            {
                await _job(ct).ConfigureAwait(false);
                if (Application.OpenForms["Form1"] is CoinAiTrader.Form1 f)
                {
                    // UI 스레드에서 실행
                    f.BeginInvoke(new Action(() => f.RefreshRecommendationsUI()));
                }
            }
            catch (OperationCanceledException) { /* ignore */ }
            catch (Exception ex)
            {
                // TODO: 로깅 연결 (예: 파일/리치텍스트박스)
                System.Diagnostics.Debug.WriteLine("[SchedulerService] Job failed: " + ex.Message);
            }
            finally
            {
                _mutex.Release();
            }
        }

        private static TimeSpan GetDelayUntilNextAligned(int everyHours, int offsetMinutes)
        {
            // 기준: Asia/Seoul
            var tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Seoul");
            var nowKst = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);

            // 다음 정시 = 현재 시각의 시부분을 기준으로 everyHours 배수의 다음 값
            var alignedHour = ((nowKst.Hour / everyHours) * everyHours + everyHours) % 24;
            var next = new DateTime(
                nowKst.Year, nowKst.Month, nowKst.Day, alignedHour, 0, 0, nowKst.Kind);

            // 날짜 넘어가는 경우 처리
            if (alignedHour <= nowKst.Hour)
                next = next.AddDays(1);

            next = next.AddMinutes(offsetMinutes);

            var delay = next - nowKst;
            if (delay < TimeSpan.FromSeconds(1))
                delay = TimeSpan.FromSeconds(1);

            return delay;
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync().ConfigureAwait(false);
            _mutex.Dispose();
        }
    }
}
