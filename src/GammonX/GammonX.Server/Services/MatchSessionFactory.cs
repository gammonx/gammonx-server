using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using GammonX.Server.Models;

namespace GammonX.Server.Services
{
	/// <summary>
	/// Provides a factory to create match sessions based on the match id and game modus.
	/// </summary>
	public interface IMatchSessionFactory
	{
		/// <summary>
		/// Create a new match session model based on the match id and queue key.
		/// </summary>
		/// <param name="id">Match id.</param>
		/// <param name="queueKey">Queue key.</param>
		/// <returns>A match session</returns>
		IMatchSessionModel Create(Guid id, QueueKey queueKey);
	}

	// <inheritdoc />
	public class MatchSessionFactory : IMatchSessionFactory
	{
		private readonly IGameSessionFactory _gameSessionFactory;

        internal static MatchSession Restore(SessionState state, IGameSessionFactory games)
        {
            return state.Variant switch
            {
                MatchVariant.Backgammon => new BackgammonMatchSession(state, games),
                MatchVariant.Tavla => new TavlaMatchSession(state, games),
                MatchVariant.Tavli => new TavliMatchSession(state, games),
                _ => throw new InvalidDataException("Unknown match rules.")
            };
        }

		public MatchSessionFactory(IGameSessionFactory gameSessionFactory)
		{
			_gameSessionFactory = gameSessionFactory;
		}

		// <inheritdoc />
		public IMatchSessionModel Create(Guid id, QueueKey queueKey)
		{
			switch (queueKey.MatchVariant)
			{
				case MatchVariant.Backgammon:
					return new BackgammonMatchSession(id, queueKey, _gameSessionFactory);
				case MatchVariant.Tavla:
					return new TavlaMatchSession(id, queueKey, _gameSessionFactory);
				case MatchVariant.Tavli:
					return new TavliMatchSession(id, queueKey, _gameSessionFactory);
				default:
					throw new ArgumentOutOfRangeException(nameof(queueKey), "Unknown match variant from queue key.");
			}
		}
	}
}
