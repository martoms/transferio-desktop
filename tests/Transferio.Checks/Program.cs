using System.Net;
using Transferio.Preview;

static void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine("PASS: " + name);
}

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
Uri stoppedAddress;
using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
await using (var preview = await PreviewServer.StartAsync(timeout.Token))
{
    var address = stoppedAddress = preview.Address;
    Check(address.Host == "127.0.0.1" && !address.IsDefaultPort, "local-only ephemeral address");
    using var page = await client.GetAsync(address, timeout.Token);
    var html = await page.Content.ReadAsStringAsync(timeout.Token);
    Check(page.StatusCode == HttpStatusCode.OK && html.Contains("Not paired") && html.Contains("/site.css"), "bundled offline page");
    Check(!html.Contains("https://") && !html.Contains("<script") && !html.Contains("<form"), "preview has no public dependencies, scripts or transfer form");
    Check(page.Headers.CacheControl?.NoStore == true && page.Headers.GetValues("Content-Security-Policy").Single().Contains("frame-ancestors 'none'"), "no caching or framing");
    using var styles = await client.GetAsync(new Uri(address, "site.css"), timeout.Token);
    Check(styles.IsSuccessStatusCode && styles.Content.Headers.ContentType?.MediaType == "text/css", "theme served locally");
    using var head = new HttpRequestMessage(HttpMethod.Head, address);
    using var headResult = await client.SendAsync(head, timeout.Token);
    Check(headResult.IsSuccessStatusCode && (await headResult.Content.ReadAsByteArrayAsync(timeout.Token)).Length == 0, "HEAD is read-only");
    foreach (var path in new[] { "api/pair", "api/upload", ".git/config" })
    {
        using var resp = await client.GetAsync(new Uri(address, path), timeout.Token);
        Check(resp.StatusCode == HttpStatusCode.NotFound, "no exposed route: " + path);
    }
    using var change = new HttpRequestMessage(HttpMethod.Post, address);
    using var changeResult = await client.SendAsync(change, timeout.Token);
    Check(changeResult.StatusCode == HttpStatusCode.MethodNotAllowed, "reject writes");
    using var wrongHost = new HttpRequestMessage(HttpMethod.Get, address);
    wrongHost.Headers.Host = "elsewhere.invalid:" + address.Port;
    using var rejected = await client.SendAsync(wrongHost, timeout.Token);
    Check(rejected.StatusCode == HttpStatusCode.Forbidden, "reject unexpected Host");
}
try
{
    using var response = await client.GetAsync(stoppedAddress, timeout.Token);
    throw new InvalidOperationException("preview remained reachable after stop");
}
catch (HttpRequestException) { Console.WriteLine("PASS: stop releases listener"); }