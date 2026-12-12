using GammonX.Diagnostics.Engine;
using GammonX.Engine.Models;

using GammonX.Mars.NN.Models;
using GammonX.Mars.NN.Nets;

using Microsoft.Extensions.Hosting;

using System.Threading.Channels;

namespace GammonX.Mars.NN.Services
{
    /// <summary>
    /// Neural eval service that batches concurrent Predict calls into a single forward pass.
    /// Single predictions and bounded explicit groups share a FIFO <see cref="Channel{T}"/>.
    /// A single worker combines whole queue items up to the configured row limit and runs them on an <see cref="INetInferenceBackend"/>.
    /// Implements <see cref="IHostedService"/> so ASP.NET Core manages the worker lifetime.
    /// </summary>
    public sealed class BatchedNeuralEvalService : INeuralEvalService, IHostedService, IDisposable
    {
        private readonly record struct InferenceRequest(
            float[][] Vectors,
            TaskCompletionSource<float[][]> Result,
            long Queued,
            CancellationToken CancellationToken)
        {
            public int Count => Vectors.Length;

            public void Fail(Exception error)
            {
                Result.TrySetException(error);
            }

            public void Cancel(CancellationToken token)
            {
                Result.TrySetCanceled(token);
            }
        }

        private readonly INetInferenceBackend _backend;
        private readonly IFeatureVectorExtractor _extractor;
        private readonly Channel<InferenceRequest> _channel;
        // the single worker owns both buffers; a batch completes before the next one is staged.
        private readonly float[] _inputBuffer;
        private readonly float[] _outputBuffer;
        private Task? _workerTask;
        private CancellationTokenSource _cts = new();
        private int _state;
        private int _disposed;

        /// <summary>
        /// The default maximum number of rows per forward pass.
        /// </summary>
        /// <remarks>
        /// Larger forward passes cost less per row on a fast core, but delay concurrent small requests under a CPU quota;
        /// see docs/performance-eval-batching.md.
        /// </remarks>
        public const int DefaultMaxBatchSize = 32;

        /// <summary>
        /// Initializes a batching service for the specified backend.
        /// </summary>
        /// <param name="backend">The loaded network. The service takes ownership of it and disposes it.</param>
        /// <param name="extractor">The feature vector extractor for the backend's game modus.</param>
        /// <param name="maxBatchSize">The positive maximum number of rows per forward pass.</param>
        /// <exception cref="ArgumentException">The backend and the extractor use a different feature count.</exception>
        public BatchedNeuralEvalService(INetInferenceBackend backend, IFeatureVectorExtractor extractor, int maxBatchSize)
        {
            ArgumentNullException.ThrowIfNull(backend);
            ArgumentNullException.ThrowIfNull(extractor);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBatchSize);

            var matchingFeatureCount = backend.FeatureCount == extractor.FeatureCount;
            if (!matchingFeatureCount)
            {
                throw new ArgumentException(
                    $"The backend expects {backend.FeatureCount} features, but the extractor produces {extractor.FeatureCount}.",
                    nameof(extractor));
            }

            _backend = backend;
            _extractor = extractor;
            MaxBatchSize = maxBatchSize;
            _inputBuffer = new float[maxBatchSize * backend.FeatureCount];
            _outputBuffer = new float[maxBatchSize * backend.Metadata.OutputCount];
            _channel = Channel.CreateBounded<InferenceRequest>(
                new BoundedChannelOptions(maxBatchSize * 4)
                {
                    FullMode = BoundedChannelFullMode.Wait,
                    SingleReader = true,
                    SingleWriter = false,
                    AllowSynchronousContinuations = false
                });
        }

        #region INeuralEvalService Impl

        // <inheritdoc />
        public async Task<float[]> PredictAsync(NormalizedEvalResultModel model, IBoardModel board, bool isWhite, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            EnsureRunning();

            var vec = ExtractFeatures(model, board, isWhite);
            var results = await PredictBatchAsync([vec], cancellationToken).ConfigureAwait(false);
            return results[0];
        }

        #endregion INeuralEvalService Impl

        #region Batch Inference

        // <inheritdoc />
        public int MaxBatchSize { get; }

        /// <summary>
        /// Gets the metadata of the served net, for example its name for analysis versions.
        /// </summary>
        public NetModelMetadata Metadata => _backend.Metadata;

        // <inheritdoc />
        public async Task<float[][]> PredictBatchAsync(float[][] features, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ArgumentNullException.ThrowIfNull(features);
            if (features.Length == 0 || features.Length > MaxBatchSize)
            {
                throw new ArgumentException($"A batch must contain between 1 and {MaxBatchSize} rows.", nameof(features));
            }

            foreach (var row in features)
            {
                ArgumentNullException.ThrowIfNull(row);
                if (row.Length != _extractor.FeatureCount)
                {
                    throw new ArgumentException($"Each row must have {_extractor.FeatureCount} features.", nameof(features));
                }
            }

            EnsureRunning();
            var tcs = new TaskCompletionSource<float[][]>(TaskCreationOptions.RunContinuationsAsynchronously);

            EvaluationMetrics.RecordQueuedRows(features.Length);

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var request = new InferenceRequest(features, tcs, EvaluationMetrics.GetQueueTimestamp(), cancellationToken);
                // Allocate linked cancellation registrations only when queue admission must wait.
                if (!_channel.Writer.TryWrite(request))
                {
                    using var admissionCancellation = cancellationToken.CanBeCanceled
                        ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token)
                        : null;
                    await _channel.Writer.WriteAsync(request, admissionCancellation?.Token ?? _cts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                EvaluationMetrics.RecordQueuedRows(-features.Length);
                throw;
            }

            EvaluationMetrics.RecordInferenceRequest();

            // Completion acknowledges that the worker no longer reads the borrowed feature rows.
            // Cancelling only this await would let callers reuse buffers while they are still queued.
            return await tcs.Task.ConfigureAwait(false);
        }

        // <inheritdoc />
        public float[] ExtractFeatures(NormalizedEvalResultModel model, IBoardModel board, bool isWhite, float[]? destination)
        {
            if (destination == null)
            {
                return ExtractFeatures(model, board, isWhite);
            }

            using (EvaluationMetrics.Measure(EvaluationMetrics.FeatureVector))
            {
                _extractor.Extract(model, board, isWhite, destination);
            }

            return destination;
        }

        // <inheritdoc />
        public float[] ExtractFeatures(NormalizedEvalResultModel model, IBoardModel board, bool isWhite)
        {
            using (EvaluationMetrics.Measure(EvaluationMetrics.FeatureVector))
            {
                var features = _extractor.Extract(model, board, isWhite);
                if (features.Length != _extractor.FeatureCount)
                {
                    throw new InvalidDataException($"The feature extractor must return {_extractor.FeatureCount} values.");
                }
                return features;
            }
        }

        #endregion Batch Inference

        // <inheritdoc />
        public Task StartAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.CompareExchange(ref _state, 1, 0) != 0)
            {
                throw new InvalidOperationException("The inference worker can only be started once.");
            }

            _cts.Dispose();
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            // we always want to enter the worker so its finally block drains requests on cancellation.
            // ReSharper disable once MethodSupportsCancellation
            _workerTask = Task.Run(() => RunWorkerAsync(_cts.Token));

            return Task.CompletedTask;
        }

        // <inheritdoc />
        public async Task StopAsync(CancellationToken cancellationToken)
        {
            Interlocked.Exchange(ref _state, 2);
            _channel.Writer.TryComplete();
            try
            {
                await _cts.CancelAsync();
                if (_workerTask != null)
                {
                    await _workerTask.ConfigureAwait(false);
                }
            }
            catch (ObjectDisposedException)
            {
                // pass
            }
            catch (ChannelClosedException)
            {
                // pass
            }
            catch (OperationCanceledException)
            {
                // cancellation is expected when the worker is stopped
            }
            catch (AggregateException ex) when (ex.InnerExceptions.All(e => e is OperationCanceledException))
            {
                // cancellation is expected when the worker is stopped
            }
        }

        /// <summary>
        /// Releases the cancellation source and the owned backend.
        /// </summary>
        /// <remarks>
        /// Call <see cref="StopAsync"/> first so that no forward pass runs while the backend is disposed.
        /// </remarks>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _cts.Dispose();
            _backend.Dispose();
        }

        private async Task RunWorkerAsync(CancellationToken ct)
        {
            var batch = new List<InferenceRequest>(MaxBatchSize);

            try
            {
                while (true)
                {
                    var waiting = _channel.Reader.WaitToReadAsync(ct);

                    var waitStarted = waiting.IsCompletedSuccessfully ? 0 : EvaluationMetrics.GetWorkerWaitTimestamp();
                    var available = await waiting.ConfigureAwait(false);

                    EvaluationMetrics.RecordWorkerWait(waitStarted);

                    if (!available)
                        break;

                    ct.ThrowIfCancellationRequested();

                    batch.Clear();
                    var rowCount = 0;

                    while (_channel.Reader.TryPeek(out var next))
                    {
                        if (!next.CancellationToken.IsCancellationRequested && rowCount + next.Count > MaxBatchSize)
                            break;
                        if (!_channel.Reader.TryRead(out var request))
                            break;
                        EvaluationMetrics.RecordQueuedRows(-request.Count);
                        if (request.CancellationToken.IsCancellationRequested)
                        {
                            request.Cancel(request.CancellationToken);
                            continue;
                        }
                        batch.Add(request);
                        rowCount += request.Count;
                    }

                    // Cancellation may have arrived while the group was assembled.
                    for (var index = batch.Count - 1; index >= 0; index--)
                    {
                        var request = batch[index];
                        if (request.CancellationToken.IsCancellationRequested)
                        {
                            rowCount -= request.Count;
                            batch.RemoveAt(index);
                            request.Cancel(request.CancellationToken);
                        }
                    }

                    if (batch.Count == 0)
                        continue;

                    try
                    {
                        RunBatch(batch, rowCount);
                    }
                    catch (Exception ex)
                    {
                        foreach (var request in batch)
                        {
                            if (request.CancellationToken.IsCancellationRequested)
                                request.Cancel(request.CancellationToken);
                            else
                                request.Fail(ex);
                        }
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref _state, 2);
                _channel.Writer.TryComplete();

                while (_channel.Reader.TryRead(out var request))
                {
                    EvaluationMetrics.RecordQueuedRows(-request.Count);
                    request.Cancel(ct);
                }
            }
        }

        private void RunBatch(List<InferenceRequest> batch, int rowCount)
        {
            var batchStarted = EvaluationMetrics.GetQueueTimestamp();

            if (batchStarted != 0)
            {
                foreach (var request in batch)
                {
                    for (var row = 0; row < request.Count; row++)
                    {
                        EvaluationMetrics.RecordQueueWait(request.Queued, batchStarted);
                    }
                }
            }

            EvaluationMetrics.RecordBatchSize(rowCount);
            var preparation = EvaluationMetrics.Measure(EvaluationMetrics.BatchPreparation);

            var input = _inputBuffer.AsSpan(0, rowCount * _backend.FeatureCount);
            CopyFeatures(batch, input);

            preparation.Dispose();
            var forward = EvaluationMetrics.Measure(EvaluationMetrics.Forward);

            var outputWidth = _backend.Metadata.OutputCount;
            var output = _outputBuffer.AsSpan(0, rowCount * outputWidth);
            _backend.Run(input, rowCount, output);

            // Publish worker timings before completing requests so awaiting callers see all stage measurements.
            forward.Dispose();

            // we fan results back out, row i is independent of all other rows
            var offset = 0;
            foreach (var request in batch)
            {
                if (request.CancellationToken.IsCancellationRequested)
                {
                    offset += request.Count;
                    request.Cancel(request.CancellationToken);
                    continue;
                }

                var results = new float[request.Count][];
                for (var row = 0; row < results.Length; row++)
                {
                    results[row] = GameOutcomeModel.ToCanonical(_outputBuffer.AsSpan(offset++ * outputWidth, outputWidth));
                }

                request.Result.TrySetResult(results);
            }
        }

        private static void CopyFeatures(List<InferenceRequest> batch, Span<float> destination)
        {
            var offset = 0;

            // we copy features from the batch into the destination span
            foreach (var request in batch)
            {
                foreach (var row in request.Vectors)
                {
                    row.AsSpan().CopyTo(destination.Slice(offset, row.Length));
                    offset += row.Length;
                }
            }
        }

        private void EnsureRunning()
        {
            if (Volatile.Read(ref _state) != 1)
            {
                throw new InvalidOperationException("The inference worker must be started and not stopped.");
            }
        }
    }
}
