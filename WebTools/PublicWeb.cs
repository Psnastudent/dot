using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Dot.WebTools;

// No cookies, auth, file access or redirects. Connect to the exact public DNS
// result that was checked, with HTTPS certificate verification still handled by .NET.
internal sealed class PublicWeb : IDisposable
{
    readonly HttpClient client;
    internal PublicWeb(HttpMessageHandler? handler = null)
    {
        client = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
            ConnectCallback = Connect, AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        })
        {
            MaxResponseContentBufferSize = 3 * 1024 * 1024,
            Timeout = TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DotDesktop/1.0 (Windows personal research tool)");
    }

    internal static bool PublicAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var b = ip.GetAddressBytes();
        if (b.Length == 16)
            return (b[0] & 0xe0) == 0x20 && !(b[0] == 0x20 && (b[1] == 0x02 ||
                b[1] == 0x01 && (b[2] == 0 || b[2] == 0x0d && b[3] == 0xb8)));
        return b[0] switch
        {
            0 or 10 or 127 or >= 224 => false,
            100 when b[1] is >= 64 and <= 127 => false,
            169 when b[1] == 254 => false,
            172 when b[1] is >= 16 and <= 31 => false,
            192 when b[1] is 0 or 168 || b[1] == 88 && b[2] == 99 => false,
            198 when b[1] is 18 or 19 || b[1] == 51 && b[2] == 100 => false,
            203 when b[1] == 0 && b[2] == 113 => false,
            _ => true
        };
    }

    static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        var allowed = addresses.Where(PublicAddress).ToArray();
        if (allowed.Length == 0) throw new HttpRequestException("A public address is required.");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, 443, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    internal async Task<string> GetAsync(Uri address, bool html, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort || address.UserInfo.Length != 0)
            throw new InvalidOperationException("Only public HTTPS pages are supported.");
        using var response = await client.GetAsync(address, ct).ConfigureAwait(false);
        if ((int)response.StatusCode is >= 300 and < 400)
            throw new InvalidOperationException("This address redirects. Use the final page URL directly.");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"{address.IdnHost} returned HTTP {(int)response.StatusCode}.");
        string? type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        if (html ? type != "text/html" : (type != "application/json" && type?.EndsWith("+json", StringComparison.Ordinal) != true))
            throw new InvalidOperationException(html ? "The address must return an HTML page." : "Unexpected research data.");
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    public void Dispose() => client.Dispose();
}
