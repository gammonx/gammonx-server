using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Contracts;
using GammonX.Server.Models;
using GammonX.Server.Tests.Utils;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.IdentityModel.Tokens;

using Newtonsoft.Json;

using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Tests.Hubs
{
    internal static class TestHelper
    {
        private const string JwtSecret = "super-secret-key-that-is-at-least-32-characters-long-for-hs256";

        internal static async Task<MatchHubIntegrationTest> SetupIntegrationTest(WebApplicationFactory<Program> factory)
        {
            var client = factory.CreateClient();
            var serverUri = client.BaseAddress!.ToString().TrimEnd('/');
            // Fresh players per setup: the distributed cache keeps reservations of earlier tests and runs.
            var player1Id = Guid.NewGuid();
            var player2Id = Guid.NewGuid();

            var player1 = new JoinRequest(player1Id, MatchVariant.Tavli, MatchModus.Normal, MatchType.CashGame);
            var response1 = await client.PostAsJsonAsync("/game/api/matches/join", player1);
            var resultJson1 = await response1.Content.ReadAsStringAsync();
            var joinResponse1 = JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(resultJson1);
            var joinPayload1 = joinResponse1?.Payload;
            Assert.NotNull(joinPayload1);
            Assert.Equal(TicketStatus.WaitingForOpponent, joinPayload1.Status);

            var player2 = new JoinRequest(player2Id, MatchVariant.Tavli, MatchModus.Normal, MatchType.CashGame);
            var response2 = await client.PostAsJsonAsync("/game/api/matches/join", player2);
            var resultJson2 = await response2.Content.ReadAsStringAsync();
            var joinResponse2 = JsonConvert.DeserializeObject<ResponseContract<RequestTicketPayload>>(resultJson2);
            var joinPayload2 = joinResponse2?.Payload;
            Assert.NotNull(joinPayload2);
            Assert.Equal(TicketStatus.WaitingForOpponent, joinPayload2.Status);

            Assert.NotNull(joinPayload1.QueueId);
            Assert.NotNull(joinPayload2.QueueId);
            RequestTicketPayload? result1 = null;
            RequestTicketPayload? result2 = null;
            do
            {
                result1 = await client.PollAsync(player1.PlayerId, joinPayload1.QueueId.Value, MatchModus.Normal);
            }
            while (result1.Status == TicketStatus.WaitingForOpponent);

            do
            {
                result2 = await client.PollAsync(player2.PlayerId, joinPayload2.QueueId.Value, MatchModus.Normal);
            }
            while (result2.Status == TicketStatus.WaitingForOpponent);

            Assert.NotNull(result1);
            Assert.NotNull(result2);
            Assert.Equal(result1.MatchId, result2.MatchId);
            var matchId = result1.MatchId;
            Assert.True(matchId.HasValue);

            var player1Token = GenerateJwtToken(player1Id, matchId.Value);
            var player2Token = GenerateJwtToken(player2Id, matchId.Value);

            var player1Connection = new HubConnectionBuilder()
                .WithUrl($"{serverUri}/matchhub", options =>
                {
                    options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                    options.AccessTokenProvider = () => Task.FromResult(player1Token);
                })
                .Build();


            var player2Connection = new HubConnectionBuilder()
                .WithUrl($"{serverUri}/matchhub", options =>
                {
                    options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                    options.AccessTokenProvider = () => Task.FromResult(player2Token);
                })
                .Build();
            return new MatchHubIntegrationTest
            {
                Player1 = player1,
                Player2 = player2,
                MatchId = matchId,
                Player1Connection = player1Connection,
                Player2Connection = player2Connection
            };
        }

        internal readonly struct MatchHubIntegrationTest
        {
            public JoinRequest Player1 { get; init; }

            public JoinRequest Player2 { get; init; }

            public Guid? MatchId { get; init; }

            public HubConnection Player1Connection { get; init; }

            public HubConnection Player2Connection { get; init; }
        }

        internal static string? GenerateJwtToken(Guid playerId, Guid matchId)
        {
            var tokenHandler = new JwtSecurityTokenHandler();
            var key = Encoding.ASCII.GetBytes(JwtSecret);

            var tokenDescriptor = new SecurityTokenDescriptor
            {
                Subject = new ClaimsIdentity(new[]
                {
                    new Claim("playerId", playerId.ToString()),
                    new Claim(ClaimTypes.NameIdentifier, playerId.ToString()),
                    new Claim("matchId", matchId.ToString())
                }),
                Expires = DateTime.UtcNow.AddHours(1),
                SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature)
            };

            var token = tokenHandler.CreateToken(tokenDescriptor);
            return tokenHandler.WriteToken(token);
        }

        /// <summary>
        /// Creates a match hub connection that authenticates like a client with the player and match claims.
        /// </summary>
        /// <remarks>
        /// <c>DISTRIBUTED</c> mode registers a socket and its durable presence only for a connection with both claims.
        /// </remarks>
        /// <param name="factory">The test host to connect to.</param>
        /// <param name="serverUri">The base address of the test host.</param>
        /// <param name="playerId">The player the connection authenticates as.</param>
        /// <param name="matchId">Returns the assigned match; it is read when the connection starts.</param>
        /// <returns>The connection, not yet started.</returns>
        /// <summary>
        /// Waits until <paramref name="condition"/> holds and fails with the collected hub errors after 30 seconds.
        /// </summary>
        /// <remarks>
        /// An assertion inside a SignalR handler is swallowed, so a lost event would otherwise hang the test run.
        /// </remarks>
        /// <param name="condition">The state the test waits for.</param>
        /// <param name="expectation">Describes the awaited state in the failure message.</param>
        /// <param name="errors">The error events received so far.</param>
        /// <returns>A task that completes once the condition holds.</returns>
        internal static async Task WaitUntilAsync(Func<bool> condition, string expectation, IEnumerable<string> errors)
        {
            var timeout = TimeSpan.FromSeconds(30);
            var elapsed = Stopwatch.StartNew();
            while (!condition())
            {
                var timedOut = elapsed.Elapsed > timeout;
                if (timedOut)
                {
                    Assert.Fail($"Timed out waiting for {expectation}. Errors:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
                }

                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
        }

        internal static HubConnection CreateHubConnection(WebApplicationFactory<Program> factory, string serverUri, Guid playerId, Func<Guid?> matchId)
        {
            return new HubConnectionBuilder()
                .WithUrl($"{serverUri}/matchhub", options =>
                {
                    options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                    options.AccessTokenProvider = () => Task.FromResult(matchId() is Guid match ? GenerateJwtToken(playerId, match) : null);
                })
                .Build();
        }
    }
}
