using System.Net;
using System.Text;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Downloads a report the way the report screen's Export menu does (GET /api/v1/analytics/reports/{id}/export). It checks that
/// the answer is a file a browser saves: an attachment named for its format, of that format's media type, starting as that
/// format's files start. Excel is a zip package, CSV is UTF-8 with its byte-order mark, and a PDF starts %PDF. A PDF is made
/// by <see cref="TestPdfRenderer"/>, since the test server has no browser.
/// </summary>
internal static class ReportDownloads
{
    /// <summary>The formats the Export menu offers.</summary>
    public static readonly string[] Formats = ["xlsx", "csv", "pdf"];

    /// <summary>The format the <paramref name="person"/>th person downloads the <paramref name="report"/>th report in: across three people, every report in every format.</summary>
    public static string Rotating(int person, int report) => Formats[(person + report) % Formats.Length];

    public static async Task ShouldDownloadAsync(ApiClient client, string user, string reportId, string query, string format)
    {
        var ct = TestContext.Current.CancellationToken;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/analytics/reports/{reportId}/export?format={format}&{query}");
        request.Headers.Add(TestPdfRenderer.Header, TestPdfRenderer.Made);
        using var response = await client.Http.SendAsync(request, ct);
        var file = await response.Content.ReadAsByteArrayAsync(ct);
        var what = $"{user} downloading {reportId} as {format}";
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{what}: {Encoding.UTF8.GetString(file)}");

        var (mediaType, start) = format switch
        {
            "xlsx" => ("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "PK"u8.ToArray()),
            "csv" => ("text/csv", Encoding.UTF8.GetPreamble()),
            "pdf" => ("application/pdf", "%PDF"u8.ToArray()),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Not a format of the Export menu."),
        };
        response.Content.Headers.ContentType.ShouldNotBeNull(what).MediaType.ShouldBe(mediaType, what);
        var disposition = response.Content.Headers.ContentDisposition.ShouldNotBeNull(what);
        disposition.DispositionType.ShouldBe("attachment", what);
        (disposition.FileNameStar ?? disposition.FileName).ShouldNotBeNull(what).Trim('"').ShouldEndWith($".{format}", customMessage: what);
        file.Length.ShouldBeGreaterThan(start.Length, what);
        file.AsSpan().StartsWith(start).ShouldBeTrue($"{what}: the file does not start as a {format} file does");
    }

    /// <summary>A member of staff without the report's permission gets no file of it.</summary>
    public static async Task ShouldBeRefusedAsync(ApiClient client, string user, string reportId, string query)
    {
        using var refused = await client.SendRawAsync(HttpMethod.Get, $"/api/v1/analytics/reports/{reportId}/export?format=xlsx&{query}");
        refused.StatusCode.ShouldBeOneOf([HttpStatusCode.Forbidden, HttpStatusCode.NotFound], $"{user} downloading {reportId}");
    }
}
