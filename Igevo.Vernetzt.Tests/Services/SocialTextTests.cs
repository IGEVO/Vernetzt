using System.Globalization;
using Igevo.Vernetzt.Core.Entities;
using Igevo.Vernetzt.Infrastructure.Services.SocialMedia;

namespace Igevo.Vernetzt.Tests.Services;

[TestClass]
public class SocialTextTests
{
    private static Event Create(string startLocal, string endLocal, bool allDay = false) => new()
    {
        Title = "Fest",
        StartUtc = Utc(startLocal),
        EndUtc = Utc(endLocal),
        IsAllDay = allDay,
        Club = new Club { Name = "Musterstadter Karnevalclub", ShortName = "MKC" }
    };

    private static DateTime Utc(string local) => TimeZoneInfo.ConvertTimeToUtc(
        DateTime.Parse(local, CultureInfo.InvariantCulture), TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"));

    [TestMethod]
    [DataRow("2026-02-07T19:11", "2026-02-07T23:00", false, "07.02.", "19:11 - 23:00 Uhr")]
    [DataRow("2026-02-07T19:11", "2026-02-08T02:00", false, "07.02.", "19:11 - 02:00 Uhr")]
    [DataRow("2026-02-07T19:11", "2026-02-08T00:00", false, "07.02.", "19:11 - 00:00 Uhr")]
    [DataRow("2026-07-04T10:00", "2026-07-05T18:00", false, "04. + 05.07.", "ab 10:00 Uhr")]
    [DataRow("2026-07-04T00:00", "2026-07-05T00:00", true, "04.07.", null)]
    [DataRow("2026-07-04T00:00", "2026-07-06T00:00", true, "04. + 05.07.", null)]
    [DataRow("2026-07-04T00:00", "2026-07-09T00:00", true, "04. - 08.07.", null)]
    [DataRow("2026-07-31T00:00", "2026-08-02T00:00", true, "31.07. + 01.08.", null)]
    // Daylight saving time starts and ends within the event.
    [DataRow("2026-03-28T00:00", "2026-03-30T00:00", true, "28. + 29.03.", null)]
    [DataRow("2026-10-25T10:00", "2026-10-25T12:00", false, "25.10.", "10:00 - 12:00 Uhr")]
    public void DateAndTime_AreFormattedLikeTheTemplates(string start, string end, bool allDay, string date, string? time)
    {
        var e = Create(start, end, allDay);

        Assert.AreEqual(date, SocialText.Date(e));
        Assert.AreEqual(time, SocialText.Time(e));
    }

    [TestMethod]
    public void ToUtc_SkippedHour_UsesNextValidTime() =>
        Assert.AreEqual(new DateTime(2026, 3, 29, 1, 30, 0), SocialText.ToUtc(new DateOnly(2026, 3, 29), new TimeOnly(2, 30)));

    [TestMethod]
    public void EventCaption_DropsLinesWithoutValueAndKeepsUnknownPlaceholders()
    {
        var e = Create("2026-07-04T00:00", "2026-07-05T00:00", allDay: true);

        var caption = SocialText.EventCaption("{titel}\n\n🕒 {uhrzeit}\n📍 {ort}\n\n{verein} {foo}\nMehr: {link}", e, null);

        Assert.AreEqual("Fest\n\nMusterstadter Karnevalclub {foo}", caption);
    }

    [TestMethod]
    public void EventCaption_PlaceholderInsideEventText_IsNotReplaced()
    {
        var e = Create("2026-07-04T00:00", "2026-07-05T00:00", allDay: true);
        e.Title = "Fest {ort}";
        e.Location = "Halle";

        Assert.AreEqual("Fest {ort}", SocialText.EventCaption("{titel}", e, null));
    }

    [TestMethod]
    public void MonthlyCaption_ListsEvents()
    {
        var e = Create("2026-02-07T19:11", "2026-02-07T23:00");
        e.Location = "Erika-Muster-Halle";

        Assert.AreEqual("Februar 2026\n07.02. Fest, 19:11 - 23:00 Uhr, Erika-Muster-Halle, MKC",
            SocialText.MonthlyCaption("{monat} {jahr}\n{termine}", new DateOnly(2026, 2, 1), [e]));
    }

    [TestMethod]
    public void CountHashtags_IgnoresAnchorsInLinks() =>
        Assert.AreEqual(2, SocialText.CountHashtags("#eppelheim und #Fest2026, https://example.org/a#b"));

    [TestMethod]
    [DataRow("<p>Musik &amp; Tanz<br>für <strong>alle</strong></p><ul><li><p>Grill</p></li><li><p>Bar</p></li></ul>", "Musik & Tanz\nfür alle\n• Grill\n\n• Bar")]
    [DataRow("Eintritt < 5 € und > 3 €", "Eintritt < 5 € und > 3 €")]
    public void ToPlainText_RemovesMarkup(string html, string expected) =>
        Assert.AreEqual(expected, SocialText.ToPlainText(html));
}
