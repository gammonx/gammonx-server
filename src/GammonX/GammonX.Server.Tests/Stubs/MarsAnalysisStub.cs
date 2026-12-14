using GammonX.Models.Contracts;

using Newtonsoft.Json;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;

namespace GammonX.Server.Tests.Stubs;

/// <summary>
/// Answers the Mars analysis routes in process: the version route always, analysis routes with the next scripted
/// response, optionally held back until <see cref="Release"/> is called.
/// </summary>
internal sealed class MarsAnalysisStub : HttpMessageHandler
{
    private readonly Queue<Func<HttpResponseMessage>> _analyses = new();
    private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private AnalyzeMatchRequestContract? _lastMatchRequest;
    private int _analysisCount;

    public MarsAnalysisStub(bool holdAnalyses = false)
    {
        if (!holdAnalyses)
        {
            _gate.SetResult();
        }
    }

    public string Version { get; set; } = "Backgammon:net/1ply/t1";

    public int AnalysisCount => Volatile.Read(ref _analysisCount);

    public AnalyzeMatchRequestContract? LastMatchRequest => Volatile.Read(ref _lastMatchRequest);

    public void EnqueueMatchAnalysis(MatchAnalysisPayload analysis)
    {
        lock (_analyses)
        {
            _analyses.Enqueue(() => Json(HttpStatusCode.OK, new ResponseContract<MatchAnalysisPayload>("OK", analysis)));
        }
    }

    public void EnqueueGameAnalysis(GameAnalysisPayload analysis)
    {
        lock (_analyses)
        {
            _analyses.Enqueue(() => Json(HttpStatusCode.OK, new ResponseContract<GameAnalysisPayload>("OK", analysis)));
        }
    }

    public void EnqueueError(HttpStatusCode status, int? retryAfterSeconds = null)
    {
        Func<HttpResponseMessage> response = () =>
        {
            var error = new ResponseContract<RequestErrorPayload>("ERROR", new RequestErrorPayload("ANY", "scripted failure"));
            var message = Json(status, error);
            if (retryAfterSeconds.HasValue)
            {
                message.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfterSeconds.Value));
            }

            return message;
        };
        lock (_analyses)
        {
            _analyses.Enqueue(response);
        }
    }

    public void Release()
    {
        _gate.TrySetResult();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith("api/analysis/version", StringComparison.Ordinal))
        {
            return Json(HttpStatusCode.OK, new ResponseContract<AnalysisVersionPayload>("OK", new AnalysisVersionPayload { Version = Version }));
        }

        if (path.EndsWith("api/analysis/match", StringComparison.Ordinal))
        {
            var matchRequest = await request.Content!.ReadFromJsonAsync<AnalyzeMatchRequestContract>(cancellationToken);
            Volatile.Write(ref _lastMatchRequest, matchRequest);
        }
        else if (!path.EndsWith("api/analysis/game", StringComparison.Ordinal))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        Interlocked.Increment(ref _analysisCount);
        await _gate.Task.WaitAsync(cancellationToken);
        lock (_analyses)
        {
            return _analyses.Dequeue()();
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body)
    {
        var json = JsonConvert.SerializeObject(body);
        return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
