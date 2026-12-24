using System.Net;
using System.Net.Sockets;
using System.Text;
using BoldIdp.Application.Exports.Connectors;
using BoldIdp.Application.Integrations;
using BoldIdp.Infrastructure.Integrations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>Work item 0001: the HTTP clients the application really uses for REST destinations stay at the address that was configured.</summary>
public sealed class RestRedirectTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    // This computer is never an allowed server, so the name answers with a public address and the connection to it is made to the test server.
    private readonly List<string> _dialed = [];
    private EndPoint? _server;

    public RestRedirectTests(WebApplicationFactory<Program> factory) => _factory = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
    {
        s.AddSingleton(new RestHostPolicy(new RestHostOptions(), (_, _) => Task.FromResult(new[] { IPAddress.Parse("203.0.113.5") })));
        s.AddSingleton(new RestDial(async (address, port, ct) =>
        {
            _dialed.Add(address.ToString());
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(_server!, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }));
    }));

    [Fact]
    public async Task The_clients_of_REST_destinations_do_not_follow_a_redirect()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        _server = server.LocalEndpoint;
        var address = $"http://rest.example.test:{((IPEndPoint)server.LocalEndpoint).Port}";
        var paths = new List<string>();
        using var stop = new CancellationTokenSource();
        var serving = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await server.AcceptTcpClientAsync(stop.Token);
                var stream = client.GetStream();
                var buffer = new byte[8192];
                var read = await stream.ReadAsync(buffer, stop.Token);
                var path = Encoding.ASCII.GetString(buffer, 0, read).Split(' ')[1];
                paths.Add(path);
                var head = path == "/final" ? "HTTP/1.1 200 OK" : $"HTTP/1.1 302 Found\r\nLocation: {address}/final";
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"{head}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), stop.Token);
            }
        });

        using var scope = _factory.Services.CreateScope();
        using var destination = scope.ServiceProvider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(RestDestinationDispatcher));
        using var answer = await destination.GetAsync(address + "/destination");
        Assert.Equal(HttpStatusCode.Found, answer.StatusCode);

        var connector = scope.ServiceProvider.GetRequiredService<IDestinationConnector>();
        var response = await connector.ExecuteAsync(new ConnectorRequest("POST", new Uri(address + "/connector"), new Dictionary<string, string>(), "{}", "application/json", Guid.NewGuid(), "c", TimeSpan.FromSeconds(10)));
        Assert.Equal(302, response.StatusCode);
        Assert.Contains("Redirects are not followed", connector.ParseResponse(response).FailureReason);

        Assert.Equal(["/destination", "/connector"], paths);
        Assert.Equal(["203.0.113.5", "203.0.113.5"], _dialed); // both clients check the address and connect to the checked one
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => serving);
    }
}
