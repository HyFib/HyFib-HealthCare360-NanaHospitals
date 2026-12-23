using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.StaticFiles;

namespace HyFib.HealthCare360.Platform.Http;

/// <summary>Sends the web apps' files from the web root: the staff app's, the patient portal's and the executive dashboard's.</summary>
public static partial class AppFiles
{
    /// <summary>
    /// Sends each file by its own name alone. An address serves only its own app, told by the folders a path starts with
    /// (<see cref="ListenerPaths"/>), but Windows finds a file by other spellings too: a backslash for a slash
    /// (<c>/portal/..\index.html</c> is the staff app's page), a dot after a folder's name (<c>/portal./</c>), and a folder's
    /// short name (<c>/EXECUT~1/</c>). By those, one app's files would come from another's address, so no file is looked for:
    /// such a path goes on to the endpoints, as any that names no file does. Call after <c>UseListenerGate</c>.
    /// </summary>
    public static IApplicationBuilder UseAppFiles(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var contentTypes = new FileExtensionContentTypeProvider();
        contentTypes.Mappings[".webmanifest"] = "application/manifest+json";
        // The web apps' text files are UTF-8 (Vite's output): saying so leaves the browser nothing to guess.
        foreach (var (extension, type) in new[] { (".html", "text/html"), (".js", "text/javascript"), (".css", "text/css"), (".json", "application/json"), (".svg", "image/svg+xml") })
        {
            contentTypes.Mappings[extension] = type + "; charset=utf-8";
        }

        return app.UseWhen(static context => !AnotherSpelling().IsMatch(context.Request.Path.Value ?? string.Empty), files =>
        {
            files.UseDefaultFiles();
            files.UseStaticFiles(new StaticFileOptions
            {
                ContentTypeProvider = contentTypes,
                OnPrepareResponse = static context =>
                {
                    // Vite emits content-hashed assets: cache them for a year; always revalidate HTML.
                    var headers = context.Context.Response.Headers;
                    var path = context.Context.Request.Path;
                    headers.CacheControl = path.StartsWithSegments("/assets") || path.StartsWithSegments("/portal/assets") || path.StartsWithSegments("/executive/assets")
                        ? "public, max-age=31536000, immutable"
                        : "no-cache";
                },
            });
        });
    }

    [GeneratedRegex(@"[\\~]|\.(/|$)")]
    private static partial Regex AnotherSpelling();
}
