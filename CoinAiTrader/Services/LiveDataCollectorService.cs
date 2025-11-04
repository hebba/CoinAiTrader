using CoinAiTrade.Live.Memory;
using CoinAiTrade.Services;
using CoinAiTrade.TopCoinSync.Clients;
using CoinAiTrade.TopCoinSync.Services;
using CoinAiTrader;
using Microsoft.Extensions.Configuration;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;   // ← DataTableExtensions.AsEnumerable
using System.Linq;
using System.Text.Json;
using static CoinAiTrade.TopCoinSync.Clients.BinanceMarketDataClient;   // ← Select/Where/Distinct


namespace CoinAiTrade.Live.Services
{
    /// <summary>
    /// - 매 주기마다 '현재 선정 코인'을 가져와 신규/유지/퇴출 계산
    /// - Binance REST로 Intervals별 최근 N봉 가져와 메모리 보관
    /// - DB에는 쓰지 않음
    /// </summary>
    public sealed class LiveDataCollectorService : IAsyncDisposable
    {
        private readonly IConfiguration _cfg;
        private readonly SelectionExporterService _selector; // usp_CoinSelectedLatest 호출 담당(기존)
        private readonly string[] _intervals;
        private readonly int _initialBars;
        private readonly int _refreshSeconds;
        private readonly bool _runOnStartup;
        private readonly System.Threading.Timer _timer;
        private volatile bool _running;

        private readonly int _depthLevels;
        private readonly int _aggTradesLimit;

        private BinanceFuturesWsClient? _ws;
        private readonly TimeSpan _wsIdleTimeout = TimeSpan.FromSeconds(20);
        private readonly string[] _wsKline = new[] { "1m", "3m", "5m", "15m" }; // WS는 이 TF만

        public LiveDataCollectorService(IConfiguration cfg)
        {
            _cfg = cfg;

            // 기존 SelectionExport 섹션에서 N값을 사용
            _selector = new SelectionExporterService();

            _intervals = _cfg.GetSection("LiveCollector:Intervals").Get<string[]>() ?? new[] { "1m", "3m", "5m", "15m" };
            _initialBars = _cfg.GetValue<int>("LiveCollector:InitialBars", 200);
            _refreshSeconds = _cfg.GetValue<int>("LiveCollector:RefreshSeconds", 60);
            _runOnStartup = _cfg.GetValue<bool>("LiveCollector:RunOnStartup", true);
            _depthLevels = Math.Clamp(_cfg.GetValue<int>("LiveCollector:DepthLevels", 500), 5, 1000);
            _aggTradesLimit = _cfg.GetValue<int>("LiveCollector:AggTradesLimit", 1000);
            if (Global.VERBOSE_LOG) Console.WriteLine($"[LiveCollector] cfg DepthLevels={_depthLevels}, AggTradesLimit={_aggTradesLimit}");

            // 주기 타이머 (초 단위)
            _timer = new System.Threading.Timer(async _ =>
            {
                if (_running) return;
                _running = true;
                try { await CollectOnceAsync(CancellationToken.None); }
                catch (Exception ex)
                {
                    if (Global.VERBOSE_LOG)
                        Console.WriteLine($"[LiveCollector] Error: {ex.Message}");
                }
                finally { _running = false; }
            }, null, Timeout.Infinite, Timeout.Infinite);
        }

        public async Task StartAsync(CancellationToken ct = default)
        {
            bool enabled = _cfg.GetValue<bool>("LiveCollector:Enabled", true);
            if (!enabled)
            {
                if (Global.VERBOSE_LOG) Console.WriteLine("[LiveCollector] Disabled by config.");
                return;
            }

            if (_runOnStartup)
            {
                if (Global.VERBOSE_LOG) Console.WriteLine("[LiveCollector] RunOnStartup = true → run once.");
                await CollectOnceAsync(ct).ConfigureAwait(false);

                // WS 시작
                _ws = new BinanceFuturesWsClient(OnWsMessageAsync);
                await _ws.StartAsync(ct);
                if (Global.VERBOSE_LOG) Console.WriteLine("[WS] started.");
            }

            _timer.Change(TimeSpan.FromSeconds(_refreshSeconds),
                          TimeSpan.FromSeconds(_refreshSeconds));
            if (Global.VERBOSE_LOG) Console.WriteLine($"[LiveCollector] Started. Every {_refreshSeconds}s.");
        }

        public void Stop()
        {
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
            _timer?.Dispose();
            _ = _ws?.StopAsync();

            if (Global.VERBOSE_LOG) Console.WriteLine("[LiveCollector] Stopped.");
        }

        public ValueTask DisposeAsync()
        {
            _timer.Dispose();
            return ValueTask.CompletedTask;
        }

        private async Task CollectOnceAsync(CancellationToken ct)
        {
            if (_ws != null && !_ws.IsHealthy(_wsIdleTimeout))
            {
                if (Global.VERBOSE_LOG) Console.WriteLine("[WS] idle → REST fallback (light refresh).");

                var store = Live.LiveMemoryStore.Instance;
                foreach (var sym in store.GetAllSymbols())
                {
                    using var md = new BinanceMarketDataClient();

                    // 각 TF 최근 1~3개만 가볍게 보정
                    foreach (var itv in _intervals)
                    {
                        (List<decimal> closes, List<decimal> qv, List<long> ots)
                            = await md.GetKlinesAsync(sym, itv, Math.Min(_initialBars, 3)).ConfigureAwait(false);

                        var list = new List<Live.KlineCandle>(closes.Count);
                        for (int i = 0; i < closes.Count; i++)
                        {
                            list.Add(new Live.KlineCandle
                            {
                                Symbol = sym,
                                Interval = itv,
                                OpenTimeMs = ots[i],
                                CloseTimeMs = ots[i],
                                Open = 0m,
                                High = 0m,
                                Low = 0m,
                                Close = closes[i],
                                Volume = qv[i]
                            });
                        }
                        store.SetKlines(sym, itv, list);
                    }

                    // Depth 스냅샷도 1회 보정
                    var cur = store.GetDepth(sym);
                    var levels = cur?.Bids.Count ?? 500;
                    var snap = await md.GetDepthSnapshotAsync(sym, Math.Clamp(levels, 5, 1000));
                    store.ResetDepthBySnapshot(sym, snap);
                }
            }

            // 1) 현재 선정(커플N, 안티N) 조회
            var (dt, listVersion) = await _selector.LoadLatestAsync(ct).ConfigureAwait(false);
            var selected = System.Data.DataTableExtensions.AsEnumerable(dt)
                             .Select(r => r["Pair"]?.ToString()?.Trim())
                             .Where(s => !string.IsNullOrWhiteSpace(s))
                             .Select(s => s!.ToUpperInvariant())
                             .Distinct(StringComparer.OrdinalIgnoreCase)
                             .ToList();

            // 선물 상장 심볼 조회(USD-M, USDT, PERPETUAL, TRADING)
            HashSet<string> usdmPerp = new();
            using (var mdTmp = new CoinAiTrade.TopCoinSync.Clients.BinanceMarketDataClient())
            {
                usdmPerp = await mdTmp.GetUsdmPerpTradableSymbolsAsync(ct).ConfigureAwait(false);
            }
            // 선정 결과에서 선물 미상장 심볼 제거
            var before = selected.Count;
            var filtered = new List<string>();
            var dropped = new List<string>();

            foreach (var p in selected)
            {
                // 선정 테이블이 Pair(예: ETHUSDT)를 주므로 그대로 검사
                if (usdmPerp.Contains(p))
                    filtered.Add(p);
                else
                    dropped.Add(p);
            }

            selected = filtered;

            if (Global.VERBOSE_LOG)
            {
                Console.WriteLine($"[LiveCollector] Futures filter: before={before}, after={selected.Count}, dropped={dropped.Count}");
                if (dropped.Count > 0)
                    Console.WriteLine("[LiveCollector] Dropped (no USD-M futures): " + string.Join(", ", dropped));
            }

            var store = LiveMemoryStore.Instance;
            var current = store.GetAllSymbols().ToHashSet(StringComparer.OrdinalIgnoreCase);

            var toAdd = selected.Where(s => !current.Contains(s)).ToList();
            var toRemove = current.Where(s => !selected.Contains(s)).ToList();
            var toKeep = selected.Where(s => current.Contains(s)).ToList();

            if (Global.VERBOSE_LOG)
                Console.WriteLine($"[LiveCollector] +Add={toAdd.Count}, =Keep={toKeep.Count}, -Remove={toRemove.Count}");

            // 2) 퇴출
            foreach (var sym in toRemove)
            {
                if (_ws != null) _ws.Unsubscribe(BuildStreams(sym));
                store.DropSymbol(sym);
                if (Global.VERBOSE_LOG) Console.WriteLine($"[Release] {sym} dropped from memory.");
                await Task.Delay(30, ct).ConfigureAwait(false);
            }

            // 3) 신규 + 유지 → 간단·안전: 매주기 '최근 N개' 덮어쓰기 (WS 도입 전 단계)
            var throttler = new SemaphoreSlim(4);
            var tasks = new List<Task>();

            foreach (var sym in selected)
            {
                await throttler.WaitAsync(ct).ConfigureAwait(false);
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        using var md = new BinanceMarketDataClient();

                        foreach (var itv in _intervals)
                        {
                            // BinanceMarketDataClient의 GetKlinesAsync 사용
                            (List<decimal> closes, List<decimal> qv, List<long> ots) = await md.GetKlinesAsync(sym, itv, _initialBars, ct).ConfigureAwait(false);

                            var list = new List<KlineCandle>(closes.Count);
                            for (int i = 0; i < closes.Count; i++)
                            {
                                // BinanceMarketDataClient는 decimal 리스트와 openTimes(ms) 제공
                                list.Add(new KlineCandle
                                {
                                    Symbol = sym,
                                    Interval = itv,
                                    OpenTimeMs = ots[i],
                                    CloseTimeMs = ots[i], // (종가 시각이 별도 없으므로 open 기준; 필요 시 +TF길이 계산 가능)
                                    Open = 0m,            // 제공 범위상 Open/High/Low 미제공 → 단순 Close-only 용도면 0 유지
                                    High = 0m,
                                    Low = 0m,
                                    Close = closes[i],
                                    Volume = qv[i]        // quote volume를 임시 volume으로 사용(요구사항 확정 전)
                                });
                            }
                            // --- Depth snapshot ---
                            var depth = await md.GetDepthSnapshotAsync(sym, _depthLevels, ct).ConfigureAwait(false);
                            store.SetDepth(sym, depth);
                            if (Global.VERBOSE_LOG)
                                Console.WriteLine($"[Bootstrap] {sym} depth lastUpdateId={depth.LastUpdateId}");
                            await Task.Delay(100, ct).ConfigureAwait(false);

                            // --- AggTrades ---
                            List<AggTrade> trades = await md.GetAggTradesAsync(sym, _aggTradesLimit, ct).ConfigureAwait(false);
                            store.SetAggTrades(sym, trades);
                            if (Global.VERBOSE_LOG)
                                Console.WriteLine($"[Bootstrap] {sym} aggTrades={trades.Count}");

                            store.SetKlines(sym, itv, list);

                            if (Global.VERBOSE_LOG)
                                Console.WriteLine($"[Bootstrap] {sym}:{itv} klines={list.Count}");
                            await Task.Delay(100, ct).ConfigureAwait(false);
                        }

                        store.MarkActive(sym);
                        if (Global.VERBOSE_LOG) Console.WriteLine($"[Bootstrap] {sym} done.");
                    }
                    catch (Exception ex)
                    {
                        if (Global.VERBOSE_LOG) Console.WriteLine($"[Bootstrap] {sym} failed: {ex.Message}");
                        store.DropSymbol(sym);
                    }
                    finally
                    {
                        throttler.Release();
                    }
                }, ct));
                await Task.Delay(120, ct).ConfigureAwait(false);
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);

            if (_ws != null)
            {
                // 제거 심볼 → 모든 스트림 해제
                foreach (var sym in toRemove)
                    _ws.Unsubscribe(BuildStreams(sym));

                // 추가/유지 심볼 → 보장 구독 (중복 SUBSCRIBE는 내부에서 dedup)
                foreach (var sym in selected)
                    _ws.Subscribe(BuildStreams(sym));
            }

            if (Global.VERBOSE_LOG) Console.WriteLine("[LiveCollector] Cycle completed.");
        }

        private string[] BuildStreams(string pair)
        {
            var lower = pair.ToLowerInvariant();
            var list = new List<string>();
            foreach (var itv in _wsKline) list.Add($"{lower}@kline_{itv}");
            list.Add($"{lower}@aggTrade");
            list.Add($"{lower}@depth@100ms");
            list.Add($"{lower}@bookTicker");
            return list.ToArray();
        }

        private async Task OnWsMessageAsync(JsonElement data)
        {
            // kline
            if (data.TryGetProperty("e", out var et))
            {
                var ev = et.GetString();
                switch (ev)
                {
                    case "kline":
                        {
                            var s = data.GetProperty("s").GetString() ?? "";
                            var k = data.GetProperty("k");
                            var itv = k.GetProperty("i").GetString() ?? "1m";
                            var openT = k.GetProperty("t").GetInt64();
                            var x = k.GetProperty("x").GetBoolean();
                            decimal o = decimal.Parse(k.GetProperty("o").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                            decimal h = decimal.Parse(k.GetProperty("h").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                            decimal l = decimal.Parse(k.GetProperty("l").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                            decimal c = decimal.Parse(k.GetProperty("c").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                            decimal v = decimal.Parse(k.GetProperty("q").GetString()!, System.Globalization.CultureInfo.InvariantCulture); // quoteVolume

                            Live.LiveMemoryStore.Instance.ApplyKlineUpdate(s, itv, openT, x, o, h, l, c, v);
                            break;
                        }
                    case "depthUpdate":
                        {
                            var s = data.GetProperty("s").GetString() ?? "";
                            long pu = data.GetProperty("pu").GetInt64();
                            long U = data.GetProperty("U").GetInt64();
                            long u = data.GetProperty("u").GetInt64();

                            var bids = new List<OrderLevel>();
                            foreach (var b in data.GetProperty("b").EnumerateArray())
                            {
                                var price = decimal.Parse(b[0].GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                                var qty = decimal.Parse(b[1].GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                                bids.Add(new OrderLevel { Price = price, Quantity = qty });
                            }
                            var asks = new List<OrderLevel>();
                            foreach (var a in data.GetProperty("a").EnumerateArray())
                            {
                                var price = decimal.Parse(a[0].GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                                var qty = decimal.Parse(a[1].GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                                asks.Add(new OrderLevel { Price = price, Quantity = qty });
                            }

                            var ok = Live.LiveMemoryStore.Instance.TryApplyDepthDelta(s, pu, U, u, bids, asks);
                            if (!ok)
                            {
                                // 스냅샷 리셋 필요
                                using var md = new BinanceMarketDataClient();
                                var cur = Live.LiveMemoryStore.Instance.GetDepth(s);
                                var levels = cur?.Bids.Count ?? 500;
                                var snap = await md.GetDepthSnapshotAsync(s, Math.Clamp(levels, 5, 1000));
                                Live.LiveMemoryStore.Instance.ResetDepthBySnapshot(s, snap);
                            }
                            break;
                        }
                    case "aggTrade":
                        {
                            // 여기서는 즉시 집계하지 않고, 다음 단계(OBI/CVD)에서 롤업 훅으로 사용
                            break;
                        }
                    case "bookTicker":
                        {
                            // BBO/스프레드 계산용 (필요 시 LiveMemoryStore 확장)
                            break;
                        }
                }
            }
        }

    }
}
