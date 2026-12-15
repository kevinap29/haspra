using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Haspra.Core.Common;
using Haspra.Host.Authentication;
using Haspra.Host.Services;
using Haspra.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Haspra.Tests;

public sealed class DualPortAndAuthTests : IDisposable
{
    private readonly string _tempDataDir;
    private readonly WebApplicationFactory<Program> _factory;

    public DualPortAndAuthTests()
    {
        _tempDataDir = Path.Combine(Path.GetTempPath(), "haspra-host-test-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(_tempDataDir);
        Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", _tempDataDir);
        _factory = new WebApplicationFactory<Program>();
    }

    [Fact]
    public async Task McpPort_Healthz_Discovery_AndAdmin404()
    {
        var client = _factory.CreateClient();

        var health = await client.GetAsync("http://127.0.0.1:5100/healthz");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Contains("\"status\":\"ok\"", await health.Content.ReadAsStringAsync());

        var pr = await client.GetAsync("http://127.0.0.1:5100/.well-known/oauth-protected-resource");
        Assert.Equal(HttpStatusCode.OK, pr.StatusCode);
        Assert.Contains("authorization_servers", await pr.Content.ReadAsStringAsync());

        var asMeta = await client.GetAsync("http://127.0.0.1:5100/.well-known/oauth-authorization-server");
        Assert.Equal(HttpStatusCode.OK, asMeta.StatusCode);
        var asBody = await asMeta.Content.ReadAsStringAsync();
        Assert.Contains("S256", asBody);
        Assert.DoesNotContain("/oauth/register", asBody);

        var adminOnMcp = await client.GetAsync("http://127.0.0.1:5100/admin/api/health");
        Assert.Equal(HttpStatusCode.NotFound, adminOnMcp.StatusCode);
    }

    [Fact]
    public async Task McpPort_Bearer401_Rfc9728Header_RateLimit429_AndDualAuth()
    {
        var client = _factory.CreateClient();
        _factory.Services.GetRequiredService<AuthFailureRateLimiter>().Reset();

        using var unauthReq = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5100/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", Encoding.UTF8, "application/json")
        };
        unauthReq.Headers.Add("CF-Connecting-IP", "203.0.113.10");
        var unauthRes = await client.SendAsync(unauthReq);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthRes.StatusCode);
        Assert.Contains("resource_metadata=", unauthRes.Headers.WwwAuthenticate.ToString());

        HttpResponseMessage? lastRes = null;
        for (var i = 0; i < 10; i++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5100/mcp")
            {
                Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "haspra_live_invalid");
            req.Headers.Add("CF-Connecting-IP", "203.0.113.10");
            lastRes = await client.SendAsync(req);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, lastRes!.StatusCode);
        Assert.Equal("60", lastRes.Headers.GetValues("Retry-After").First());

        using var badOriginReq = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5100/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", Encoding.UTF8, "application/json")
        };
        badOriginReq.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(badOriginReq)).StatusCode);

        var authSvc = _factory.Services.GetRequiredService<BearerTokenAuthService>();
        var oauthAt = BearerTokenAuthService.GenerateToken("haspra_at_", 32);
        var oauthRt = BearerTokenAuthService.GenerateToken("haspra_rt_", 32);
        await authSvc.AddOAuthSessionForTestingOrFlowAsync(oauthAt, oauthRt, "gemini.google.com");

        using var okReq = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5100/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json")
        };
        okReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", oauthAt);
        okReq.Headers.Add("CF-Connecting-IP", "198.51.100.7");
        var okRes = await client.SendAsync(okReq);
        Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
        var toolsJson = await okRes.Content.ReadAsStringAsync();
        Assert.Contains("list_workspaces", toolsJson);
        Assert.Contains("load_sdlc_context", toolsJson);
    }

    [Fact]
    public async Task AdminPort_RejectsDnsRebinding_CrossSite_MissingCsrf_AndEmitsZeroCors()
    {
        var client = _factory.CreateClient();
        var nonce = _factory.Services.GetRequiredService<AdminNonceProvider>().CsrfNonce;

        var okGetRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/health");
        Assert.Equal(HttpStatusCode.OK, okGetRes.StatusCode);
        Assert.False(okGetRes.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.Equal("nosniff", okGetRes.Headers.GetValues("X-Content-Type-Options").First());

        using var evilHost = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:5101/admin/api/health");
        evilHost.Headers.Host = "evil.attacker.test:5101";
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(evilHost)).StatusCode);

        using var crossSite = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:5101/admin/api/health");
        crossSite.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(crossSite)).StatusCode);

        using var noCsrf = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5101/admin/api/controls/pause")
        {
            Content = new StringContent("""{"paused":true}""", Encoding.UTF8, "application/json")
        };
        var noCsrfRes = await client.SendAsync(noCsrf);
        Assert.Equal(HttpStatusCode.Forbidden, noCsrfRes.StatusCode);
        Assert.Contains(HaspraErrorCodes.CsrfInvalid, await noCsrfRes.Content.ReadAsStringAsync());

        using var withCsrf = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5101/admin/api/controls/pause")
        {
            Content = new StringContent("""{"paused":false}""", Encoding.UTF8, "application/json")
        };
        withCsrf.Headers.Add("X-Haspra-Csrf", nonce);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(withCsrf)).StatusCode);
    }

    public void Dispose()
    {
        _factory.Dispose();
        Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", null);
        try { if (Directory.Exists(_tempDataDir)) Directory.Delete(_tempDataDir, recursive: true); } catch { }
    }
}
