using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Deadpostor;
using Impostor.Hazel;
using Impostor.Hazel.Dtls;
using Impostor.Hazel.Extensions;
using Impostor.Hazel.Udp;
using Microsoft.Extensions.ObjectPool;
using Serilog;
using Serilog.Events;

const int DefaultPort = 22023;
const string DefaultListenIp = "0.0.0.0";
const string StaticCacheControl = "public, max-age=86400";
const string WebsiteUrl = "https://au.niko233.top";
var configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
var config = JsonSerializer.Deserialize<ServerConfig>(File.ReadAllText(configPath), JsonSerializerOptions.Web);
if (config is null || !IPAddress.TryParse(config.PublicIp, out var publicIp) ||
    publicIp.AddressFamily != AddressFamily.InterNetwork)
{
    throw new InvalidDataException("config.json requires an IPv4 PublicIp.");
}

if (!IPAddress.TryParse(config.HttpListenIp ?? DefaultListenIp, out var httpListenIp) ||
    !IPAddress.TryParse(config.UdpListenIp ?? DefaultListenIp, out var udpListenIp) ||
    udpListenIp.AddressFamily != AddressFamily.InterNetwork)
{
    throw new InvalidDataException("config.json requires a valid HttpListenIp and an IPv4 UdpListenIp.");
}

var httpPort = config.HttpPort ?? config.ListenPort ?? DefaultPort;
var udpBasePort = config.UdpBasePort ?? config.ListenPort ?? DefaultPort;
if (httpPort is < 1 or > 65535 || udpBasePort is < 1 or > 65532)
{
    throw new InvalidDataException("config.json requires HttpPort between 1 and 65535 and UdpBasePort between 1 and 65532.");
}

var logPath = Path.Combine(Directory.GetCurrentDirectory(), "logs", "deadpostor-.log");
using var logger = new LoggerConfiguration()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .WriteTo.Console()
    .WriteTo.File(logPath, rollingInterval: RollingInterval.Day, fileSizeLimitBytes: null, retainedFileCountLimit: null)
    .CreateLogger();
Log.Logger = logger;

var httpEndpoint = new IPEndPoint(httpListenIp, httpPort);
var builder = WebApplication.CreateSlimBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddSerilog(logger);
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Listen(httpEndpoint);
});
builder.Services.AddHazel();

await using var app = builder.Build();
app.Use((context, next) =>
{
    var response = context.Response;
    response.OnStarting(() =>
    {
        response.Headers.Server = "Deadpostor";
        if (response.StatusCode == StatusCodes.Status404NotFound)
        {
            response.Headers.CacheControl = StaticCacheControl;
        }

        return Task.CompletedTask;
    });

    var path = context.Request.Path;
    if (path.StartsWithSegments("/api") ||
        path.StartsWithSegments("/x-api") ||
        path.StartsWithSegments("/public_api"))
    {
        return next(context);
    }

    response.Redirect(WebsiteUrl);
    return Task.CompletedTask;
});

var hostAddress = JsonSerializer.Serialize(new
{
    Ip = BinaryPrimitives.ReadUInt32LittleEndian(publicIp.GetAddressBytes()),
    Port = udpBasePort,
});

app.MapPost("/api/user", (TokenRequest request, HttpResponse response) =>
{
    response.Headers.CacheControl = "no-store";
    var token = new
    {
        Content = new { request.Puid, request.ClientVersion, ExpiresAt = DateTime.UtcNow.AddSeconds(10) },
        Hash = "Deadpostor",
    };
    return Results.Text(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(token)));
});

var staticRoutes = app.MapGroup(string.Empty);
staticRoutes.AddEndpointFilter((context, next) =>
{
    context.HttpContext.Response.Headers.CacheControl = StaticCacheControl;
    return next(context);
});
var staticApi = staticRoutes.MapGroup("/api");
staticApi.MapPut("/games", () => Results.Text(hostAddress, "application/json"));
staticApi.MapGet("/games", () => Results.Text("[]", "application/json"));
// Classic filter navigation needs a first filter to focus.
staticApi.MapGet("/filters", () => Results.Text("""{"filters":["Tags"]}""", "application/json"));
staticApi.MapGet("/filtertags", () => Results.Text("[]", "application/json"));
staticApi.MapGet("/games/filtered", () => Results.Text(
    """{"games":[],"metadata":{"allGamesCount":0,"matchingGamesCount":0}}""", "application/json"));
staticApi.MapGet("/games/{gameId}", () => Results.Text(
    """{"Errors":[{"Reason":"GameNotFound"}],"Game":null}""", "application/json", statusCode: 404));
staticApi.MapPost("/games", () => Results.Text("""{"Errors":[{"Reason":3}]}""", "application/json", statusCode: 404));
staticRoutes.MapGet("/x-api/games", GetPublicGames);
staticRoutes.MapGet("/public_api/games", GetPublicGames);

var readers = app.Services.GetRequiredService<ObjectPool<MessageReader>>();
using var certificate = LoadCertificate(config, publicIp);
await using var game = new UdpConnectionListener(new IPEndPoint(udpListenIp, udpBasePort), readers);
await using var auth = new DtlsConnectionListener(new IPEndPoint(udpListenIp, udpBasePort + 2), readers);
await using var fullGame = new DtlsConnectionListener(new IPEndPoint(udpListenIp, udpBasePort + 3), readers);

auth.SetCertificate(certificate);
fullGame.SetCertificate(certificate);
auth.NewConnection = GameConnection.SendZeroNonceAsync;
game.NewConnection = request => GameConnection.OnHelloAsync(request, config.KickMessages, fullDtls: false);
fullGame.NewConnection = request => GameConnection.OnHelloAsync(request, config.KickMessages, fullDtls: true);

await game.StartAsync();
await auth.StartAsync();
await fullGame.StartAsync();
await app.StartAsync();
Log.Information("Deadpostor listening on TCP {HttpEndpoint} and UDP {GameEndpoint}, {AuthEndpoint}, {FullDtlsEndpoint}",
    httpEndpoint, game.EndPoint, auth.EndPoint, fullGame.EndPoint);
await app.WaitForShutdownAsync();

static IResult GetPublicGames() => Results.Text(
    $$"""{"games":[],"regions":[{"id":"dead","name":"Deadpostor","url":"{{WebsiteUrl}}"}]}""",
    "application/json");

static X509Certificate2 LoadCertificate(ServerConfig config, IPAddress publicIp)
{
    var configuredCertificate = string.IsNullOrWhiteSpace(config.CertificatePath) ? null : config.CertificatePath;
    var configuredKey = string.IsNullOrWhiteSpace(config.KeyPath) ? null : config.KeyPath;
    var certificatePath = Path.GetFullPath(configuredCertificate ?? "server.pem", AppContext.BaseDirectory);
    var keyPath = Path.GetFullPath(configuredKey ?? "server.key", AppContext.BaseDirectory);
    if (configuredCertificate is not null || configuredKey is not null || File.Exists(certificatePath) || File.Exists(keyPath))
    {
        return X509Certificate2.CreateFromPemFile(certificatePath, keyPath);
    }

    using var rsa = RSA.Create(2048);
    var request = new CertificateRequest("CN=Deadpostor", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    var names = new SubjectAlternativeNameBuilder();
    names.AddIpAddress(publicIp);
    request.CertificateExtensions.Add(names.Build());
    var now = DateTimeOffset.UtcNow;
    return request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(1));
}

internal sealed record ServerConfig(
    string PublicIp,
    string? HttpListenIp = null,
    int? HttpPort = null,
    string? UdpListenIp = null,
    int? UdpBasePort = null,
    int? ListenPort = null,
    string? CertificatePath = null,
    string? KeyPath = null,
    IReadOnlyDictionary<string, string>? KickMessages = null);

internal sealed record TokenRequest(string Puid, int ClientVersion);
