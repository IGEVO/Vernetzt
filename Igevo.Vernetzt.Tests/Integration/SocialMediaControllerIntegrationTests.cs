using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Igevo.Vernetzt.Core.DTOs;
using Igevo.Vernetzt.Core.DTOs.SocialMedia;
using Igevo.Vernetzt.Core.Entities;
using Igevo.Vernetzt.Core.Enums;
using Igevo.Vernetzt.Infrastructure.Data;
using ImageMagick;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Igevo.Vernetzt.Tests.Integration;

/// <summary>
/// Social media posts: managers edit and approve, only system admins change schedule and template.
/// </summary>
[TestClass]
public sealed class SocialMediaControllerIntegrationTests
{
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _eventId = Guid.NewGuid();

    [TestInitialize]
    public async Task Setup()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Test");
            builder.ConfigureTestServices(services => services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = TestHeaderAuthenticationHandler.SchemeName;
                    options.DefaultChallengeScheme = TestHeaderAuthenticationHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, TestHeaderAuthenticationHandler>(TestHeaderAuthenticationHandler.SchemeName, _ => { }));
        });
        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VernetztDbContext>();
        db.Users.Add(new User { Id = _userId, FirstName = "A", LastName = "Admin", Email = $"a-{_userId:N}@test.local", EmailVerified = true, Claims = [UserClaim.SystemAdmin] });
        var start = DateTime.UtcNow.AddDays(5);
        db.Events.Add(new Event { Id = _eventId, Title = "Sommerfest", StartUtc = start, EndUtc = start.AddHours(2), Club = new Club { Name = "TSV", ClubType = new ClubType { Name = $"Typ {_userId:N}" } } });
        await db.SaveChangesAsync();
    }

    [TestCleanup]
    public void Cleanup()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [TestMethod]
    [DataRow("posts", null, HttpStatusCode.Forbidden)]
    [DataRow("posts", "DataReader", HttpStatusCode.Forbidden)]
    [DataRow("posts", "Manager", HttpStatusCode.OK)]
    [DataRow("settings", "Manager", HttpStatusCode.Forbidden)]
    [DataRow("settings", "SystemAdmin", HttpStatusCode.OK)]
    public async Task Access_DependsOnRole(string path, string? role, HttpStatusCode expected) =>
        Assert.AreEqual(expected, (await SendAsync(HttpMethod.Get, path, role)).StatusCode);

    [TestMethod]
    public async Task Anonymous_IsRejected()
    {
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/social-media/posts")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await _client.GetAsync($"/api/social-media/posts/{Guid.NewGuid()}/images/0")).StatusCode);
    }

    [TestMethod]
    public async Task Manager_CreatesApprovesAndDownloadsPost()
    {
        var post = await ReadAsync(await SendAsync(HttpMethod.Post, "posts", "Manager", JsonContent.Create(new CreateSocialPostDto { EventId = _eventId })));
        var image = await SendAsync(HttpMethod.Get, $"posts/{post.Id}/images/0", "Manager");
        Assert.AreEqual("image/jpeg", image.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"posts/{post.Id}/images/1", "Manager")).StatusCode);

        var approved = await ReadAsync(await SendAsync(HttpMethod.Post, $"posts/{post.Id}/approve", "Manager", JsonContent.Create(new ApproveSocialPostDto { Version = post.Version })));
        Assert.AreEqual(SocialPostStatus.Approved, approved.Status);
        Assert.AreEqual("A Admin", approved.ApprovedByName);

        var archive = await SendAsync(HttpMethod.Get, $"posts/{post.Id}/archive", "Manager");
        Assert.AreEqual("application/zip", archive.Content.Headers.ContentType?.MediaType);
    }

    [TestMethod]
    public async Task Manager_EditsPublishesDiscardsAndDeletesPosts()
    {
        var post = await ReadAsync(await SendAsync(HttpMethod.Post, "posts", "Manager", JsonContent.Create(new CreateSocialPostDto { EventId = _eventId })));
        var update = new UpdateSocialPostDto { Caption = "Neuer Text", ScheduledAtUtc = post.ScheduledAtUtc };
        post = await ReadAsync(await SendAsync(HttpMethod.Put, $"posts/{post.Id}", "Manager", JsonContent.Create(update)));
        Assert.AreEqual("Neuer Text", post.Caption);
        Assert.AreEqual(post.Version, (await ReadAsync(await SendAsync(HttpMethod.Get, $"posts/{post.Id}", "Manager"))).Version);

        var approval = JsonContent.Create(new ApproveSocialPostDto { Version = post.Version });
        await ReadAsync(await SendAsync(HttpMethod.Post, $"posts/{post.Id}/approve", "Manager", approval));
        Assert.AreEqual(SocialPostStatus.Published, (await ReadAsync(await SendAsync(HttpMethod.Post, $"posts/{post.Id}/published", "Manager"))).Status);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Delete, $"posts/{post.Id}", "Manager")).StatusCode);

        var second = await ReadAsync(await SendAsync(HttpMethod.Post, "posts", "Manager", JsonContent.Create(new CreateSocialPostDto { EventId = _eventId })));
        await ReadAsync(await SendAsync(HttpMethod.Post, $"posts/{second.Id}/discard", "Manager"));
        Assert.AreEqual(SocialPostStatus.Draft, (await ReadAsync(await SendAsync(HttpMethod.Post, $"posts/{second.Id}/reopen", "Manager"))).Status);
        await ReadAsync(await SendAsync(HttpMethod.Post, $"posts/{second.Id}/discard", "Manager"));
        Assert.AreEqual(HttpStatusCode.OK, (await SendAsync(HttpMethod.Delete, $"posts/{second.Id}", "Manager")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"posts/{second.Id}", "Manager")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"posts/{second.Id}/archive", "Manager")).StatusCode);
    }

    [TestMethod]
    public async Task Admin_SavesSettingsAndRemovesFiles()
    {
        var valid = await SendAsync(HttpMethod.Put, "settings", "SystemAdmin", JsonContent.Create(new SocialSettingsDto { EventLeadDays = [5] }));
        var saved = (await valid.Content.ReadFromJsonAsync<ApiResponse<SocialSettingsResultDto>>())!.Data!;
        CollectionAssert.AreEqual(new[] { 5 }, saved.Settings.EventLeadDays.ToArray());
        var invalid = await SendAsync(HttpMethod.Put, "settings", "SystemAdmin", JsonContent.Create(new SocialSettingsDto { EventLeadDays = [91] }));
        Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);

        Assert.AreEqual(HttpStatusCode.OK, (await SendAsync(HttpMethod.Delete, "settings/files/TitleBackground", "SystemAdmin")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Delete, "settings/files/99", "SystemAdmin")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Delete, "settings/files/TitleBackground", "Manager")).StatusCode);
    }

    [TestMethod]
    public async Task Admin_UploadsBackgroundAndSeesPreview()
    {
        using var image = new MagickImage(MagickColors.Red, 540, 675) { Format = MagickFormat.Png };
        var file = new ByteArrayContent(image.ToByteArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        var upload = await SendAsync(HttpMethod.Post, "settings/files/TitleBackground", "SystemAdmin", new MultipartFormDataContent { { file, "file", "titel.png" } });
        Assert.AreEqual(HttpStatusCode.OK, upload.StatusCode);

        var preview = await SendAsync(HttpMethod.Post, "settings/preview", "SystemAdmin", JsonContent.Create(new SocialTemplateDto()));
        var pages = (await preview.Content.ReadFromJsonAsync<ApiResponse<List<byte[]>>>())!.Data!;
        using var title = new MagickImage(pages[0]);
        using var pixels = title.GetPixels();
        Assert.IsTrue(pixels.GetPixel(10, 10).ToColor()!.R > 240);

        var invalid = await SendAsync(HttpMethod.Post, "settings/preview", "SystemAdmin", JsonContent.Create(new SocialTemplateDto { EventsX = 900 }));
        Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
        var color = await SendAsync(HttpMethod.Post, "settings/preview", "SystemAdmin", JsonContent.Create(new SocialTemplateDto { DateColor = "url(x)" }));
        Assert.AreEqual(HttpStatusCode.BadRequest, color.StatusCode);
    }

    private static async Task<SocialPostDto> ReadAsync(HttpResponseMessage response)
    {
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ApiResponse<SocialPostDto>>())!.Data!;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? role, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, $"/api/social-media/{path}") { Content = content };
        request.Headers.Add(TestHeaderAuthenticationHandler.UserIdHeaderName, _userId.ToString());
        if (role is not null) request.Headers.Add(TestHeaderAuthenticationHandler.RolesHeaderName, role);
        return await _client.SendAsync(request);
    }
}
