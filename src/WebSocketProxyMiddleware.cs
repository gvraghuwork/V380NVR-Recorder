using System.Buffers;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace V380NVRRecorder.src
{
    public class WebSocketProxyMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<WebSocketProxyMiddleware> _logger;
        private readonly ArrayPool<byte> _bufferPool = ArrayPool<byte>.Shared;

        public WebSocketProxyMiddleware(RequestDelegate next, ILogger<WebSocketProxyMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            var path = context.Request.Path.Value ?? "";
            if (!context.WebSockets.IsWebSocketRequest || 
                (!path.StartsWith("/api/ws", StringComparison.OrdinalIgnoreCase) && 
                 !path.StartsWith("/ws/live", StringComparison.OrdinalIgnoreCase)))
            {
                await _next(context);
                return;
            }

            var src = context.Request.Query["src"].ToString();
            if (string.IsNullOrEmpty(src))
            {
                src = "live";
            }

            var clientWs = await context.WebSockets.AcceptWebSocketAsync();
            _logger.LogInformation("WebSocket proxy connected: src={Src}", src);

            using var serverWs = new ClientWebSocket();
            var serverUri = new Uri($"ws://127.0.0.1:1984/api/ws?src={src}");
            
            try
            {
                await serverWs.ConnectAsync(serverUri, CancellationToken.None);
                _logger.LogInformation("Connected to go2rtc WebSocket: {Uri}", serverUri);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to connect to go2rtc WebSocket");
                await clientWs.CloseAsync(WebSocketCloseStatus.InternalServerError, "go2rtc unavailable", CancellationToken.None);
                return;
            }

            var cts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            
            var clientToServer = ProxyLoop(clientWs, serverWs, "client->server", cts.Token);
            var serverToClient = ProxyLoop(serverWs, clientWs, "server->client", cts.Token);

            await Task.WhenAny(clientToServer, serverToClient);
            
            cts.Cancel();
            
            try { await clientToServer; } catch { }
            try { await serverToClient; } catch { }

            _logger.LogInformation("WebSocket proxy disconnected: src={Src}", src);
        }

        private async Task ProxyLoop(WebSocket from, WebSocket to, string direction, CancellationToken ct)
        {
            var buffer = _bufferPool.Rent(65536);
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    ValueWebSocketReceiveResult result;
                    try
                    {
                        result = await from.ReceiveAsync(new Memory<byte>(buffer), ct);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Receive error ({Direction})", direction);
                        break;
                    }

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await to.CloseAsync(WebSocketCloseStatus.NormalClosure, "Proxy closed", CancellationToken.None);
                        break;
                    }

                    try
                    {
                        await to.SendAsync(new ReadOnlyMemory<byte>(buffer, 0, result.Count), result.MessageType, result.EndOfMessage, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Send error ({Direction})", direction);
                        break;
                    }
                }
            }
            finally
            {
                _bufferPool.Return(buffer);
            }
        }
    }
}