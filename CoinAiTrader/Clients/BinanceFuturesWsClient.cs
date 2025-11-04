using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Collections.Concurrent;

namespace CoinAiTrade.TopCoinSync.Clients
{
    /// <summary>
    /// USD-M Futures WS (fstream): dynamic SUBSCRIBE/UNSUBSCRIBE 지원
    /// - Base: wss://fstream.binance.com/stream
    /// - Streams: {symbolLower}@kline_1m, _3m, _5m, _15m, {symbol}@aggTrade, {symbol}@depth@100ms, {symbol}@bookTicker
    /// - 자동 재연결 + 재구독 + 헬스체크(LastMessageAt)
    /// </summary>
    public sealed class BinanceFuturesWsClient : IAsyncDisposable
    {
        private const string WS_URL = "wss://fstream.binance.com/stream";
        private readonly ClientWebSocket _ws = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly TimeProvider _time = TimeProvider.System;

        private readonly ConcurrentDictionary<string, byte> _streams = new(); // 구독중 스트림명
        private readonly ConcurrentQueue<string> _pendingSend = new();

        private readonly Func<JsonElement, Task> _onMessage;
        private Task? _pumpTask;
        private Task? _senderTask;

        public DateTimeOffset LastMessageAt { get; private set; }
        public bool IsConnected { get; private set; }

        public BinanceFuturesWsClient(Func<JsonElement, Task> onMessage)
        {
            _onMessage = onMessage;
        }

        public async Task StartAsync(CancellationToken ct = default)
        {
            await ConnectAsync(ct).ConfigureAwait(false);
            _pumpTask = Task.Run(() => PumpAsync(), _cts.Token);
            _senderTask = Task.Run(() => SenderAsync(), _cts.Token);
        }

        public async Task StopAsync()
        {
            try { _cts.Cancel(); } catch { }
            try
            {
                if (_ws.State == WebSocketState.Open)
                    await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "stop", CancellationToken.None);
            }
            catch { }

            if (_pumpTask != null) try { await _pumpTask; } catch { }
            if (_senderTask != null) try { await _senderTask; } catch { }
        }

        public async ValueTask DisposeAsync() => await StopAsync();

        // ---- 구독/해제 (stream 명: 예 "ethusdt@kline_1m") ----
        public void Subscribe(params string[] streamNames)
        {
            foreach (var s in streamNames)
            {
                if (_streams.TryAdd(s, 1))
                    _pendingSend.Enqueue(JsonSerializer.Serialize(new { method = "SUBSCRIBE", @params = new[] { s }, id = Environment.TickCount }));
            }
        }

        public void Unsubscribe(params string[] streamNames)
        {
            foreach (var s in streamNames)
            {
                if (_streams.TryRemove(s, out _))
                    _pendingSend.Enqueue(JsonSerializer.Serialize(new { method = "UNSUBSCRIBE", @params = new[] { s }, id = Environment.TickCount }));
            }
        }

        public int CurrentStreamCount => _streams.Count;

        public bool IsHealthy(TimeSpan idleTimeout)
            => IsConnected && (_time.GetUtcNow() - LastMessageAt) <= idleTimeout;

        // ---- 내부 ----
        private async Task ConnectAsync(CancellationToken ct)
        {
            if (_ws.State is WebSocketState.Open or WebSocketState.Connecting) return;

            _ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            await _ws.ConnectAsync(new Uri(WS_URL), ct).ConfigureAwait(false);
            IsConnected = true;
            LastMessageAt = _time.GetUtcNow();

            // 초기 재구독 (연결 직후)
            if (_streams.Count > 0)
            {
                var all = _streams.Keys.ToArray();
                // 한번에 너무 많이 보내지 않도록 분할
                foreach (var chunk in Chunk(all, 20))
                {
                    _pendingSend.Enqueue(JsonSerializer.Serialize(new { method = "SUBSCRIBE", @params = chunk, id = Environment.TickCount }));
                }
            }
        }

        private async Task PumpAsync()
        {
            var buf = new byte[1 << 14];
            var backoff = TimeSpan.FromSeconds(2);

            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    if (_ws.State != WebSocketState.Open)
                    {
                        await ConnectAsync(_cts.Token).ConfigureAwait(false);
                        backoff = TimeSpan.FromSeconds(2); // reset backoff
                    }

                    var ms = new MemoryStream();
                    while (true)
                    {
                        var res = await _ws.ReceiveAsync(buf, _cts.Token).ConfigureAwait(false);
                        if (res.MessageType == WebSocketMessageType.Close) throw new IOException("ws closed");
                        ms.Write(buf, 0, res.Count);
                        if (res.EndOfMessage) break;
                    }

                    ms.Position = 0;
                    using var doc = await JsonDocument.ParseAsync(ms, cancellationToken: _cts.Token).ConfigureAwait(false);
                    LastMessageAt = _time.GetUtcNow();

                    // Combined stream: { "stream":"ethusdt@kline_1m", "data":{...} }
                    var root = doc.RootElement;
                    var data = root.TryGetProperty("data", out var d) ? d : root;

                    await _onMessage(data).ConfigureAwait(false);
                }
                catch when (_cts.IsCancellationRequested) { return; }
                catch
                {
                    IsConnected = false;
                    try { _ws.Abort(); _ws.Dispose(); } catch { }
                    await Task.Delay(backoff, CancellationToken.None);
                    backoff = TimeSpan.FromMilliseconds(Math.Min(backoff.TotalMilliseconds * 2, 8000));
                    // 새 소켓 재생성
                    try
                    {
                        var ws = new ClientWebSocket();
                        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                        typeof(BinanceFuturesWsClient)
                            .GetField("_ws", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                            .SetValue(this, ws);
                    }
                    catch { }
                }
            }
        }

        private async Task SenderAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    if (_ws.State != WebSocketState.Open)
                    {
                        await Task.Delay(100, _cts.Token);
                        continue;
                    }

                    if (_pendingSend.TryDequeue(out var msg))
                    {
                        var bytes = Encoding.UTF8.GetBytes(msg);
                        await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, _cts.Token);
                    }
                    else
                    {
                        await Task.Delay(50, _cts.Token);
                    }
                }
                catch when (_cts.IsCancellationRequested) { return; }
                catch
                {
                    // 무시, Pump가 재연결 수행
                    await Task.Delay(100, CancellationToken.None);
                }
            }
        }

        private static IEnumerable<string[]> Chunk(IEnumerable<string> arr, int size)
        {
            var list = new List<string>(size);
            foreach (var s in arr)
            {
                list.Add(s);
                if (list.Count == size) { yield return list.ToArray(); list.Clear(); }
            }
            if (list.Count > 0) yield return list.ToArray();
        }
    }
}
