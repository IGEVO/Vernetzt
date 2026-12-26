using System.IO.Compression;
using Igevo.Vernetzt.Core.Configuration;
using Igevo.Vernetzt.Core.DTOs.SocialMedia;
using Igevo.Vernetzt.Core.Entities;
using Igevo.Vernetzt.Core.Enums;
using Igevo.Vernetzt.Core.Interfaces.Repositories;
using Igevo.Vernetzt.Core.Interfaces.Services;
using Igevo.Vernetzt.Infrastructure.Data;
using Igevo.Vernetzt.Infrastructure.Services;
using Igevo.Vernetzt.Infrastructure.Services.SocialMedia;
using Igevo.Vernetzt.Infrastructure.Storage;
using Igevo.Vernetzt.Tests.TestInfrastructure;
using ImageMagick;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Igevo.Vernetzt.Tests.Services;

[TestClass]
public sealed class SocialPostServiceTests : IDisposable
{
    private readonly Guid _userId = Guid.NewGuid();
    private readonly string _storagePath = Path.Combine(Path.GetTempPath(), $"vernetzt-social-{Guid.NewGuid():N}");
    private readonly TestTime _time = new() { Now = new DateTimeOffset(2026, 1, 20, 12, 0, 0, TimeSpan.Zero) };
    private readonly Mock<IEmailService> _email = new();
    private VernetztDbContext _db = null!;
    private LocalFileStorageService _storage = null!;
    private SocialMediaSettingsService _settings = null!;
    private SocialPostService _service = null!;
    private Club _club = null!;

    private sealed class TestTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [TestInitialize]
    public async Task Setup()
    {
        _db = SqliteTestDatabase.CreateContext();
        _storage = new LocalFileStorageService(_storagePath, NullLogger<LocalFileStorageService>.Instance);
        var appSettings = new AppSettingsService(_db, NullLogger<AppSettingsService>.Instance);
        _settings = new SocialMediaSettingsService(appSettings, _storage, Mock.Of<IAuditLogRepository>());
        _email.Setup(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _service = new SocialPostService(_db, _settings, _storage, appSettings, _email.Object, Mock.Of<IAuditLogRepository>(),
            Options.Create(new AppSettings { BaseUrl = "https://app.test", PublicWebUrl = "https://portal.test/" }), _time, NullLogger<SocialPostService>.Instance);

        _club = new Club { Name = "Musterstadter Karnevalclub", ShortName = "MKC", ClubType = new ClubType { Name = "Verein" } };
        _db.Clubs.Add(_club);
        await _db.SaveChangesAsync();
        await _settings.SaveAsync(_userId, new SocialSettingsDto { Enabled = true, NotificationEmail = "social@test.local" });
    }

    public void Dispose()
    {
        _db.Dispose();
        if (Directory.Exists(_storagePath)) Directory.Delete(_storagePath, recursive: true);
    }

    private async Task<Event> AddEventAsync(string title, DateTime startUtc, bool highlight = true)
    {
        var e = new Event { Title = title, Location = "Erika-Muster-Halle", StartUtc = startUtc, EndUtc = startUtc.AddHours(3), IsHighlight = highlight, ClubId = _club.Id };
        _db.Events.Add(e);
        await _db.SaveChangesAsync();
        return e;
    }

    private async Task<EventMedia> AddMediaAsync(Event e, EventMediaType type, int sortOrder)
    {
        using var image = new MagickImage(MagickColors.Green, 300, 400) { Format = MagickFormat.Png };
        var media = new EventMedia { EventId = e.Id, Type = type, SortOrder = sortOrder, FileName = $"{type}.png", ContentType = "image/png", VariantWidths = "160", FilePath = $"event-media/{e.Id}/{type}.png" };
        await _storage.UploadFileWithExactPathAsync(new MemoryStream(image.ToByteArray()), media.FilePath);
        _db.EventMediaItems.Add(media);
        await _db.SaveChangesAsync();
        return media;
    }

    private async Task<SocialPostDto> SingleAsync(SocialPostKind kind)
    {
        var post = (await _service.GetListAsync()).Single(p => p.Kind == kind);
        return await _service.GetAsync(post.Id);
    }

    private static UpdateSocialPostDto ToUpdate(SocialPostDto post) => new()
    {
        Caption = post.Caption,
        ScheduledAtUtc = post.ScheduledAtUtc,
        Items = post.Events.Where(e => e.Selected).Select(e => new SocialPostItemDto { EventId = e.EventId }).ToList()
    };

    [TestMethod]
    public async Task Sync_CreatesDraftsOnceForDueHighlightsAndNotifies()
    {
        // Lead times 14 and 3 days: only the first one is due within the next 7 days.
        await AddEventAsync("Prunksitzung", new DateTime(2026, 2, 7, 18, 11, 0));
        await AddEventAsync("Übungsabend", new DateTime(2026, 2, 7, 18, 0, 0), highlight: false);

        await _service.SyncAsync();
        await _service.SyncAsync();

        var post = (await _service.GetListAsync()).Single();
        Assert.AreEqual(SocialPostStatus.Draft, post.Status);
        Assert.AreEqual("Prunksitzung", post.Title);
        Assert.AreEqual(new DateTime(2026, 1, 24, 9, 0, 0), post.ScheduledAtUtc);
        Assert.AreEqual(1, post.ImageCount);
        _email.Verify(e => e.SendEmailAsync("social@test.local", It.IsAny<string>(), It.Is<string>(h => h.Contains("Prunksitzung")), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        var caption = (await _service.GetAsync(post.Id)).Caption;
        StringAssert.Contains(caption, "Musterstadter Karnevalclub");
        StringAssert.Contains(caption, "https://portal.test/veranstaltungen/");
    }

    [TestMethod]
    public async Task Sync_MonthlyOverview_ContainsHighlightsAndFollowsThem()
    {
        _time.Now = new DateTimeOffset(2026, 1, 25, 12, 0, 0, TimeSpan.Zero);
        await AddEventAsync("Kinderfasching", new DateTime(2026, 2, 16, 12, 0, 0));
        // Ends in the night to February and therefore belongs to January.
        await AddEventAsync("Nachtumzug", new DateTime(2026, 1, 31, 22, 0, 0));
        await AddEventAsync("Stammtisch", new DateTime(2026, 2, 3, 18, 0, 0), highlight: false);

        await _service.SyncAsync();
        var post = await SingleAsync(SocialPostKind.MonthlyOverview);
        Assert.AreEqual("Monatsübersicht Februar 2026", post.Title);
        Assert.AreEqual(2, post.ImageCount);
        CollectionAssert.AreEqual(new[] { "Stammtisch", "Kinderfasching" }, post.Events.Select(e => e.Title).ToArray());
        CollectionAssert.AreEqual(new[] { false, true }, post.Events.Select(e => e.Selected).ToArray());

        await AddEventAsync("Prunksitzung", new DateTime(2026, 2, 7, 18, 11, 0));
        await _service.SyncAsync();
        Assert.AreEqual(2, (await _service.GetAsync(post.Id)).Events.Count(e => e.Selected));

        // Once a person chose the events, new highlights are only offered.
        var update = ToUpdate(await _service.GetAsync(post.Id));
        update.Items.RemoveAt(0);
        await _service.UpdateAsync(_userId, post.Id, update);
        await AddEventAsync("Markt", new DateTime(2026, 2, 28, 10, 0, 0));
        await _service.SyncAsync();
        CollectionAssert.AreEqual(new[] { "Kinderfasching" }, (await _service.GetAsync(post.Id)).Events.Where(e => e.Selected).Select(e => e.Title).ToArray());
    }

    [TestMethod]
    public async Task Approval_IsResetWhenEventMediaOrTemplateChanges()
    {
        var e = await AddEventAsync("Prunksitzung", new DateTime(2026, 2, 7, 18, 11, 0));
        await _service.SyncAsync();
        var post = await SingleAsync(SocialPostKind.Event);

        async Task ApproveAsync()
        {
            var current = await _service.GetAsync(post.Id);
            Assert.AreEqual(SocialPostStatus.Approved, (await _service.ApproveAsync(_userId, post.Id, current.Version)).Status);
            await _service.SyncAsync();
            Assert.AreEqual(SocialPostStatus.Approved, (await _service.GetAsync(post.Id)).Status, "An unchanged post stays approved");
        }

        async Task AssertResetAsync(string reason)
        {
            await _service.SyncAsync();
            Assert.AreEqual(SocialPostStatus.Draft, (await _service.GetAsync(post.Id)).Status, reason);
        }

        await ApproveAsync();
        e.Location = "Capri-Sonne-Halle";
        await _db.SaveChangesAsync();
        await AssertResetAsync("location");
        StringAssert.Contains((await _service.GetAsync(post.Id)).Caption, "Capri-Sonne-Halle");

        await ApproveAsync();
        await AddMediaAsync(e, EventMediaType.Poster, 0);
        await AssertResetAsync("media");

        await ApproveAsync();
        var settings = (await _settings.GetAsync()).Settings;
        settings.Template.DateColor = "#FF0000";
        await _settings.SaveAsync(_userId, settings);
        await AssertResetAsync("template");

        _email.Verify(m => m.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.Is<string>(h => h.Contains("Freigabe aufgehoben")), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [TestMethod]
    public async Task Approve_OutdatedVersion_IsRejected()
    {
        var e = await AddEventAsync("Prunksitzung", new DateTime(2026, 2, 7, 18, 11, 0));
        await _service.SyncAsync();
        var seen = await SingleAsync(SocialPostKind.Event);
        e.Title = "Abgesagt: Prunksitzung";
        await _db.SaveChangesAsync();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ApproveAsync(_userId, seen.Id, seen.Version));

        Assert.AreEqual(SocialPostStatus.Draft, (await _service.GetAsync(seen.Id)).Status);
    }

    [TestMethod]
    public async Task Update_ApprovedPost_BecomesDraftAndEditedCaptionIsKept()
    {
        var e = await AddEventAsync("Prunksitzung", new DateTime(2026, 2, 7, 18, 11, 0));
        await _service.SyncAsync();
        var post = await SingleAsync(SocialPostKind.Event);
        post = await _service.ApproveAsync(_userId, post.Id, post.Version);

        var update = ToUpdate(post);
        update.Caption = "Eigener Text";
        post = await _service.UpdateAsync(_userId, post.Id, update);
        Assert.AreEqual(SocialPostStatus.Draft, post.Status);
        Assert.IsFalse(post.NeedsReview);

        e.StartUtc = e.StartUtc.AddHours(1);
        await _db.SaveChangesAsync();
        await _service.SyncAsync();
        post = await _service.GetAsync(post.Id);
        Assert.AreEqual("Eigener Text", post.Caption);
        Assert.IsTrue(post.NeedsReview);

        update.Caption = "";
        StringAssert.Contains((await _service.UpdateAsync(_userId, post.Id, update)).Caption, "Prunksitzung");
    }

    [TestMethod]
    public async Task Approve_InvalidContent_IsRejected()
    {
        await AddEventAsync("Prunksitzung", new DateTime(2026, 2, 7, 18, 11, 0));
        await _service.SyncAsync();
        var post = await SingleAsync(SocialPostKind.Event);

        foreach (var caption in new[] { new string('x', 2201), string.Join(' ', Enumerable.Range(0, 31).Select(i => $"#tag{i}")) })
        {
            var update = ToUpdate(post);
            update.Caption = caption;
            post = await _service.UpdateAsync(_userId, post.Id, update);
            Assert.HasCount(1, post.BlockingReasons);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ApproveAsync(_userId, post.Id, post.Version));
        }
    }

    [TestMethod]
    public async Task EndedEvent_CannotBeApprovedAndDraftIsDiscarded()
    {
        await AddEventAsync("Prunksitzung", new DateTime(2026, 2, 7, 18, 11, 0));
        await _service.SyncAsync();
        var post = await SingleAsync(SocialPostKind.Event);
        _time.Now = new DateTimeOffset(2026, 2, 8, 0, 0, 0, TimeSpan.Zero);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ApproveAsync(_userId, post.Id, post.Version));
        await _service.SyncAsync();

        Assert.AreEqual(SocialPostStatus.Discarded, (await _service.GetAsync(post.Id)).Status);
    }

    [TestMethod]
    public async Task Sync_HighlightRemovedOrEventDeleted_RemovesOpenPostWithImages()
    {
        var first = await AddEventAsync("Prunksitzung", new DateTime(2026, 2, 7, 18, 11, 0));
        var second = await AddEventAsync("Umzug", new DateTime(2026, 2, 7, 12, 0, 0));
        await _service.SyncAsync();
        Assert.HasCount(2, await _service.GetListAsync());

        first.IsHighlight = false;
        await _db.SaveChangesAsync();
        // Bypasses the change tracker like the cleanup job does.
        await _db.Events.Where(e => e.Id == second.Id).ExecuteDeleteAsync();
        _db.ChangeTracker.Clear();
        await _service.SyncAsync();

        Assert.IsEmpty(await _service.GetListAsync());
        Assert.IsEmpty(Directory.GetFiles(_storagePath, "*.jpg", SearchOption.AllDirectories));
    }

    [TestMethod]
    public async Task Discarded_IsNotCreatedAgainAndCanBeReopened()
    {
        await AddEventAsync("Prunksitzung", new DateTime(2026, 2, 7, 18, 11, 0));
        await _service.SyncAsync();
        var post = await SingleAsync(SocialPostKind.Event);

        await _service.DiscardAsync(_userId, post.Id);
        await _service.SyncAsync();

        Assert.AreEqual(SocialPostStatus.Discarded, (await _service.GetListAsync()).Single().Status);
        Assert.AreEqual(SocialPostStatus.Draft, (await _service.ReopenAsync(_userId, post.Id)).Status);
    }

    [TestMethod]
    public async Task Delete_OnlyDiscarded_RemovesContentAndIsNotCreatedAgain()
    {
        await AddEventAsync("Prunksitzung", new DateTime(2026, 2, 7, 18, 11, 0));
        // Both the event post (3 days before) and the monthly overview are due.
        _time.Now = new DateTimeOffset(2026, 1, 28, 12, 0, 0, TimeSpan.Zero);
        await _service.SyncAsync();
        var posts = await _service.GetListAsync();
        Assert.HasCount(2, posts);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.DeleteAsync(_userId, posts[0].Id));

        foreach (var post in posts)
        {
            await _service.DiscardAsync(_userId, post.Id);
            await _service.DeleteAsync(_userId, post.Id);
            await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => _service.GetAsync(post.Id));
        }

        await _service.SyncAsync();
        Assert.IsEmpty(await _service.GetListAsync());
        Assert.IsEmpty(Directory.GetFiles(_storagePath, "*.jpg", SearchOption.AllDirectories));
        Assert.IsTrue(await _db.SocialPosts.AsNoTracking().AllAsync(p => p.Caption == "" && p.Status == SocialPostStatus.Deleted));

        // By hand the month can still be created.
        var created = await _service.CreateAsync(_userId, new CreateSocialPostDto { Month = new DateOnly(2026, 2, 1) });
        Assert.AreEqual(SocialPostStatus.Draft, created.Status);
    }

    [TestMethod]
    public async Task MarkPublished_RequiresApproval_AndPublishedPostSurvivesEventDeletion()
    {
        var e = await AddEventAsync("Prunksitzung", new DateTime(2026, 2, 7, 18, 11, 0));
        await _service.SyncAsync();
        var post = await SingleAsync(SocialPostKind.Event);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.MarkPublishedAsync(_userId, post.Id));

        await _service.ApproveAsync(_userId, post.Id, post.Version);
        await _service.MarkPublishedAsync(_userId, post.Id);
        await _db.Events.Where(x => x.Id == e.Id).ExecuteDeleteAsync();
        _db.ChangeTracker.Clear();
        await _service.SyncAsync();

        Assert.AreEqual(SocialPostStatus.Published, (await _service.GetAsync(post.Id)).Status);
    }

    [TestMethod]
    public async Task EventMedia_PosterFirst_CanBeExcluded_BrokenFileIsReported()
    {
        var e = await AddEventAsync("Prunksitzung", new DateTime(2026, 2, 7, 18, 11, 0));
        var cover = await AddMediaAsync(e, EventMediaType.Cover, 0);
        var poster = await AddMediaAsync(e, EventMediaType.Poster, 1);
        var broken = await AddMediaAsync(e, EventMediaType.Image, 2);
        await _storage.DeleteFileAsync(broken.FilePath);

        await _service.SyncAsync();
        var post = await SingleAsync(SocialPostKind.Event);
        CollectionAssert.AreEqual(new[] { poster.Id, cover.Id, broken.Id }, post.Media.Select(m => m.Id).ToArray());
        Assert.AreEqual(2, post.ImageCount);
        Assert.HasCount(1, post.Warnings);

        var update = ToUpdate(post);
        update.ExcludedMediaIds = [cover.Id, broken.Id];
        post = await _service.UpdateAsync(_userId, post.Id, update);
        Assert.AreEqual(1, post.ImageCount);
        Assert.IsEmpty(post.Warnings);

        using var archive = new ZipArchive(new MemoryStream(await _service.GetArchiveAsync(post.Id)));
        CollectionAssert.AreEqual(new[] { "01.jpg", "text.txt" }, archive.Entries.Select(x => x.Name).ToArray());
    }

    [TestMethod]
    public async Task Create_ByHand_WorksWhileDisabled_ButOnlyOncePerMonthAndNotForThePast()
    {
        await _settings.SaveAsync(_userId, new SocialSettingsDto { Enabled = false });
        var e = await AddEventAsync("Stammtisch", new DateTime(2026, 1, 22, 18, 0, 0), highlight: false);
        await _service.SyncAsync();
        Assert.IsEmpty(await _service.GetListAsync());

        var post = await _service.CreateAsync(_userId, new CreateSocialPostDto { EventId = e.Id });
        Assert.AreEqual(new DateTime(2026, 1, 21, 9, 0, 0), post.ScheduledAtUtc);
        await _service.SyncAsync();
        Assert.HasCount(1, await _service.GetListAsync(), "Posts created by hand do not need a highlight");

        var month = await _service.CreateAsync(_userId, new CreateSocialPostDto { Month = new DateOnly(2026, 2, 15) });
        Assert.HasCount(1, month.BlockingReasons);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateAsync(_userId, new CreateSocialPostDto { Month = new DateOnly(2026, 2, 1) }));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateAsync(_userId, new CreateSocialPostDto { Month = new DateOnly(2025, 12, 1) }));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateAsync(_userId, new CreateSocialPostDto()));
    }

    [TestMethod]
    public async Task ShortTexts_ReplaceTextInImageOnly()
    {
        var e = await AddEventAsync(string.Concat(Enumerable.Repeat("Jubiläumsveranstaltung ", 8)).Trim(), new DateTime(2026, 2, 7, 18, 11, 0));
        await _service.SyncAsync();
        var post = await SingleAsync(SocialPostKind.Event);
        Assert.HasCount(1, post.Warnings);

        var update = ToUpdate(post);
        update.Items[0].ShortTitle = "Jubiläum";
        post = await _service.UpdateAsync(_userId, post.Id, update);

        Assert.IsEmpty(post.Warnings);
        StringAssert.Contains(post.Caption, e.Title);
    }

    [TestMethod]
    public async Task Fonts_CustomFontIsUsed_InvalidFileIsRejected()
    {
        var before = await _settings.RenderPreviewAsync(new SocialTemplateDto());
        await using (var font = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "Jost-400-BookItalic.ttf")))
            await _settings.SaveAssetAsync(_userId, SocialAsset.BoldFont, font);
        var after = await _settings.RenderPreviewAsync(new SocialTemplateDto());
        CollectionAssert.AreNotEqual(before[0], after[0]);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _settings.SaveAssetAsync(_userId, SocialAsset.BoldFont, new MemoryStream("no font"u8.ToArray())));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _settings.SaveAssetAsync(_userId, SocialAsset.BoldFont, new MemoryStream([0, 1, 0, 0, .. new byte[200]])));

        await _settings.DeleteAssetAsync(_userId, SocialAsset.BoldFont);
        CollectionAssert.AreEqual(before[0], (await _settings.RenderPreviewAsync(new SocialTemplateDto()))[0]);
    }
}
