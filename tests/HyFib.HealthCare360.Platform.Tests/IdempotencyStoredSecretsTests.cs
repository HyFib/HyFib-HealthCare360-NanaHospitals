using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// What the idempotency store keeps, kept to what it needs (review of 2 December 2026): a request is kept as a keyed hash,
/// never a plain hash a password in it could be guessed back from (ID-1); the answer to a request that gives the password
/// again, a new backup recovery key, is not kept (ID-1); an anonymous incident report is kept under no one's id, so the
/// store does not name its reporter (SQH-14); and a refusal for too many requests leaves nothing behind, so the retry it
/// asks for runs (ID-10).
/// </summary>
public sealed class IdempotencyStoredSecretsTests : IDisposable
{
    private const string Key = "attempt-1";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-tests", Guid.NewGuid().ToString("N"));
    private readonly ServiceProvider _services = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider();
    private readonly MemoryStore _store = new();
    private readonly Guid _user = Guid.NewGuid();
    private readonly FieldProtector _protector;
    private int _runs;

    public IdempotencyStoredSecretsTests()
    {
        var directories = new DataDirectories(new PlatformOptions { DataDirectory = _root });
        directories.EnsureCreated();
        _protector = new FieldProtector(directories, new EphemeralDataProtectionProvider());
    }

    public void Dispose()
    {
        _services.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task A_request_is_kept_as_a_keyed_hash_that_its_password_cannot_be_guessed_back_from_and_its_retry_still_matches()
    {
        const string password = """{"password":"Correct-Horse-7"}""";
        var endEveryone = Endpoint(typeof(object));

        await SendAsync(AnswerAsync, password, endEveryone);
        var stored = _store.Single().RequestHash;
        stored.ShouldStartWith(IdempotencyMiddleware.KeyedHashPrefix);
        stored.ShouldNotBe(PlainHash("/api/v1/admin/sessions/end-all", password), "a plain SHA-256 of the request is guessed back offline");
        stored.ShouldNotContain("Correct-Horse-7");

        var retry = await SendAsync(AnswerAsync, password, endEveryone);
        retry.Response.Headers["Idempotent-Replayed"].ToString().ShouldBe("true");
        _runs.ShouldBe(1);

        var another = await SendAsync(AnswerAsync, """{"password":"Correct-Horse-8"}""", endEveryone);
        another.Response.StatusCode.ShouldBe(StatusCodes.Status422UnprocessableEntity, "another request with the same key is still told apart");
    }

    [Fact]
    public async Task A_record_kept_before_the_hash_was_keyed_still_answers_its_retry()
    {
        // Made before the upgrade: the server stopped while the client waited, and the client sends the same request again.
        const string body = """{"billId":"b1","amount":500}""";
        _store.Insert(new IdempotencyRecord
        {
            Scope = _user.ToString("N"),
            Key = Key,
            RequestHash = PlainHash("/api/v1/admin/sessions/end-all", body),
            Method = HttpMethods.Post,
            Path = "/api/v1/admin/sessions/end-all",
            State = IdempotencyState.Completed,
            StatusCode = StatusCodes.Status204NoContent,
            CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(23),
        });

        var retry = await SendAsync(AnswerAsync, body, Endpoint(typeof(object)));

        retry.Response.StatusCode.ShouldBe(StatusCodes.Status204NoContent, "answered as the retry it is, not refused as another request");
        retry.Response.Headers["Idempotent-Replayed"].ToString().ShouldBe("true");
        _runs.ShouldBe(0);
    }

    [Fact]
    public async Task The_answer_to_a_request_that_gives_the_password_again_is_not_kept_and_its_retry_does_not_run_it_again()
    {
        var recoveryKey = Endpoint(typeof(ReauthenticateRequest));

        var first = await SendAsync(AnswerAsync, """{"password":"Correct-Horse-7"}""", recoveryKey);
        var retry = await SendAsync(AnswerAsync, """{"password":"Correct-Horse-7"}""", recoveryKey);

        first.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
        _store.Single().ResponseBody.ShouldBeNull("a new recovery key is shown once, and kept nowhere else");
        retry.Response.StatusCode.ShouldBe(StatusCodes.Status409Conflict);
        ProblemOf(retry).GetProperty("code").GetString().ShouldBe(IdempotencyMiddleware.AnswerNotKeptCode);
        _runs.ShouldBe(1, "a retry never makes a second key");
    }

    [Fact]
    public async Task An_anonymous_report_is_kept_under_no_ones_id_and_its_retry_still_gets_its_number()
    {
        var incidents = Endpoint(typeof(Report));
        const string anonymous = """{"description":"A fall in ward 3","isAnonymous":true}""";

        var first = await SendAsync(AnswerAsync, anonymous, incidents);
        var record = _store.Single();
        record.Scope.ShouldBe(IdempotencyMiddleware.AnonymousScope, "the report's address beside the reporter's id would name the reporter");
        record.Location.ShouldBe(first.Response.Headers.Location.ToString());

        var retry = await SendAsync(AnswerAsync, anonymous, incidents);
        retry.Response.Headers["Idempotent-Replayed"].ToString().ShouldBe("true");
        BodyOf(retry).ShouldBe(BodyOf(first), "the reporter can still quote the number to the quality team");
        _runs.ShouldBe(1);

        // A named report is the reporter's own, as every other request is.
        await SendAsync(AnswerAsync, """{"description":"A fall in ward 4","isAnonymous":false}""", incidents, key: "attempt-2");
        _store.All().ShouldContain(r => r.Key == "attempt-2" && r.Scope == _user.ToString("N"));
    }

    [Fact]
    public async Task A_refusal_for_too_many_requests_is_not_kept_so_the_retry_it_asks_for_runs()
    {
        var limited = true;
        Task LimitedAsync(HttpContext context)
        {
            Interlocked.Increment(ref _runs);
            context.Response.StatusCode = limited ? StatusCodes.Status429TooManyRequests : StatusCodes.Status200OK;
            context.Response.Headers.RetryAfter = "30";
            return Task.CompletedTask;
        }

        var refused = await SendAsync(LimitedAsync, """{"password":"x"}""", Endpoint(typeof(object)));
        refused.Response.StatusCode.ShouldBe(StatusCodes.Status429TooManyRequests);
        _store.All().ShouldBeEmpty("nothing ran: a refusal kept for a day would answer every retry the same");

        limited = false;
        var retry = await SendAsync(LimitedAsync, """{"password":"x"}""", Endpoint(typeof(object)));
        retry.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
        _runs.ShouldBe(2);
    }

    private static Endpoint Endpoint(Type requestType) =>
        new(null, new EndpointMetadataCollection(new Accepts(requestType)), "HTTP: POST " + requestType.Name);

    /// <summary>The endpoint: makes something new each time it runs, and answers with it.</summary>
    private async Task AnswerAsync(HttpContext context)
    {
        var number = Interlocked.Increment(ref _runs);
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.Headers.Location = $"/api/v1/quality/incidents/i{number}";
        await context.Response.WriteAsJsonAsync(new { number = $"IR-{number}" });
    }

    private async Task<HttpContext> SendAsync(RequestDelegate handler, string body, Endpoint endpoint, string path = "/api/v1/admin/sessions/end-all", string key = Key)
    {
        var http = new DefaultHttpContext
        {
            RequestServices = _services,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(HcClaims.UserId, _user.ToString())], "test")),
        };
        http.Request.Method = HttpMethods.Post;
        http.Request.Path = path;
        http.Request.ContentType = "application/json";
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        http.Request.Headers[IdempotencyMiddleware.HeaderName] = key;
        http.Response.Body = new MemoryStream();
        http.SetEndpoint(endpoint);

        var middleware = new IdempotencyMiddleware(handler, NullLogger<IdempotencyMiddleware>.Instance);
        await middleware.HandleAsync(http, key, _store, new HttpCurrentUser(new HttpContextAccessor { HttpContext = http }), _protector, TimeProvider.System);
        return http;
    }

    /// <summary>The hash the store kept before: SHA-256 of the method, path and body, in hex.</summary>
    private static string PlainHash(string path, string body) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"POST {path}\n{body}")));

    private static string BodyOf(HttpContext http) => Encoding.UTF8.GetString(((MemoryStream)http.Response.Body).ToArray());

    private static JsonElement ProblemOf(HttpContext http)
    {
        using var document = JsonDocument.Parse(BodyOf(http));
        return document.RootElement.Clone();
    }

    /// <summary>A report its sender may make anonymously, as an incident report is.</summary>
    private sealed record Report(string Description, bool IsAnonymous);

    /// <summary>The endpoint's JSON body, as minimal APIs describe it.</summary>
    private sealed class Accepts(Type requestType) : IAcceptsMetadata
    {
        public IReadOnlyList<string> ContentTypes { get; } = ["application/json"];

        public Type? RequestType { get; } = requestType;

        public bool IsOptional => false;
    }

    /// <summary>The records in memory, each method one atomic step as each of the database's statements is.</summary>
    private sealed class MemoryStore : IIdempotencyStore
    {
        private readonly Lock _gate = new();
        private readonly List<IdempotencyRecord> _records = [];

        public IdempotencyRecord Single()
        {
            lock (_gate)
            {
                return Copy(_records.Single());
            }
        }

        public List<IdempotencyRecord> All()
        {
            lock (_gate)
            {
                return [.. _records.Select(Copy)];
            }
        }

        public void Insert(IdempotencyRecord record)
        {
            lock (_gate)
            {
                _records.Add(Copy(record));
            }
        }

        public Task<IdempotencyRecord?> FindAsync(string scope, string key, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                return Task.FromResult(_records.Where(r => r.Scope == scope && r.Key == key).Select(Copy).FirstOrDefault());
            }
        }

        public Task<bool> TryAddAsync(IdempotencyRecord record, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (_records.Any(r => r.Scope == record.Scope && r.Key == record.Key))
                {
                    return Task.FromResult(false);
                }

                _records.Add(Copy(record));
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryAbandonAsync(Guid id, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                var record = _records.SingleOrDefault(r => r.Id == id && r.State == IdempotencyState.InProgress);
                if (record is null)
                {
                    return Task.FromResult(false);
                }

                record.State = IdempotencyState.Abandoned;
                return Task.FromResult(true);
            }
        }

        public Task SaveOutcomeAsync(IdempotencyRecord record, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (_records.SingleOrDefault(r => r.Id == record.Id) is { } kept)
                {
                    kept.State = record.State;
                    kept.StatusCode = record.StatusCode;
                    kept.ContentType = record.ContentType;
                    kept.Location = record.Location;
                    kept.ResponseBody = record.ResponseBody;
                }
            }

            return Task.CompletedTask;
        }

        public Task RemoveAsync(Guid id, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _records.RemoveAll(r => r.Id == id);
            }

            return Task.CompletedTask;
        }

        private static IdempotencyRecord Copy(IdempotencyRecord r) => new()
        {
            Id = r.Id,
            Scope = r.Scope,
            Key = r.Key,
            RequestHash = r.RequestHash,
            Method = r.Method,
            Path = r.Path,
            State = r.State,
            StatusCode = r.StatusCode,
            ContentType = r.ContentType,
            Location = r.Location,
            ResponseBody = r.ResponseBody?.ToArray(),
            CreatedAt = r.CreatedAt,
            ExpiresAt = r.ExpiresAt,
        };
    }
}
