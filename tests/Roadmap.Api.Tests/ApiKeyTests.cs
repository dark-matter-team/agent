using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;

namespace Roadmap.Api.Tests;

/// <summary>The shared X-Api-Key in front of /v1 (ai-service-contract.md, "Common rules").</summary>
public class ApiKeyTests
{
    private const string Key = "test-key";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong-key")]
    [InlineData("test-key-but-longer")]
    public async Task Missing_or_wrong_key_is_401_with_an_error_text(string? key)
    {
        using var app = CreateApp(Key);
        var response = await Post(app.CreateClient(), "/v1/generate", key);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("\"error\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Right_key_passes_the_check()
    {
        using var app = CreateApp(Key);
        var response = await Post(app.CreateClient(), "/v1/not-there", Key);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Health_needs_no_key()
    {
        using var app = CreateApp(Key);
        var response = await app.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public void Service_does_not_start_without_a_key()
    {
        using var app = CreateApp("");

        Assert.Throws<OptionsValidationException>(() => app.CreateClient());
    }

    private static WebApplicationFactory<Program> CreateApp(string key) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("Service:ApiKey", key);
            b.UseSetting("Agent:Provider", "Fake");
        });

    private static Task<HttpResponseMessage> Post(HttpClient client, string path, string? key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent("{}") };
        if (key is not null)
        {
            request.Headers.Add("X-Api-Key", key);
        }

        return client.SendAsync(request);
    }
}
