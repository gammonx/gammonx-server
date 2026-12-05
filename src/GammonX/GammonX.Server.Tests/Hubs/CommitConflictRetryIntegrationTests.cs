using System.Collections.Concurrent;

using GammonX.Engine.Services;

using GammonX.Server.Contracts;
using GammonX.Server.Models;
using GammonX.Server.Services;
using GammonX.Server.Tests.Stubs;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

using Newtonsoft.Json.Linq;

namespace GammonX.Server.Tests.Hubs
{
    [Collection(MatchServerCollection.Name)]
    public class CommitConflictRetryIntegrationTests
    {
        [Theory]
        [InlineData(1, true, true)]
        [InlineData(3, true, false)]
        [InlineData(1, false, false)]
        public async Task ResignGameRetriesOnlyConflictsBeforeTheFirstCommit(int conflicts, bool beforeFirstCommit, bool succeeds)
        {
            // Arrange
            var token = TestContext.Current.CancellationToken;
            var repository = new ConflictInjectingRepositoryHolder();
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    var dice = services.Single(descriptor => descriptor.ServiceType == typeof(IDiceServiceFactory));
                    services.Remove(dice);
                    services.AddSingleton<IDiceServiceFactory>(new StartDiceServiceFactoryStub());

                    var matches = services.Single(descriptor => descriptor.ServiceType == typeof(IMatchSessionRepository));
                    services.Remove(matches);
                    services.AddSingleton<IMatchSessionRepository>(provider =>
                    {
                        // Wraps the repository of the configured cache type, so the injected conflicts replace real commits.
                        var inner = CreateRepository(provider, matches);
                        repository.Instance = new ConflictInjectingRepository(inner);
                        return repository.Instance;
                    });
                });
            });
            var test = await TestHelper.SetupIntegrationTest(factory);
            var matchId = test.MatchId!.Value.ToString();
            var resignErrors = new ConcurrentQueue<JObject>();
            var resignFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // Only resign errors matter here; publishing the result may fail separately in this test host.
            using var errorSubscription = test.Player2Connection.On<object>(ServerEventTypes.ErrorEvent, response =>
            {
                var error = JObject.Parse(response.ToString()!);
                if (error["payload"]?["code"]?.ToString() == "RESIGN_GAME_ERROR")
                {
                    resignErrors.Enqueue(error);
                    resignFailed.TrySetResult();
                }
            });
            using var gameEnded = test.Player2Connection.On<object>(ServerEventTypes.GameEndedEvent, _ => ended.TrySetResult());
            using var matchEnded = test.Player2Connection.On<object>(ServerEventTypes.MatchEndedEvent, _ => ended.TrySetResult());
            await test.Player1Connection.StartAsync(token);
            await test.Player2Connection.StartAsync(token);
            await test.Player1Connection.InvokeAsync(ServerCommands.JoinMatchCommand, matchId, test.Player1.PlayerId.ToString(), token);
            await test.Player2Connection.InvokeAsync(ServerCommands.JoinMatchCommand, matchId, test.Player2.PlayerId.ToString(), token);
            await test.Player1Connection.InvokeAsync(ServerCommands.StartMatchCommand, matchId, token);
            await test.Player2Connection.InvokeAsync(ServerCommands.StartMatchCommand, matchId, token);
            var injector = repository.Instance!;
            injector.Arm(conflicts, beforeFirstCommit);

            // Act
            await test.Player2Connection.InvokeAsync(ServerCommands.ResignGameCommand, matchId, token);
            // Events are delivered independently of the invocation result, so wait for the outcome.
            var outcome = await Task.WhenAny(ended.Task, resignFailed.Task).WaitAsync(TimeSpan.FromSeconds(5), token);

            // Assert
            // Three retryable conflicts use up all attempts; a non-retryable one ends after the first attempt.
            Assert.Equal(0, injector.RemainingConflicts);
            if (succeeds)
            {
                Assert.Same(ended.Task, outcome);
                Assert.True(resignErrors.IsEmpty, string.Join(Environment.NewLine, resignErrors));
                return;
            }

            Assert.Same(resignFailed.Task, outcome);
            var error = Assert.Single(resignErrors);
            Assert.Contains("changed concurrently", error["payload"]?["message"]?.ToString());
            Assert.False(ended.Task.IsCompleted);
            var match = await injector.GetAsync(test.MatchId.Value, token);
            Assert.NotNull(match);
            Assert.Null(match.EndedAt);
        }

        private static IMatchSessionRepository CreateRepository(IServiceProvider provider, ServiceDescriptor descriptor)
        {
            if (descriptor.ImplementationFactory is { } factory)
            {
                return (IMatchSessionRepository)factory(provider);
            }

            if (descriptor.ImplementationInstance is IMatchSessionRepository instance)
            {
                return instance;
            }

            return (IMatchSessionRepository)ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!);
        }

        private sealed class ConflictInjectingRepositoryHolder
        {
            /// <summary>
            /// Gets or sets the repository created by the test host.
            /// </summary>
            public ConflictInjectingRepository? Instance { get; set; }
        }

        /// <summary>
        /// Simulates commits that lose a revision race against another game server: the next armed commits
        /// throw a conflict without changing the stored match.
        /// </summary>
        private sealed class ConflictInjectingRepository(IMatchSessionRepository inner) : IMatchSessionRepository
        {
            private int _remainingConflicts;
            private bool _beforeFirstCommit;

            /// <inheritdoc />
            public int Count => inner.Count;

            /// <summary>
            /// Gets the number of armed conflicts that have not been thrown yet.
            /// </summary>
            public int RemainingConflicts => Volatile.Read(ref _remainingConflicts);

            /// <summary>
            /// Makes the next <paramref name="conflicts"/> commits fail with a conflict.
            /// </summary>
            /// <param name="conflicts">The number of commits to fail.</param>
            /// <param name="beforeFirstCommit">The flag reported by the injected conflicts.</param>
            public void Arm(int conflicts, bool beforeFirstCommit)
            {
                _beforeFirstCommit = beforeFirstCommit;
                Volatile.Write(ref _remainingConflicts, conflicts);
            }

            /// <inheritdoc />
            public ValueTask<IMatchSessionModel?> GetAsync(Guid matchId, CancellationToken cancellationToken = default)
            {
                return inner.GetAsync(matchId, cancellationToken);
            }

            /// <inheritdoc />
            public ValueTask<IMatchSessionModel?> GetPlayersMatchAsync(Guid playerId, CancellationToken cancellationToken = default)
            {
                return inner.GetPlayersMatchAsync(playerId, cancellationToken);
            }

            /// <inheritdoc />
            public async Task<IMatchSessionLease> AcquireStateAsync(Guid matchId, CancellationToken cancellationToken = default)
            {
                var lease = await inner.AcquireStateAsync(matchId, cancellationToken);
                return new ConflictInjectingLease(this, lease);
            }

            private bool TryTakeConflict()
            {
                var remaining = Volatile.Read(ref _remainingConflicts);
                while (remaining > 0)
                {
                    var observed = Interlocked.CompareExchange(ref _remainingConflicts, remaining - 1, remaining);
                    if (observed == remaining)
                    {
                        return true;
                    }

                    remaining = observed;
                }

                return false;
            }

            private sealed class ConflictInjectingLease(ConflictInjectingRepository owner, IMatchSessionLease inner) : IMatchSessionLease
            {
                /// <inheritdoc />
                public async ValueTask CommitAsync()
                {
                    if (owner.TryTakeConflict())
                    {
                        throw new MatchSessionConflictException(owner._beforeFirstCommit);
                    }

                    await inner.CommitAsync();
                }

                /// <inheritdoc />
                public IMatchSessionModel? Get()
                {
                    return inner.Get();
                }

                /// <inheritdoc />
                public ValueTask<IMatchSessionModel> GetOrCreateAsync(QueueKey queueKey)
                {
                    return inner.GetOrCreateAsync(queueKey);
                }

                /// <inheritdoc />
                public ValueTask<bool> TryCommitAsync()
                {
                    return inner.TryCommitAsync();
                }

                /// <inheritdoc />
                public ValueTask<bool> TryRemoveAsync()
                {
                    return inner.TryRemoveAsync();
                }

                /// <inheritdoc />
                public bool HasStarted()
                {
                    return inner.HasStarted();
                }

                /// <inheritdoc />
                public Guid GetCallingPlayerId(string connectionId)
                {
                    return inner.GetCallingPlayerId(connectionId);
                }

                /// <inheritdoc />
                public Guid GetOtherPlayerId(Guid callingPlayerId)
                {
                    return inner.GetOtherPlayerId(callingPlayerId);
                }

                /// <inheritdoc />
                public bool IsBotPlayer(Guid playerId)
                {
                    return inner.IsBotPlayer(playerId);
                }

                /// <inheritdoc />
                public string GetPlayerConnectionId(Guid playerId)
                {
                    return inner.GetPlayerConnectionId(playerId);
                }

                /// <inheritdoc />
                public bool IsWhite(Guid callingPlayerId)
                {
                    return inner.IsWhite(callingPlayerId);
                }

                /// <inheritdoc />
                public EventGameStatePayload? ReadGameState(Guid callingPlayerId)
                {
                    return inner.ReadGameState(callingPlayerId);
                }

                /// <inheritdoc />
                public EventMatchStatePayload? ReadMatchState(Guid callingPlayerId)
                {
                    return inner.ReadMatchState(callingPlayerId);
                }

                /// <inheritdoc />
                public ValueTask DisposeAsync()
                {
                    return inner.DisposeAsync();
                }
            }
        }
    }
}
