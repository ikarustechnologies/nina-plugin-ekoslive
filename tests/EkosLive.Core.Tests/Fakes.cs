using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using EkosLive.Core;

namespace EkosLive.Core.Tests;

/// <summary>An in-memory EkosLive link that records what the bridge sends.</summary>
public sealed class FakeLink : IEkosLiveLink
{
    public bool ClientState { get; private set; }
    public event Action<string, JsonNode>? CommandReceived;
    public event Action<bool>? ClientStateChanged;
    public event Action? Connected;

    public ConcurrentQueue<(string Type, JsonNode? Payload)> Sent { get; } = new();
    public ConcurrentQueue<byte[]> Images { get; } = new();

    public void Attach()
    {
        ClientState = true;
        ClientStateChanged?.Invoke(true);
    }

    public void Connect() => Connected?.Invoke();

    /// <summary>Send a command the way the website does, as parsed JSON.</summary>
    public void Command(string type, string payload = "{}") => CommandReceived?.Invoke(type, JsonNode.Parse(payload)!);

    public bool SendResponse(string type, JsonNode? payload)
    {
        if (!ClientState) return false;
        Sent.Enqueue((type, payload?.DeepClone()));
        return true;
    }

    public bool SendEvent(string type, JsonNode? payload)
    {
        Sent.Enqueue((type, payload?.DeepClone()));
        return true;
    }

    public bool SendImage(byte[] frame)
    {
        if (!ClientState) return false;
        Images.Enqueue(frame);
        return true;
    }

    public List<JsonNode?> All(string type) => Sent.Where(s => s.Type == type).Select(s => s.Payload).ToList();

    public async Task<JsonNode?> WaitFor(string type, Func<JsonNode?, bool>? match = null, int timeoutMs = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < until)
        {
            foreach (var (t, p) in Sent)
                if (t == type && (match == null || match(p))) return p;
            await Task.Delay(10);
        }
        throw new TimeoutException($"No {type} was sent");
    }
}

/// <summary>A NINA with a mount, a camera and a filter wheel, recording the calls it gets.</summary>
public sealed class FakeNina : INinaEquipment
{
    public string Version => "NINA 3.2.0.9001";

    public MountSnapshot? Mount { get; set; } = new()
    {
        Name = "Mount Simulator",
        Connected = true,
        RaJNow = 150,
        DecJNow = 20,
        RaJ2000 = 149.7,
        DecJ2000 = 20.1,
        SiderealTime = 11,
        TrackingEnabled = true,
        TrackingMode = "Sidereal",
        PierSide = 1,
    };

    public CameraSnapshot? Camera { get; set; } = new()
    {
        Name = "Camera Simulator",
        Connected = true,
        XSize = 4000,
        YSize = 3000,
        PixelSize = 3.76,
        CanSetTemperature = true,
        Temperature = 10,
        CanSetGain = true,
        CanGetGain = true,
        Gain = 100,
        GainMax = 300,
    };

    public FilterWheelSnapshot? FilterWheel { get; set; } = new()
    {
        Name = "Filter Wheel Simulator",
        Connected = true,
        Filters = new[] { "L", "R", "G", "B" },
        SelectedIndex = 0,
    };

    public event Action? Changed;
    public event Action<PreviewImage>? ImageReady;

    public ConcurrentQueue<string> Calls { get; } = new();
    public ConcurrentQueue<CaptureRequest> Captures { get; } = new();
    public TimeSpan CaptureTime { get; set; } = TimeSpan.FromMilliseconds(20);

    public void RaiseChanged() => Changed?.Invoke();

    public Task ConnectAsync(DeviceKind kind) => Record($"connect {kind}");
    public Task DisconnectAsync(DeviceKind kind) => Record($"disconnect {kind}");
    public Task SlewAsync(double ra, double dec, bool j2000, CancellationToken token) => Record($"slew {ra:F3} {dec:F3} {(j2000 ? "J2000" : "JNow")}");
    public Task SyncAsync(double ra, double dec, bool j2000) => Record($"sync {ra:F3} {dec:F3} {(j2000 ? "J2000" : "JNow")}");
    public Task StopSlewAsync() => Record("stop");
    public Task ParkAsync(CancellationToken token) => Record("park");
    public Task UnparkAsync(CancellationToken token) => Record("unpark");
    public Task SetTrackingAsync(string mode) => Record($"tracking {mode}");
    public Task CoolAsync(double temperature) => Record($"cool {temperature}");
    public Task WarmAsync() => Record("warm");
    public Task SetBinningAsync(int x, int y) => Record($"bin {x}x{y}");
    public Task ChangeFilterAsync(int index, CancellationToken token) => Record($"filter {index}");

    public void AbortExposure() => Calls.Enqueue("abort");

    public async Task CaptureAsync(CaptureRequest request, CancellationToken token)
    {
        Captures.Enqueue(request);
        await Task.Delay(CaptureTime, token);
        ImageReady?.Invoke(new PreviewImage
        {
            Jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 },
            Width = 1920,
            Height = 1440,
            Exposure = request.Exposure,
            BinX = request.BinX,
            BinY = request.BinY,
            Gain = request.Gain ?? 0,
            PixelSize = 3.76,
        });
    }

    private Task Record(string call)
    {
        Calls.Enqueue(call);
        return Task.CompletedTask;
    }

    public async Task WaitForCall(string call, int timeoutMs = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < until)
        {
            if (Calls.Contains(call)) return;
            await Task.Delay(10);
        }
        throw new TimeoutException($"NINA never got \"{call}\". It got: {string.Join(", ", Calls)}");
    }
}

/// <summary>
/// A small EkosLive server: /api/authenticate and the /message/ekos and
/// /media/ekos websockets, like the real one.
/// </summary>
public sealed class FakeEkosLive : IAsyncDisposable
{
    private readonly HttpListener listener = new();
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentDictionary<string, WebSocket> sockets = new();

    public FakeEkosLive(string password = "secret", string token = "")
    {
        Password = password;
        Token = token;
        var port = FreePort();
        Url = $"http://127.0.0.1:{port}";
        listener.Prefixes.Add(Url + "/");
        listener.Start();
        _ = Task.Run(AcceptLoop);
    }

    public string Url { get; }
    public string Password { get; }
    /// <summary>Session token to hand out. Empty: a JWT that lasts a day.</summary>
    public string Token { get; set; }

    public ConcurrentQueue<JsonObject> SignIns { get; } = new();
    public ConcurrentQueue<(string Path, Dictionary<string, string> Query)> Connections { get; } = new();
    public ConcurrentQueue<(string Node, string Text)> Received { get; } = new();
    public ConcurrentQueue<byte[]> Binary { get; } = new();

    private static int FreePort()
    {
        var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        return port;
    }

    public static string Jwt(DateTimeOffset expiry)
    {
        static string Part(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{Part("{\"alg\":\"none\"}")}.{Part($"{{\"exp\":{expiry.ToUnixTimeSeconds()}}}")}.sig";
    }

    private async Task AcceptLoop()
    {
        while (!stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch
            {
                return;
            }
            _ = Task.Run(() => Handle(context));
        }
    }

    private async Task Handle(HttpListenerContext context)
    {
        var path = context.Request.Url!.AbsolutePath;
        if (path == "/api/authenticate")
        {
            using var reader = new StreamReader(context.Request.InputStream);
            var body = JsonNode.Parse(await reader.ReadToEndAsync())!.AsObject();
            SignIns.Enqueue(body);
            var ok = (string?)body["password"] == Password;
            context.Response.StatusCode = ok ? 200 : 401;
            var answer = ok
                ? new JsonObject { ["success"] = true, ["token"] = Token == "" ? Jwt(DateTimeOffset.UtcNow.AddDays(1)) : Token, ["username"] = body["username"]!.DeepClone(), ["plan_id"] = 3 }
                : new JsonObject { ["success"] = false, ["message"] = "Wrong username or password" };
            var bytes = Encoding.UTF8.GetBytes(answer.ToJsonString());
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
            return;
        }

        if (context.Request.IsWebSocketRequest && (path == "/message/ekos" || path == "/media/ekos"))
        {
            var query = context.Request.QueryString.AllKeys.Where(k => k != null).ToDictionary(k => k!, k => context.Request.QueryString[k]!);
            var ws = (await context.AcceptWebSocketAsync(null)).WebSocket;
            var node = path.Split('/')[1];
            sockets[node] = ws;
            Connections.Enqueue((path, query));
            var buffer = new byte[1 << 20];
            try
            {
                while (ws.State == WebSocketState.Open)
                {
                    using var message = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await ws.ReceiveAsync(buffer, stop.Token);
                        message.Write(buffer, 0, result.Count);
                    } while (!result.EndOfMessage);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    if (result.MessageType == WebSocketMessageType.Text) Received.Enqueue((node, Encoding.UTF8.GetString(message.ToArray())));
                    else Binary.Enqueue(message.ToArray());
                }
            }
            catch
            {
                // Closed.
            }
            return;
        }

        context.Response.StatusCode = 404;
        context.Response.Close();
    }

    public async Task Send(string node, string type, JsonNode? payload)
    {
        var text = new JsonObject { ["type"] = type, ["payload"] = payload }.ToJsonString();
        await sockets[node].SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);
    }

    /// <summary>Close the socket from the server side, like a server restart.</summary>
    public Task Drop(string node) =>
        sockets[node].CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, "restart", CancellationToken.None);

    public async Task WaitFor(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < until)
        {
            if (condition()) return;
            await Task.Delay(10);
        }
        throw new TimeoutException($"Timed out waiting for {what}");
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        foreach (var ws in sockets.Values) ws.Abort();
        listener.Stop();
        listener.Close();
        await Task.CompletedTask;
    }
}
