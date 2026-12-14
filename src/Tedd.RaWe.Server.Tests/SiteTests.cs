using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Tedd.RaWe.Web;

namespace Tedd.RaWe.Server.Tests;

public class SiteTests
{
    [Fact]
    public async Task RazorFormValidatesAntiforgeryAndEncodesUserInput()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(Site).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseRaWe().UseUrls("http://127.0.0.1:0");
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        Site.ConfigureServices(builder.Services);
        await using var app = builder.Build();
        Site.Configure(app);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(10) };

        var page = await client.GetStringAsync("/");
        Assert.Contains("<h1>RaWe HTTP server</h1>", page);
        var token = Regex.Match(page, """name="__RequestVerificationToken"[^>]+value="([^"]+)""");
        Assert.True(token.Success);
        var fields = new Dictionary<string, string> { ["Name"] = "<Ada>" };
        using var rejected = await client.PostAsync("/", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value);
        using var accepted = await client.PostAsync("/", new FormUrlEncodedContent(fields));
        accepted.EnsureSuccessStatusCode();
        Assert.Contains("Hello, &lt;Ada&gt;!", await accepted.Content.ReadAsStringAsync());

        var greeting = await client.GetFromJsonAsync<Dictionary<string, string>>("/api/greetings/Ada");
        Assert.Equal("Hello, Ada!", greeting!["greeting"]);
        using var css = await client.GetAsync("/site.css");
        css.EnsureSuccessStatusCode();
        Assert.Equal("text/css", css.Content.Headers.ContentType!.MediaType);
        using var range = new HttpRequestMessage(HttpMethod.Get, "/site.css");
        range.Headers.Range = new(0, 3);
        using var partial = await client.SendAsync(range);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal("body", await partial.Content.ReadAsStringAsync());
    }
}
