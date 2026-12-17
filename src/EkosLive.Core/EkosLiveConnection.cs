using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace EkosLive.Core;

public enum LinkState
{
    Stopped,
    SigningIn,
    Connected,
    Offline,
    Failed,
}

/// <summary>What the bridge needs from the EkosLive connection.</summary>
public interface IEkosLiveLink
{
    /// <summary>True while the server says a browser or the App is watching.</summary>
    bool ClientState { get; }

    /// <summary>A command from the website: its type and payload.</summary>
    event Action<string, JsonNode>? CommandReceived;
    event Action<bool>? ClientStateChanged;
    event Action? Connected;

    /// <summary>A reply or state update: only sent while a browser is watching, like KStars.</summary>
    bool SendResponse(string type, JsonNode? payload);

    /// <summary>An event such as a notification: always sent.</summary>
    bool SendEvent(string type, JsonNode? payload);

    /// <summary>
    /// A preview frame on /media/ekos. Only while a browser watches, unless
    /// <paramref name="always"/>: cloud uploads need their preview first.
    /// </summary>
    bool SendImage(byte[] frame, bool always = false);

    /// <summary>A full image for cloud storage on /cloud/ekos.</summary>
    bool SendCloud(byte[] frame);
}

public sealed class EkosLiveOptions
{
    public string Server { get; init; } = "https://ekoslive.com";
    public required string Username { get; init; }
    public required string Password { get; init; }
    public required string MachineId { get; init; }
    /// <summary>Empty: the server links the PC to the user's only observatory.</summary>
    public string Observatory { get; init; } = "";

    public TimeSpan MinRetry { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan MaxRetry { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>Wait after a wrong password, so we don't hammer the server.</summary>
    public TimeSpan FailedRetry { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>Sign in again this long before the session token ends.</summary>
    public TimeSpan RenewBefore { get; init; } = TimeSpan.FromHours(1);
}

/// <summary>
/// Signs in to EkosLive and keeps the /message/ekos, /media/ekos and /cloud/ekos websockets
/// open, the way KStars does (kstars/ekos/ekoslive/nodemanager.cpp, node.cpp).
/// </summary>
public sealed class EkosLiveConnection : IEkosLiveLink, IAsyncDisposable
{
    /// <summary>
    /// The KStars version we report. The website turns features on and off by
    /// it: 3.8.2 enables the preview settings (3.7.0+) and native live
    /// stacking (3.8.2+) without newer features such as the horizon (3.8.3)
    /// that NINA can't serve. It must look like a plain version number: the
    /// server can't compare anything else.
    /// </summary>
    public const string CompatVersion = "3.8.2";

    private readonly EkosLiveOptions options;
    private readonly ILog log;
    private readonly HttpClient http;
    private readonly object sync = new();

    private CancellationTokenSource? stopSource;
    private Task? runTask;
    private CancellationTokenSource? roundSource;
    private bool restartNow;

    private Channel<Outgoing>? messageQueue;
    private Channel<Outgoing>? mediaQueue;
    private Channel<Outgoing>? cloudQueue;
    private volatile bool cloudEnabled = true;
    private volatile bool clientState;
    private volatile bool mediaEnabled = true;

    private readonly record struct Outgoing(WebSocketMessageType Type, byte[] Data);

    public EkosLiveConnection(EkosLiveOptions options, ILog? log = null, HttpMessageHandler? handler = null)
    {
        this.options = options;
        this.log = log ?? NullLog.Instance;
        http = handler == null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = TimeSpan.FromSeconds(30);
    }

    public LinkState State { get; private set; } = LinkState.Stopped;
    public string Error { get; private set; } = "";
    public bool ClientState => clientState;

    public event Action<LinkState, string>? StatusChanged;
    public event Action<string, JsonNode>? CommandReceived;
    public event Action<bool>? ClientStateChanged;
    public event Action? Connected;

    private string ServerBase => options.Server.TrimEnd('/');

    public void Start()
    {
        lock (sync)
        {
            if (runTask != null) return;
            stopSource = new CancellationTokenSource();
            var token = stopSource.Token;
            runTask = Task.Run(() => RunAsync(token));
        }
    }

    public async Task StopAsync()
    {
        Task? task;
        lock (sync)
        {
            task = runTask;
            stopSource?.Cancel();
            runTask = null;
        }
        if (task != null)
        {
            try { await task.ConfigureAwait(false); }
            catch (Exception ex) { log.Debug($"EkosLive loop ended with {ex.Message}"); }
        }
        SetStatus(LinkState.Stopped, "");
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        http.Dispose();
    }

    private void SetStatus(LinkState state, string error)
    {
        if (state == State && error == Error) return;
        State = state;
        Error = error;
        StatusChanged?.Invoke(state, error);
    }

    // ------------------------------------------------------------------
    // The connection loop: sign in, open both sockets, wait until one
    // closes or the token needs renewing, then start again.
    // ------------------------------------------------------------------

    private async Task RunAsync(CancellationToken stop)
    {
        var retry = options.MinRetry;
        while (!stop.IsCancellationRequested)
        {
            if (State != LinkState.Failed) SetStatus(LinkState.SigningIn, "");

            Session session;
            try
            {
                session = await AuthenticateAsync(stop).ConfigureAwait(false);
                log.Info($"Signed in to {ServerBase} as {session.Username}");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                var fatal = ex is SignInException { Fatal: true };
                log.Error($"EkosLive sign-in failed: {ex.Message}");
                SetStatus(fatal ? LinkState.Failed : LinkState.Offline, ex.Message);
                if (!await DelayAsync(fatal ? options.FailedRetry : retry, stop).ConfigureAwait(false)) break;
                retry = Next(retry);
                continue;
            }

            var reason = await RunSessionAsync(session, stop, () => retry = options.MinRetry).ConfigureAwait(false);
            if (stop.IsCancellationRequested) break;

            bool now;
            lock (sync) { now = restartNow; restartNow = false; }
            if (now) continue;

            log.Warn($"EkosLive connection lost: {reason}");
            SetStatus(LinkState.Offline, reason);
            if (!await DelayAsync(retry, stop).ConfigureAwait(false)) break;
            retry = Next(retry);
        }
        SetStatus(LinkState.Stopped, "");
    }

    private TimeSpan Next(TimeSpan retry) =>
        TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, options.MaxRetry.Ticks));

    private static async Task<bool> DelayAsync(TimeSpan delay, CancellationToken stop)
    {
        try
        {
            await Task.Delay(delay, stop).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Runs one connected session. Returns why it ended.</summary>
    private async Task<string> RunSessionAsync(Session session, CancellationToken stop, Action onConnected)
    {
        using var round = CancellationTokenSource.CreateLinkedTokenSource(stop);
        lock (sync)
        {
            roundSource = round;
            restartNow = false;
        }

        // Sign in again before the token ends: the server checks it on every message.
        using var renewSource = new CancellationTokenSource();
        var expiry = TokenExpiry(session.Token);
        if (expiry != null)
        {
            var delay = expiry.Value - DateTimeOffset.UtcNow - options.RenewBefore;
            if (delay < options.MinRetry) delay = options.MinRetry;
            if (delay < TimeSpan.FromDays(20)) renewSource.CancelAfter(delay);
        }
        using var renewal = renewSource.Token.Register(() =>
        {
            log.Info("EkosLive session is about to end, signing in again");
            RequestRestart();
        });

        ClientWebSocket? message = null;
        ClientWebSocket? media = null;
        ClientWebSocket? cloud = null;
        try
        {
            message = await OpenAsync("message", session, round.Token).ConfigureAwait(false);
            media = await OpenAsync("media", session, round.Token).ConfigureAwait(false);
            cloud = await OpenAsync("cloud", session, round.Token).ConfigureAwait(false);
            cloudEnabled = true;

            var messageOut = Channel.CreateUnbounded<Outgoing>(new UnboundedChannelOptions { SingleReader = true });
            var mediaOut = Channel.CreateBounded<Outgoing>(new BoundedChannelOptions(4) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
            // Full images are large: keep a few, and drop new ones rather than run out of memory.
            var cloudOut = Channel.CreateBounded<Outgoing>(new BoundedChannelOptions(4) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
            lock (sync)
            {
                messageQueue = messageOut;
                mediaQueue = mediaOut;
                cloudQueue = cloudOut;
            }

            onConnected();
            SetStatus(LinkState.Connected, "");
            Connected?.Invoke();

            var tasks = new[]
            {
                ReceiveLoopAsync("message", message, round.Token),
                ReceiveLoopAsync("media", media, round.Token),
                ReceiveLoopAsync("cloud", cloud, round.Token),
                SendLoopAsync(message, messageOut.Reader, round.Token),
                SendLoopAsync(media, mediaOut.Reader, round.Token),
                SendLoopAsync(cloud, cloudOut.Reader, round.Token),
            };
            var first = await Task.WhenAny(tasks).ConfigureAwait(false);
            return first.IsFaulted ? first.Exception!.GetBaseException().Message : "the server closed the connection";
        }
        catch (OperationCanceledException)
        {
            return "stopped";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        finally
        {
            lock (sync)
            {
                roundSource = null;
                messageQueue?.Writer.TryComplete();
                mediaQueue?.Writer.TryComplete();
                cloudQueue?.Writer.TryComplete();
                cloudQueue = null;
                messageQueue = null;
                mediaQueue = null;
            }
            if (!round.IsCancellationRequested) round.Cancel();
            await CloseAsync(message).ConfigureAwait(false);
            await CloseAsync(media).ConfigureAwait(false);
            await CloseAsync(cloud).ConfigureAwait(false);
            if (clientState)
            {
                clientState = false;
                ClientStateChanged?.Invoke(false);
            }
        }
    }

    /// <summary>End the current session and sign in again at once.</summary>
    private void RequestRestart()
    {
        lock (sync)
        {
            restartNow = true;
            roundSource?.Cancel();
        }
    }

    private sealed class SignInException : Exception
    {
        public SignInException(string message, bool fatal) : base(message) => Fatal = fatal;
        public bool Fatal { get; }
    }

    private sealed record Session(string Token, string Username, JsonObject Body);

    private async Task<Session> AuthenticateAsync(CancellationToken token)
    {
        using var response = await http.PostAsJsonAsync($"{ServerBase}/api/authenticate", new
        {
            username = options.Username,
            password = options.Password,
            machine_id = options.MachineId,
        }, token).ConfigureAwait(false);

        JsonObject? body = null;
        try
        {
            body = JsonNode.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false)) as JsonObject;
        }
        catch (JsonException)
        {
            // Handled below.
        }

        var success = body?["success"] is JsonValue s && s.TryGetValue(out bool ok) && ok;
        var sessionToken = Text(body?["token"]);
        if (!response.IsSuccessStatusCode || !success || string.IsNullOrEmpty(sessionToken))
        {
            var text = Text(body?["message"]);
            if (string.IsNullOrEmpty(text)) text = $"Sign-in failed (HTTP {(int)response.StatusCode})";
            var fatal = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
            throw new SignInException(text, fatal);
        }
        var username = Text(body!["username"]);
        return new Session(sessionToken, string.IsNullOrEmpty(username) ? options.Username : username, body);
    }

    private static string Text(JsonNode? node) => node switch
    {
        null => "",
        JsonValue v when v.TryGetValue(out string? s) => s ?? "",
        _ => node.ToJsonString(),
    };

    /// <summary>The expiry time of a JWT, or null if it has none.</summary>
    public static DateTimeOffset? TokenExpiry(string token)
    {
        try
        {
            var part = token.Split('.')[1].Replace('-', '+').Replace('_', '/');
            part = part.PadRight(part.Length + (4 - part.Length % 4) % 4, '=');
            var payload = JsonNode.Parse(Convert.FromBase64String(part));
            var exp = payload?["exp"]?.GetValue<double>();
            return exp is > 0 ? DateTimeOffset.FromUnixTimeSeconds((long)exp.Value) : null;
        }
        catch
        {
            return null;
        }
    }

    public Uri SocketUri(string node, string username, string token, JsonObject session)
    {
        var query = new List<KeyValuePair<string, string>>
        {
            new("username", username),
            new("token", token),
            new("machine_id", options.MachineId),
            new("email", Text(session["email"])),
            new("from_date", Text(session["from_date"])),
            new("to_date", Text(session["to_date"])),
            new("plan_id", Text(session["plan_id"])),
            new("type", Text(session["type"])),
            new("version", CompatVersion),
        };
        if (!string.IsNullOrEmpty(options.Observatory)) query.Add(new("observatory", options.Observatory));
        var remoteToken = Text(session["remoteToken"]);
        if (!string.IsNullOrEmpty(remoteToken)) query.Add(new("remoteToken", remoteToken));

        var baseUri = ServerBase.StartsWith("https", StringComparison.OrdinalIgnoreCase)
            ? "wss" + ServerBase[5..]
            : "ws" + ServerBase[4..];
        var text = string.Join("&", query.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}"));
        return new Uri($"{baseUri}/{node}/ekos?{text}");
    }

    private async Task<ClientWebSocket> OpenAsync(string node, Session session, CancellationToken token)
    {
        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        if (node == "media") socket.Options.DangerousDeflateOptions = new WebSocketDeflateOptions();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await socket.ConnectAsync(SocketUri(node, session.Username, session.Token, session.Body), timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        log.Info($"Connected to /{node}/ekos");
        return socket;
    }

    private static async Task CloseAsync(ClientWebSocket? socket)
    {
        if (socket == null) return;
        try
        {
            if (socket.State == WebSocketState.Open)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // The socket is going away anyway.
        }
        finally
        {
            socket.Abort();
            socket.Dispose();
        }
    }

    private async Task ReceiveLoopAsync(string node, ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (!token.IsCancellationRequested)
        {
            var result = await socket.ReceiveAsync(buffer, token).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) return;
            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage) continue;

            var isText = result.MessageType == WebSocketMessageType.Text;
            var bytes = message.ToArray();
            message.SetLength(0);
            if (!isText) continue;

            JsonObject? json;
            try
            {
                json = JsonNode.Parse(bytes) as JsonObject;
            }
            catch (JsonException)
            {
                log.Warn($"Ignoring a message on /{node} that is not JSON");
                continue;
            }
            if (json != null) HandleMessage(node, json);
        }
    }

    private static async Task SendLoopAsync(ClientWebSocket socket, ChannelReader<Outgoing> queue, CancellationToken token)
    {
        await foreach (var item in queue.ReadAllAsync(token).ConfigureAwait(false))
            await socket.SendAsync(item.Data, item.Type, true, token).ConfigureAwait(false);
        // The queue only completes when the session ends.
        await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
    }

    private void HandleMessage(string node, JsonObject message)
    {
        var type = Text(message["type"]);
        var payload = message["payload"];

        if (type is Commands.Logout or Commands.SessionExpired)
        {
            log.Warn("EkosLive ended the session, signing in again");
            RequestRestart();
            return;
        }

        if (type == Commands.SetClientState)
        {
            var state = payload?["state"] is JsonValue v && v.TryGetValue(out bool b) && b;
            if (state != clientState)
            {
                clientState = state;
                log.Debug($"Browser {(state ? "attached" : "detached")}");
                ClientStateChanged?.Invoke(state);
            }
            return;
        }

        if (type == Commands.SetBlobs && node == "media")
        {
            mediaEnabled = payload is JsonValue p && p.TryGetValue(out bool enabled) ? enabled : payload != null;
            return;
        }

        // The server stops cloud uploads with set_blobs false, for example when storage is full.
        if (type == Commands.SetBlobs && node == "cloud")
        {
            cloudEnabled = payload is JsonValue p && p.TryGetValue(out bool enabled) ? enabled : payload != null;
            log.Info($"Cloud uploads {(cloudEnabled ? "allowed" : "stopped")} by EkosLive");
            return;
        }

        try
        {
            CommandReceived?.Invoke(type, payload?.DeepClone() ?? new JsonObject());
        }
        catch (Exception ex)
        {
            log.Error($"{type} failed: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------
    // Sending
    // ------------------------------------------------------------------

    private bool Enqueue(Channel<Outgoing>? queue, Outgoing item) => queue != null && queue.Writer.TryWrite(item);

    private bool SendText(string type, JsonNode? payload)
    {
        var json = new JsonObject { ["type"] = type, ["payload"] = payload?.DeepClone() };
        Channel<Outgoing>? queue;
        lock (sync) queue = messageQueue;
        return Enqueue(queue, new Outgoing(WebSocketMessageType.Text, Encoding.UTF8.GetBytes(json.ToJsonString())));
    }

    public bool SendResponse(string type, JsonNode? payload) => clientState && SendText(type, payload);

    public bool SendEvent(string type, JsonNode? payload) => SendText(type, payload);

    public bool SendImage(byte[] frame, bool always = false)
    {
        if (!always && (!clientState || !mediaEnabled)) return false;
        Channel<Outgoing>? queue;
        lock (sync) queue = mediaQueue;
        return Enqueue(queue, new Outgoing(WebSocketMessageType.Binary, frame));
    }

    public bool SendCloud(byte[] frame)
    {
        if (!cloudEnabled) return false;
        Channel<Outgoing>? queue;
        lock (sync) queue = cloudQueue;
        return Enqueue(queue, new Outgoing(WebSocketMessageType.Binary, frame));
    }
}
