using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using Amazon.Runtime;

using GammonX.Models.Contracts;

using GammonX.Server.Services;

namespace GammonX.Server.Tests.Services;

public sealed class AwsSigV4HandlerTests
{
    private static readonly DateTime SignedAt = new(2026, 12, 4, 10, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void SignsTheAwsDocumentationExample()
    {
        // Arrange
        // Example request from the AWS Signature Version 4 documentation (IAM ListUsers).
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://iam.amazonaws.com/?Action=ListUsers&Version=2010-05-08");
        request.Content = new ByteArrayContent([]);
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/x-www-form-urlencoded; charset=utf-8");
        var identity = new ImmutableCredentials("AKIDEXAMPLE", "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY", null);
        var signedAt = new DateTime(2015, 8, 30, 12, 36, 0, DateTimeKind.Utc);

        // Act
        AwsSigV4Handler.Sign(request, [], identity, "us-east-1", "iam", signedAt);

        // Assert
        var headers = AwsSigV4Handler.CanonicalHeaders(request);
        var canonicalRequest = AwsSigV4Handler.CanonicalRequest(request, headers, "content-type;host;x-amz-date",
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
        var expectedCanonicalRequest = string.Join('\n',
            "GET",
            "/",
            "Action=ListUsers&Version=2010-05-08",
            "content-type:application/x-www-form-urlencoded; charset=utf-8",
            "host:iam.amazonaws.com",
            "x-amz-date:20150830T123600Z",
            "",
            "content-type;host;x-amz-date",
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
        Assert.Equal(expectedCanonicalRequest, canonicalRequest);
        Assert.Equal("20150830T123600Z", Assert.Single(request.Headers.GetValues("X-Amz-Date")));
        Assert.Equal(
            "AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/20150830/us-east-1/iam/aws4_request, SignedHeaders=content-type;host;x-amz-date, " +
            "Signature=5d672d79c15b13162d9279b0855cfba6789a8edb4c82c400e06b5924a6f2b5d7",
            request.Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task SignsCacheRequestWithPlayerHeaderAndSessionToken()
    {
        // Arrange
        var token = TestContext.Current.CancellationToken;
        var actor = Guid.NewGuid();
        var command = new DistLobbyCommand(Guid.NewGuid(), Guid.NewGuid());
        HttpRequestMessage? observed = null;
        DistLobbyCommand? received = null;
        var credentials = new SessionAWSCredentials("AKIDSESSION", "secret", "session-token");
        var clock = new FixedClock(SignedAt);
        using var gateway = new Gateway(async (request, ct) =>
        {
            observed = request;
            received = await request.Content!.ReadFromJsonAsync<DistLobbyCommand>(ct);
        });
        using var signer = new AwsSigV4Handler(credentials, "eu-central-1", clock) { InnerHandler = gateway };
        using var client = new HttpClient(signer) { BaseAddress = new Uri("https://abc123.execute-api.eu-central-1.amazonaws.com/prod/") };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"lobby/{LobbyCommands.Cancel}");
        request.Content = JsonContent.Create(command);
        request.Headers.Add("X-GammonX-Player", actor.ToString("D"));

        // Act
        using var response = await client.SendAsync(request, token);

        // Assert
        Assert.NotNull(observed);
        Assert.Equal(command, received);
        Assert.Equal("session-token", Assert.Single(observed.Headers.GetValues("X-Amz-Security-Token")));
        Assert.Equal("20261204T103000Z", Assert.Single(observed.Headers.GetValues("X-Amz-Date")));
        var authorization = observed.Headers.Authorization!;
        Assert.Equal("AWS4-HMAC-SHA256", authorization.Scheme);
        Assert.StartsWith(
            "Credential=AKIDSESSION/20261204/eu-central-1/execute-api/aws4_request, " +
            "SignedHeaders=content-type;host;x-amz-date;x-amz-security-token;x-gammonx-player, Signature=",
            authorization.Parameter);
    }

    [Fact]
    public void SignatureChangesWhenPlayerHeaderChanges()
    {
        // Arrange
        var identity = new ImmutableCredentials("AKIDTEST", "secret", null);
        using var first = CreateCacheRequest(Guid.NewGuid());
        using var second = CreateCacheRequest(Guid.NewGuid());

        // Act
        AwsSigV4Handler.Sign(first, [], identity, "eu-central-1", AwsSigV4Handler.ExecuteApiService, SignedAt);
        AwsSigV4Handler.Sign(second, [], identity, "eu-central-1", AwsSigV4Handler.ExecuteApiService, SignedAt);

        // Assert
        Assert.NotEqual(first.Headers.Authorization!.Parameter, second.Headers.Authorization!.Parameter);
    }

    [Fact]
    public void ResigningReplacesPreviousSigningHeaders()
    {
        // Arrange
        var identity = new ImmutableCredentials("AKIDTEST", "secret", "first-token");
        var rotated = new ImmutableCredentials("AKIDTEST", "secret", null);
        using var request = CreateCacheRequest(Guid.NewGuid());
        AwsSigV4Handler.Sign(request, [], identity, "eu-central-1", AwsSigV4Handler.ExecuteApiService, SignedAt);

        // Act
        AwsSigV4Handler.Sign(request, [], rotated, "eu-central-1", AwsSigV4Handler.ExecuteApiService, SignedAt.AddMinutes(1));

        // Assert
        Assert.False(request.Headers.Contains("X-Amz-Security-Token"));
        Assert.Equal("20261204T103100Z", Assert.Single(request.Headers.GetValues("X-Amz-Date")));
        Assert.DoesNotContain("x-amz-security-token", request.Headers.Authorization!.Parameter);
    }

    private static HttpRequestMessage CreateCacheRequest(Guid actor)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"https://gateway.example/dev/session/{SessionCommands.Commit}");
        request.Headers.Add("X-GammonX-Player", actor.ToString("D"));
        return request;
    }

    private sealed class FixedClock(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return new DateTimeOffset(utcNow);
        }
    }

    private sealed class Gateway(Func<HttpRequestMessage, CancellationToken, Task> observe) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await observe(request, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
