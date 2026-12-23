using System.Text;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// ASVS V3.5.4, for files: each address sends only its own app's, however a path spells the way to another's. The gate and
/// the file lookup as the server runs them, over a web root with a page and a script of each app.
/// </summary>
public sealed class AppFilesTests : IDisposable
{
    private const int Staff = 7360;
    private const int Portal = 7361;
    private const int Executive = 7363;

    private readonly DirectoryInfo _webRoot = Directory.CreateTempSubdirectory("hc360-app-files-");
    private readonly ServiceProvider _services;
    private readonly RequestDelegate _server;

    public AppFilesTests()
    {
        foreach (var (folder, name) in new[] { ("", "staff app"), ("portal", "portal"), ("executive", "dashboard") })
        {
            var app = _webRoot.CreateSubdirectory(Path.Combine(".", folder));
            File.WriteAllText(Path.Combine(app.FullName, "index.html"), $"the {name}'s page");
            File.WriteAllText(Path.Combine(app.CreateSubdirectory("assets").FullName, "index-1a2b.js"), $"the {name}'s script");
        }

        var environment = Substitute.For<IWebHostEnvironment>();
        environment.EnvironmentName.Returns("Production");
        environment.WebRootFileProvider.Returns(new PhysicalFileProvider(_webRoot.FullName));
        _services = new ServiceCollection()
            .AddLogging()
            .AddHttpClient()
            .AddSingleton(environment)
            .AddSingleton<IHostEnvironment>(environment)
            .AddSingleton(TimeProvider.System)
            .AddSingleton(Options.Create(new PlatformOptions { ExecutiveDashboard = new() { Enabled = true } }))
            .AddSingleton<CloudflareAccess>()
            .BuildServiceProvider();
        _server = new ApplicationBuilder(_services).UseListenerGate().UseAppFiles().Build();
    }

    public void Dispose()
    {
        _services.Dispose();
        _webRoot.Delete(recursive: true);
    }

    [Theory]
    [InlineData(Staff, "/", "the staff app's page")]
    [InlineData(Staff, "/index.html", "the staff app's page")]
    [InlineData(Staff, "/assets/index-1a2b.js", "the staff app's script")]
    [InlineData(Portal, "/portal/", "the portal's page")]
    [InlineData(Portal, "/portal/assets/index-1a2b.js", "the portal's script")]
    [InlineData(Executive, "/executive/", "the dashboard's page")]
    [InlineData(Executive, "/executive/assets/index-1a2b.js", "the dashboard's script")]
    public async Task Each_address_sends_its_own_apps_files(int port, string path, string file)
    {
        var (status, sent, _) = await GetAsync(port, path);

        status.ShouldBe(StatusCodes.Status200OK);
        sent.ShouldBe(file);
    }

    // The paths as the server has them, once it has decoded %5C. Only Windows takes any of these for the other app's file.
    [Theory]
    [InlineData(Executive, @"/executive/..\index.html")]
    [InlineData(Executive, @"/executive/..\assets\index-1a2b.js")]
    [InlineData(Executive, @"/executive/assets/..\..\index.html")]
    [InlineData(Executive, @"/executive/..\portal\index.html")]
    [InlineData(Executive, @"/executive/..\")]
    [InlineData(Executive, @"/executive/..\/")]
    [InlineData(Executive, @"/api/v1/executive/..\..\..\index.html")]
    [InlineData(Portal, @"/portal/..\index.html")]
    [InlineData(Portal, @"/portal/..\assets\index-1a2b.js")]
    [InlineData(Portal, @"/portal/..\executive\index.html")]
    [InlineData(Staff, @"/portal\index.html")]
    [InlineData(Staff, @"/assets/..\executive\index.html")]
    [InlineData(Staff, "/portal./index.html")]
    [InlineData(Staff, "/portal.")]
    [InlineData(Staff, "/executive./assets/index-1a2b.js")]
    [InlineData(Staff, "/EXECUT~1/index.html")]
    public async Task No_address_sends_another_apps_files_however_the_path_is_spelled(int port, string path)
    {
        var (status, sent, _) = await GetAsync(port, path);

        status.ShouldBe(StatusCodes.Status404NotFound);
        sent.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("/executive/assets/index-1a2b.js", "text/javascript; charset=utf-8", "public, max-age=31536000, immutable")]
    [InlineData("/executive/index.html", "text/html; charset=utf-8", "no-cache")]
    public async Task A_script_is_kept_for_a_year_and_a_page_is_asked_for_again_each_time(string path, string type, string caching)
    {
        var (_, _, headers) = await GetAsync(Executive, path);

        headers.ContentType.ToString().ShouldBe(type);
        headers.CacheControl.ToString().ShouldBe(caching);
    }

    private async Task<(int Status, string Sent, IHeaderDictionary Headers)> GetAsync(int port, string path)
    {
        using var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = _services };
        context.Connection.LocalPort = port;
        context.Request.Method = HttpMethods.Get;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("hc360.local", port);
        context.Request.Path = path;
        context.Response.Body = body;

        await _server(context);

        return (context.Response.StatusCode, Encoding.UTF8.GetString(body.ToArray()), context.Response.Headers);
    }
}
