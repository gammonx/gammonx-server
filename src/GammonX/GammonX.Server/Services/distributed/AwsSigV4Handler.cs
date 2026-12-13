using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

using Amazon.Runtime;

namespace GammonX.Server.Services;

/// <summary>
/// Signs cache and storage API requests with AWS Signature Version 4 so that API Gateway can restrict the
/// <c>lobby</c>, <c>session</c> and <c>analysis</c> cache routes and the match history route to the game service's IAM identity.
/// </summary>
/// <remarks>
/// The <c>X-GammonX-Player</c> header is part of the signature. Lambda trusts that header only
/// because API Gateway has already authenticated the game service that signed it.
/// </remarks>
internal sealed partial class AwsSigV4Handler(AWSCredentials credentials, string region, TimeProvider clock) : DelegatingHandler
{
    /// <summary>
    /// The AWS service name used in the credential scope of API Gateway requests.
    /// </summary>
    internal const string ExecuteApiService = "execute-api";

    private const string Algorithm = "AWS4-HMAC-SHA256";

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Resolve per request because role credentials rotate.
        var identity = await credentials.GetCredentialsAsync();
        var body = request.Content == null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var signedAt = clock.GetUtcNow().UtcDateTime;
        Sign(request, body, identity, region, ExecuteApiService, signedAt);

        return await base.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Adds the <c>X-Amz-Date</c>, optional <c>X-Amz-Security-Token</c>, and <c>Authorization</c>
    /// headers for the given request.
    /// </summary>
    /// <param name="request">The request to sign. Its headers are updated in place.</param>
    /// <param name="body">The exact request body bytes that will be sent.</param>
    /// <param name="identity">The credentials used to derive the signing key.</param>
    /// <param name="region">The AWS region of the signed endpoint.</param>
    /// <param name="service">The AWS service name of the signed endpoint.</param>
    /// <param name="signedAt">The UTC signing time.</param>
    internal static void Sign(HttpRequestMessage request, byte[] body, ImmutableCredentials identity, string region, string service, DateTime signedAt)
    {
        var amzDate = signedAt.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var date = amzDate[..8];

        request.Headers.Remove("X-Amz-Date");
        request.Headers.TryAddWithoutValidation("X-Amz-Date", amzDate);
        request.Headers.Remove("X-Amz-Security-Token");
        if (identity.UseToken)
        {
            request.Headers.TryAddWithoutValidation("X-Amz-Security-Token", identity.Token);
        }

        var headers = CanonicalHeaders(request);
        var signedHeaders = string.Join(';', headers.Keys);
        var payloadHash = Hex(SHA256.HashData(body));
        var canonicalRequest = CanonicalRequest(request, headers, signedHeaders, payloadHash);

        var scope = $"{date}/{region}/{service}/aws4_request";
        var canonicalRequestHash = Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)));
        var stringToSign = $"{Algorithm}\n{amzDate}\n{scope}\n{canonicalRequestHash}";
        var signingKey = SigningKey(identity.SecretKey, date, region, service);
        var signature = Hex(HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(stringToSign)));

        var parameter = $"Credential={identity.AccessKey}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}";
        request.Headers.Authorization = new AuthenticationHeaderValue(Algorithm, parameter);
    }

    /// <summary>
    /// Builds the SigV4 canonical request for the given request.
    /// </summary>
    /// <param name="request">The request whose method and URI are canonicalized.</param>
    /// <param name="headers">The lower-case, ordinal-sorted headers to sign.</param>
    /// <param name="signedHeaders">The semicolon-separated names of <paramref name="headers"/>.</param>
    /// <param name="payloadHash">The lower-case hex SHA-256 hash of the request body.</param>
    /// <returns>The canonical request string.</returns>
    internal static string CanonicalRequest(HttpRequestMessage request, SortedDictionary<string, string> headers, string signedHeaders, string payloadHash)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("A request URI is required for signing.");
        var builder = new StringBuilder();

        builder.Append(request.Method.Method).Append('\n');
        builder.Append(CanonicalPath(uri)).Append('\n');
        builder.Append(CanonicalQuery(uri)).Append('\n');
        foreach (var (name, value) in headers)
        {
            builder.Append(name).Append(':').Append(value).Append('\n');
        }
        builder.Append('\n');
        builder.Append(signedHeaders).Append('\n');
        builder.Append(payloadHash);

        return builder.ToString();
    }

    /// <summary>
    /// Selects the headers covered by the signature: host, content type, and every <c>x-amz-*</c>
    /// and <c>x-gammonx-*</c> header.
    /// </summary>
    /// <param name="request">The request whose headers are selected.</param>
    /// <returns>The lower-case header names mapped to their normalized values, sorted ordinally.</returns>
    internal static SortedDictionary<string, string> CanonicalHeaders(HttpRequestMessage request)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("A request URI is required for signing.");
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = request.Headers.Host ?? uri.Authority
        };

        if (request.Content?.Headers.ContentType is { } contentType)
        {
            headers["content-type"] = NormalizeValue(contentType.ToString());
        }

        foreach (var (name, values) in request.Headers.NonValidated)
        {
            var signed = name.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("x-gammonx-", StringComparison.OrdinalIgnoreCase);
            if (signed)
            {
                headers[name.ToLowerInvariant()] = string.Join(',', values.Select(NormalizeValue));
            }
        }

        return headers;
    }

    private static string CanonicalPath(Uri uri)
    {
        if (string.IsNullOrEmpty(uri.AbsolutePath) || uri.AbsolutePath == "/")
        {
            return "/";
        }

        // Non-S3 services expect each already-escaped segment to be escaped a second time.
        var segments = uri.AbsolutePath.Split('/').Select(Uri.EscapeDataString);
        return string.Join('/', segments);
    }

    private static string CanonicalQuery(Uri uri)
    {
        var query = uri.Query.TrimStart('?');
        if (query.Length == 0)
        {
            return string.Empty;
        }

        var parameters = query.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair =>
            {
                var separator = pair.IndexOf('=');
                var name = separator < 0 ? pair : pair[..separator];
                var value = separator < 0 ? string.Empty : pair[(separator + 1)..];
                return (Name: Uri.EscapeDataString(Uri.UnescapeDataString(name)), Value: Uri.EscapeDataString(Uri.UnescapeDataString(value)));
            })
            .OrderBy(parameter => parameter.Name, StringComparer.Ordinal)
            .ThenBy(parameter => parameter.Value, StringComparer.Ordinal)
            .Select(parameter => $"{parameter.Name}={parameter.Value}");

        return string.Join('&', parameters);
    }

    private static byte[] SigningKey(string secretKey, string date, string region, string service)
    {
        var dateKey = HMACSHA256.HashData(Encoding.UTF8.GetBytes("AWS4" + secretKey), Encoding.UTF8.GetBytes(date));
        var regionKey = HMACSHA256.HashData(dateKey, Encoding.UTF8.GetBytes(region));
        var serviceKey = HMACSHA256.HashData(regionKey, Encoding.UTF8.GetBytes(service));
        return HMACSHA256.HashData(serviceKey, Encoding.UTF8.GetBytes("aws4_request"));
    }

    private static string NormalizeValue(string value)
    {
        return RepeatedSpaces().Replace(value.Trim(), " ");
    }

    private static string Hex(byte[] bytes)
    {
        return Convert.ToHexStringLower(bytes);
    }

    [GeneratedRegex(" {2,}")]
    private static partial Regex RepeatedSpaces();
}
