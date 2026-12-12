using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Repository
{
    /// <summary>
    /// Provides capabilities to read data from the repository.
    /// </summary>
    public interface IRepositoryClient
    {
        /// <summary>
        /// Gets the base url of the underlying http client.
        /// </summary>
        public string BaseUrl { get; }

        /// <summary>
        /// Gets the ranked rating for the given player, variant, and match type.
        /// </summary>
        /// <remarks>
        /// GET /players/{id}/rating/{variant}/{type}
        /// </remarks>
        /// <param name="playerId">Player to search for.</param>
        /// <param name="variant">Variant to search for.</param>
        /// <param name="type">Match type to search for.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>An instance of <see cref="PlayerRatingResponseContract"/>.</returns>
        Task<PlayerRatingResponseContract?> GetRatingAsync(Guid playerId, MatchVariant variant, MatchType type, CancellationToken cancellationToken);

        /// <summary>
        /// Gets the games for the given <paramref name="playerId"/>.
        /// </summary>
        /// <remarks>
        /// GET /players/{id}/games
        /// </remarks>
        /// <param name="playerId">Player to search for.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>An instance of <see cref="PlayerGamesResponseContract"/>.</returns>
        Task<PlayerGamesResponseContract?> GetPlayersGames(Guid playerId, CancellationToken cancellationToken);

        /// <summary>
        /// Gets one page of the matches of the given <paramref name="playerId"/>, newest first.
        /// </summary>
        /// <remarks>
        /// GET /players/{id}/matches?limit=&amp;cursor=
        /// </remarks>
        /// <param name="playerId">Player to search for.</param>
        /// <param name="limit">Maximum number of matches of the page.</param>
        /// <param name="cursor">The <see cref="PlayerMatchesResponseContract.NextCursor"/> of the previous page, or <c>null</c> for the first page.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The page, or <c>null</c> if the repository could not be read.</returns>
        Task<PlayerMatchesResponseContract?> GetPlayerMatchesAsync(Guid playerId, int limit, string? cursor, CancellationToken cancellationToken);

        /// <summary>
        /// Gets the stored history of the given <paramref name="matchId"/>.
        /// </summary>
        /// <remarks>
        /// GET /matches/{id}/history
        /// </remarks>
        /// <param name="matchId">Match to read.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The history (<see cref="MatchHistoryResponseContract.Found"/> tells whether one is stored), or <c>null</c> if the repository could not be read.</returns>
        Task<MatchHistoryResponseContract?> GetMatchHistoryAsync(Guid matchId, CancellationToken cancellationToken);
    }
}
