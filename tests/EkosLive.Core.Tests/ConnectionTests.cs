using System.Text.Json.Nodes;
using EkosLive.Core;
using NUnit.Framework;

namespace EkosLive.Core.Tests;

[TestFixture]
public class ConnectionTests
{
    private const string MachineId = "0123456789abcdef0123456789abcdef";

    private static EkosLiveConnection Connect(FakeEkosLive server, string password = "secret", string observatory = "") =>
        new(new EkosLiveOptions
        {
            Server = server.Url,
            Username = "tester",
            Password = password,
            MachineId = MachineId,
            Observatory = observatory,
            MinRetry = TimeSpan.FromMilliseconds(50),
            MaxRetry = TimeSpan.FromMilliseconds(200),
            FailedRetry = TimeSpan.FromMilliseconds(300),
        });

    [Test]
    public async Task SignsInAndOpensAllThreeSocketsLikeKStars()
    {
        await using var server = new FakeEkosLive();
        await using var connection = Connect(server);
        connection.Start();

        await server.WaitFor(() => server.Connections.Count == 3, "all three sockets");
        var signIn = server.SignIns.Single();
        Assert.That((string?)signIn["username"], Is.EqualTo("tester"));
        Assert.That((string?)signIn["password"], Is.EqualTo("secret"));
        Assert.That((string?)signIn["machine_id"], Is.EqualTo(MachineId));

        var message = server.Connections.Single(c => c.Path == "/message/ekos").Query;
        Assert.That(message["version"], Is.EqualTo(EkosLiveConnection.CompatVersion));
        Assert.That(message["machine_id"], Is.EqualTo(MachineId));
        Assert.That(message["username"], Is.EqualTo("tester"));
        Assert.That(message["plan_id"], Is.EqualTo("3"));
        Assert.That(message["token"], Is.Not.Empty);
        Assert.That(message.ContainsKey("observatory"), Is.False);
        Assert.That(server.Connections.Any(c => c.Path == "/media/ekos"));
        Assert.That(server.Connections.Single(c => c.Path == "/cloud/ekos").Query["token"], Is.EqualTo(message["token"]));
        await server.WaitFor(() => connection.State == LinkState.Connected, "connected state");
    }

    [Test]
    public async Task SendsTheObservatoryNameWhenSet()
    {
        await using var server = new FakeEkosLive();
        await using var connection = Connect(server, observatory: "Backyard");
        connection.Start();
        await server.WaitFor(() => server.Connections.Count == 3, "all three sockets");
        Assert.That(server.Connections.First().Query["observatory"], Is.EqualTo("Backyard"));
    }

    [Test]
    public async Task RepliesOnlyWhileABrowserWatches()
    {
        await using var server = new FakeEkosLive();
        await using var connection = Connect(server);
        connection.Start();
        await server.WaitFor(() => connection.State == LinkState.Connected, "connected");

        Assert.That(connection.SendResponse("new_mount_state", new JsonObject()), Is.False);
        Assert.That(connection.SendEvent("new_notification", new JsonObject { ["message"] = "hi" }), Is.True);

        await server.Send("message", Commands.SetClientState, new JsonObject { ["state"] = true });
        await server.WaitFor(() => connection.ClientState, "client state");
        Assert.That(connection.SendResponse("new_mount_state", new JsonObject { ["status"] = "Idle" }), Is.True);
        Assert.That(connection.SendImage(new byte[600]), Is.True);

        await server.WaitFor(() => server.Received.Count == 2, "two text messages");
        Assert.That(server.Received.Select(r => JsonNode.Parse(r.Text)!["type"]!.ToString()),
            Is.EqualTo(new[] { "new_notification", "new_mount_state" }));
        await server.WaitFor(() => server.Binary.Count == 1, "the image");
        Assert.That(server.Binary.Single().Length, Is.EqualTo(600));
    }

    [Test]
    public async Task PassesCommandsOn()
    {
        await using var server = new FakeEkosLive();
        await using var connection = Connect(server);
        var received = new List<(string, JsonNode)>();
        connection.CommandReceived += (type, payload) => { lock (received) received.Add((type, payload)); };
        connection.Start();
        await server.WaitFor(() => connection.State == LinkState.Connected, "connected");

        await server.Send("message", Commands.MountPark, null);
        await server.Send("message", Commands.MountGotoRaDe, new JsonObject { ["ra"] = "10:00:00", ["de"] = "20" });
        await server.WaitFor(() => { lock (received) return received.Count == 2; }, "two commands");
        Assert.That(received[0].Item1, Is.EqualTo(Commands.MountPark));
        Assert.That((string?)received[1].Item2["ra"], Is.EqualTo("10:00:00"));
    }

    [Test]
    public async Task AWrongPasswordFailsAndWaitsLonger()
    {
        await using var server = new FakeEkosLive();
        await using var connection = Connect(server, password: "wrong");
        connection.Start();
        await server.WaitFor(() => connection.State == LinkState.Failed, "failed state");
        Assert.That(connection.Error, Is.EqualTo("Wrong username or password"));
        Assert.That(server.Connections, Is.Empty);
        // Retries only after FailedRetry, not at once.
        await Task.Delay(150);
        Assert.That(server.SignIns.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task ReconnectsAfterTheServerDrops()
    {
        await using var server = new FakeEkosLive();
        await using var connection = Connect(server);
        connection.Start();
        await server.WaitFor(() => server.Connections.Count == 3, "first connection");
        await server.Drop("message");
        await server.WaitFor(() => server.Connections.Count == 6, "second connection");
        Assert.That(server.SignIns.Count, Is.EqualTo(2));
    }

    [Test]
    public async Task SignsInAgainOnLogout()
    {
        await using var server = new FakeEkosLive();
        await using var connection = Connect(server);
        connection.Start();
        await server.WaitFor(() => server.Connections.Count == 3, "first connection");
        await server.Send("message", Commands.Logout, null);
        await server.WaitFor(() => server.SignIns.Count == 2 && server.Connections.Count == 6, "a new session");
    }

    [Test]
    public async Task RenewsTheSessionBeforeTheTokenEnds()
    {
        // The token ends in one hour and a bit: renewal is due almost at once.
        await using var server = new FakeEkosLive { Token = FakeEkosLive.Jwt(DateTimeOffset.UtcNow.AddHours(1).AddSeconds(1)) };
        await using var connection = Connect(server);
        connection.Start();
        await server.WaitFor(() => server.SignIns.Count >= 2, "a second sign-in");
    }

    [Test]
    public void ReadsTheTokenExpiry()
    {
        var expiry = DateTimeOffset.FromUnixTimeSeconds(2_000_000_000);
        Assert.That(EkosLiveConnection.TokenExpiry(FakeEkosLive.Jwt(expiry)), Is.EqualTo(expiry));
        Assert.That(EkosLiveConnection.TokenExpiry("not-a-jwt"), Is.Null);
    }

    [Test]
    public async Task StopsCleanly()
    {
        await using var server = new FakeEkosLive();
        var connection = Connect(server);
        connection.Start();
        await server.WaitFor(() => connection.State == LinkState.Connected, "connected");
        await connection.StopAsync();
        Assert.That(connection.State, Is.EqualTo(LinkState.Stopped));
        Assert.That(connection.SendEvent("x", null), Is.False);
    }
}
