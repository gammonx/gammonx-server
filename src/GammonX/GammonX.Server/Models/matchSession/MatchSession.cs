using GammonX.Models.Contracts;
using GammonX.Models;
using GammonX.Models.Enums;

using GammonX.Server.Contracts;
using GammonX.Server.Extensions;
using GammonX.Server.Services;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.Server.Models
{
	// <inheritdoc />
	public abstract class MatchSession : IMatchSessionModel
	{
		private readonly Func<IMatchSessionModel, bool> _isMatchOver;

		protected GameModus[] Rounds { get; init; }

		protected IGameSessionModel?[] GameSessions { get; init; }

		protected readonly IGameSessionFactory _gameSessionFactory;

		protected string LastExecutedCommand = string.Empty;

		// <inheritdoc />
		public Guid Id { get; }

		// <inheritdoc />
		public int GameRound { get; protected set; }

		// <inheritdoc />
		public MatchVariant Variant { get; }

		// <inheritdoc />
		public MatchModus Modus { get; }

		// <inheritdoc />
		public MatchType Type { get; }

		// <inheritdoc />
		public BotLevel BotLevel { get; }

		// <inheritdoc />
		public DateTime? StartedAt { get; protected set; }

		// <inheritdoc />
		public DateTime? EndedAt { get; protected set; }

		// <inheritdoc />
		public long Duration
		{
			get
			{
				if (!StartedAt.HasValue)
					return 0;

				var end = EndedAt ?? DateTime.UtcNow;
				var elapsedTicks = (end - StartedAt.Value).Ticks;
				return Math.Max(0L, elapsedTicks / TimeSpan.TicksPerMillisecond);
			}
		}

		// <inheritdoc />
		public MatchPlayerModel Player1 { get; protected set; }

		// <inheritdoc />
		public MatchPlayerModel Player2 { get; protected set; }

        internal SessionState Capture()
        {
            var rounds = GameSessions.OfType<IGameSessionModel>().Select(game =>
                game is GameSessionSnapshot shared ? shared.Capture(Player2.Id) : ((GameSessionImpl)game).Capture(Player2.Id));
            var state = new SessionState
            {
                BotLevel = BotLevel, LastCommand = LastExecutedCommand, StartedAt = StartedAt, EndedAt = EndedAt,
                First = Player1.Capture(), Second = Player2.Capture(),
                CubeOffer = (this as BackgammonMatchSession)?.CubeOfferPlayerId, Games = rounds.ToArray()
            };
            PopulateMatchState(state, GetGameSession(GameRound)?.ActivePlayer ?? Player1.Id);
            return state;
        }

        private protected MatchSession(SessionState state, GameSessionFactory games)
        {
            Id = state.Id;
            Variant = state.Variant;
            Modus = state.Modus;
            Type = state.Type;
            BotLevel = state.BotLevel;
            _isMatchOver = Type.GetMatchOverFunc();
            _gameSessionFactory = games;
            Rounds = GetGameModusList(Type);
            GameSessions = new IGameSessionModel[Rounds.Length];

            if (state.GameRound < 1 || state.GameRound > Rounds.Length ||
                state.Games.Length != state.GameRound && !(state.Games.Length == 0 && state.GameRound == 1))
            {
                throw new InvalidDataException("Invalid round sequence.");
            }

            GameRound = state.GameRound;
            LastExecutedCommand = state.LastCommand;
            StartedAt = state.StartedAt;
            EndedAt = state.EndedAt;
            Player1 = MatchPlayerModel.Restore(state.Player1!, state.First);
            Player2 = MatchPlayerModel.Restore(state.Player2!, state.Second);

            // In-flight sessions can contain the two discarded dice from an earlier server version.
            if (StartedAt == null && Player1.StartDiceRoll.HasValue && Player1.StartDiceRoll == Player2.StartDiceRoll)
            {
                Player1.SetStartDiceRoll(null);
                Player2.SetStartDiceRoll(null);
            }

            for (var index = 0; index < state.Games.Length; index++)
            {
                if (state.Games[index].Modus != Rounds[index])
                {
                    throw new InvalidDataException("Game rules differ from the scheduled round.");
                }
                GameSessions[index] = games.Restore(Id, state.Games[index]);
            }
        }

		private protected MatchSession(MatchSession source)
		{
			Id = source.Id;
			GameRound = source.GameRound;
			Variant = source.Variant;
			Modus = source.Modus;
			Type = source.Type;
			BotLevel = source.BotLevel;
			StartedAt = source.StartedAt;
			EndedAt = source.EndedAt;
			LastExecutedCommand = source.LastExecutedCommand;
			Rounds = source.Rounds;
			_gameSessionFactory = source._gameSessionFactory;
			_isMatchOver = source._isMatchOver;
			Player1 = (MatchPlayerModel)source.Player1.Clone();
			Player2 = (MatchPlayerModel)source.Player2.Clone();
			GameSessions = source.GameSessions.Select(GameSessionSnapshot.CloneSession).ToArray();
		}

		protected MatchSession(
			Guid id,
			QueueKey queueKey,
			IGameSessionFactory gameSessionFactory)
		{
			Id = id;
			GameRound = 1;
			Variant = queueKey.MatchVariant;
			Modus = queueKey.MatchModus;
			Type = queueKey.MatchType;
			BotLevel = queueKey.BotLevel;
			Rounds = GetGameModusList(queueKey.MatchType);
			GameSessions = new IGameSessionModel[Rounds.Length];
			_gameSessionFactory = gameSessionFactory;
			var emptyPlayerConnection = new PlayerConnection(Guid.Empty);
			emptyPlayerConnection.SetConnectionId(string.Empty);
			Player1 = new MatchPlayerModel(emptyPlayerConnection);
			Player2 = new MatchPlayerModel(emptyPlayerConnection);
			_isMatchOver = Type.GetMatchOverFunc();
		}

		// <inheritdoc />
		[ServerCommand(ServerCommands.JoinMatchCommand)]
		public void JoinSession(PlayerConnection player)
		{
			ArgumentNullException.ThrowIfNull(player.ConnectionId, nameof(player.ConnectionId));

			var valid = IsCommandCallValid(player.Id, ServerCommands.JoinMatchCommand);
			if (!valid)
			{
				throw new InvalidOperationException($"The given command '{ServerCommands.JoinMatchCommand}' is not in the list of allowed commands.");
			}

			if (Player1.Id == Guid.Empty)
			{
				Player1 = new MatchPlayerModel(player);
			}
			else if (Player2.Id == Guid.Empty)
			{
				if (player.Id == Player1.Id)
				{
					throw new InvalidOperationException("Player 1 cannot join as Player 2.");
				}

				Player2 = new MatchPlayerModel(player);
			}
			else
			{
				throw new InvalidOperationException("Both players are already assigned to this match session.");
			}

			LastExecutedCommand = ServerCommands.JoinMatchCommand;
		}

		// <inheritdoc />
		[ServerCommand(ServerCommands.StartMatchCommand)]
		public IGameSessionModel StartMatch(Guid callingPlayerId)
		{
			var valid = IsCommandCallValid(callingPlayerId, ServerCommands.StartMatchCommand);
			if (!valid)
			{
				throw new InvalidOperationException($"The given command '{ServerCommands.StartMatchCommand}' is not in the list of allowed commands.");
			}
			var startedGame = StartGame(callingPlayerId);
			LastExecutedCommand = ServerCommands.StartMatchCommand;
			return startedGame;
		}

		// <inheritdoc />
		public bool CanStartNextGame()
		{
			var activeGameSession = GetGameSession(GameRound);

			return
				!IsMatchOver() &&
				Player1 != null &&
				Player1.NextGameAccepted &&
				Player2 != null &&
				Player2.NextGameAccepted &&
				// game 1 starts next or max the last game round is available
				(GameRound == 1 || GameRound + 1 <= Rounds.Length) &&
				(activeGameSession == null || activeGameSession.Phase == GamePhase.GameOver);
		}

		// <inheritdoc />
		[ServerCommand(ServerCommands.StartGameCommand)]
		public IGameSessionModel StartNextGame(Guid callingPlayerId)
		{
			var valid = IsCommandCallValid(callingPlayerId, ServerCommands.StartGameCommand);
			if (!valid)
			{
				throw new InvalidOperationException($"The given command '{ServerCommands.StartGameCommand}' is not in the list of allowed commands.");
			}
			var startedGame = StartGame(callingPlayerId);
			LastExecutedCommand = ServerCommands.StartGameCommand;
			return startedGame;
		}

		// <inheritdoc />
		[ServerCommand(ServerCommands.RollCommand)]
		public void RollDices(Guid callingPlayerId)
		{
			var valid = IsCommandCallValid(callingPlayerId, ServerCommands.RollCommand);
			if (!valid)
			{
				throw new InvalidOperationException($"The given command '{ServerCommands.RollCommand}' is not in the list of allowed commands.");
			}

			var activeSession = GetGameSession(GameRound);
			if (activeSession == null)
				throw new InvalidOperationException($"No game session exists for round {GameRound}.");

			var activePlayerId = activeSession.ActivePlayer;

			if (callingPlayerId != activePlayerId)
			{
				throw new InvalidOperationException("It is not your turn to roll the dices.");
			}

			var isWhite = IsWhite(callingPlayerId);
			activeSession.RollDices(callingPlayerId, isWhite);
			LastExecutedCommand = ServerCommands.RollCommand;
		}

		// <inheritdoc />
		[ServerCommand(ServerCommands.MoveCommand)]
		public bool MoveCheckers(Guid callingPlayerId, int from, int to)
		{
			var valid = IsCommandCallValid(callingPlayerId, ServerCommands.MoveCommand);
			if (!valid)
			{
				throw new InvalidOperationException($"The given command '{ServerCommands.MoveCommand}' is not in the list of allowed commands.");
			}

			var activeSession = GetGameSession(GameRound);
			if (activeSession == null)
				throw new InvalidOperationException($"No game session exists for round {GameRound}.");

			var activePlayerId = activeSession.ActivePlayer;

			if (callingPlayerId != activePlayerId)
			{
				throw new InvalidOperationException("It is not your turn to move the checkers.");
			}

			var isWhite = IsWhite(callingPlayerId);
			activeSession.MoveCheckers(callingPlayerId, from, to, isWhite);
			LastExecutedCommand = ServerCommands.MoveCommand;

			if (GameOver(callingPlayerId, out var result))
			{
				if (!activeSession.Result.IsDraw)
				{
					var activePlayer = GetPlayer(callingPlayerId);
					activePlayer.Points += result.Points;
				}
				Player1.ActiveGameOver();
				Player2.ActiveGameOver();
				return true;
			}

			return false;
		}

		// <inheritdoc />
		[ServerCommand(ServerCommands.UndoMoveCommand)]
		public void UndoLastMove(Guid callingPlayerId)
		{
			var valid = IsCommandCallValid(callingPlayerId, ServerCommands.UndoMoveCommand);
			if (!valid)
			{
				throw new InvalidOperationException($"The given command '{ServerCommands.UndoMoveCommand}' is not in the list of allowed commands.");
			}

			var activeSession = GetGameSession(GameRound);
			if (activeSession == null)
				throw new InvalidOperationException($"No game session exists for round {GameRound}.");

			var activePlayerId = activeSession.ActivePlayer;

			if (callingPlayerId != activePlayerId)
			{
				throw new InvalidOperationException("It is not your turn to undo the last move.");
			}

			var isWhite = IsWhite(callingPlayerId);
			activeSession.UndoLastMove(callingPlayerId, isWhite);
			LastExecutedCommand = ServerCommands.UndoMoveCommand;
		}

		// <inheritdoc />
		public bool CanUndoLastMove(Guid callingPlayerId)
		{
			var activeSession = GetGameSession(GameRound);
			if (activeSession == null)
				throw new InvalidOperationException($"No game session exists for round {GameRound}.");

			var activePlayerId = activeSession.ActivePlayer;

			if (callingPlayerId == activePlayerId)
			{
				return activeSession.CanUndoLastMove(callingPlayerId);
			}

			return false;
		}

		// <inheritdoc />
		public bool CanEndTurn(Guid callingPlayerId)
		{
			if (IsMatchOver())
				return false;

			var activeSession = GetGameSession(GameRound);
			if (activeSession == null)
				throw new InvalidOperationException($"No game session exists for round {GameRound}.");

			if (activeSession.Phase == GamePhase.GameOver)
				return false;

			if (activeSession.ActivePlayer == callingPlayerId)
			{
				if (activeSession.DiceRolls.HasUnused)
				{
					return !activeSession.CanMove(IsWhite(callingPlayerId));
				}
				else
				{
					return true;
				}
			}
			return false;
		}

		// <inheritdoc />
		[ServerCommand(ServerCommands.EndTurnCommand)]
		public void EndTurn(Guid callingPlayerId)
		{
			var valid = IsCommandCallValid(callingPlayerId, ServerCommands.EndTurnCommand);
			if (!valid)
			{
				throw new InvalidOperationException($"The given command '{ServerCommands.EndTurnCommand}' is not in the list of allowed commands.");
			}

			var activeSession = GetGameSession(GameRound);
			if (activeSession == null)
				throw new InvalidOperationException($"No game session exists for round {GameRound}.");

			var activePlayerId = activeSession.ActivePlayer;

			if (callingPlayerId != activePlayerId)
			{
				throw new InvalidOperationException("It is not your turn to end the turn.");
			}

			var otherPlayerId = GetOtherPlayerId(callingPlayerId);
			activeSession.NextTurn(otherPlayerId);
			LastExecutedCommand = ServerCommands.EndTurnCommand;
		}

		// <inheritdoc />
		[ServerCommand(ServerCommands.ResignGameCommand)]
		public void ResignGame(Guid callingPlayerId)
		{
			var valid = IsCommandCallValid(callingPlayerId, ServerCommands.ResignGameCommand);
			if (!valid)
			{
				throw new InvalidOperationException($"The given command '{ServerCommands.ResignGameCommand}' is not in the list of allowed commands.");
			}

			var activeSession = GetGameSession(GameRound);
			if (activeSession == null)
			{
				throw new InvalidOperationException($"No game session exists for round {GameRound}.");
			}

			// other player gets the points for his score
			var otherPlayerId = GetOtherPlayerId(callingPlayerId);
			var otherPlayer = GetPlayer(otherPlayerId);
			var points = CalculateResignGamePoints(otherPlayerId, activeSession);
			otherPlayer.Points += points;
			var result = new GameResultModel(otherPlayerId, GameResult.Resign, GameResult.LostResign, points);

			activeSession.StopGame(result);
			Player1.ActiveGameOver();
			Player2.ActiveGameOver();

			LastExecutedCommand = ServerCommands.ResignGameCommand;
		}

		// <inheritdoc />
		[ServerCommand(ServerCommands.ResignMatchCommand)]
		public void ResignMatch(Guid callingPlayerId)
		{
			var valid = IsCommandCallValid(callingPlayerId, ServerCommands.ResignMatchCommand);
			if (!valid)
			{
				throw new InvalidOperationException($"The given command '{ServerCommands.ResignMatchCommand}' is not in the list of allowed commands.");
			}

			var otherPlayerId = GetOtherPlayerId(callingPlayerId);
			var otherPlayer = GetPlayer(otherPlayerId);
			var activePlayer = GetPlayer(callingPlayerId);

			// we must ensure that in a cash game all remaining games are considered as over
			if (Type == MatchType.CashGame)
			{
				for (int i = 0; i < GameSessions.Length; i++)
				{
					var gameSession = GameSessions[i];
					if (gameSession == null || gameSession.Phase != GamePhase.GameOver)
					{
						gameSession ??= GetOrCreateGameSession(i + 1);
						// we need to award the other player at least 1 more point than the resigning player
						var minDifference = activePlayer.Points + 1 - otherPlayer.Points;
						var resignGamePoints = CalculateResignGamePoints(otherPlayerId, gameSession);
						var pointsToAward = Math.Max(resignGamePoints, minDifference);
						var result = new GameResultModel(otherPlayerId, GameResult.Resign, GameResult.LostResign, pointsToAward);
						gameSession.StopGame(result);
						otherPlayer.Points += pointsToAward;
					}
				}
				GameRound = GameSessions.Length;
			}
			else
			{
				// we close the active game session
				var pointsAway = PointsAway(otherPlayerId);
				var activeGameSession = GetGameSession(GameRound);
				var result = new GameResultModel(otherPlayerId, GameResult.Resign, GameResult.LostResign, pointsAway);
				if (activeGameSession != null && activeGameSession.Phase != GamePhase.GameOver)
				{
					activeGameSession.StopGame(result);
				}
				// we award the other player with the missing points to win the match
				otherPlayer.Points += pointsAway;
			}

			Player1.ActiveGameOver();
			Player2.ActiveGameOver();
			EndedAt = DateTime.UtcNow;
			LastExecutedCommand = ServerCommands.ResignMatchCommand;
		}

		// <inheritdoc />
		public bool IsMatchOver()
		{
			var matchOver = _isMatchOver(this);
			if (matchOver)
			{
				EndedAt ??= DateTime.UtcNow;
			}
			return matchOver;
		}

		// <inheritdoc />
		public int PointsAway(Guid callingPlayerId)
		{
			var maxPoints = Type.GetMaxPoints();
			var player = GetPlayer(callingPlayerId);
			if (Type == MatchType.CashGame)
			{
				// in a cash game, the players are always 1 point away from winning it
				return 1;
			}
			return maxPoints - player.Points;
		}

		// <inheritdoc />
		public GameModus GetGameModus()
		{
			return Rounds[GameRound - 1];
		}

		// <inheritdoc />
		public virtual EventGameStatePayload GetGameState(Guid callingPlayerId)
		{
			var activeSession = GetGameSession(GameRound);
			if (activeSession == null)
				throw new InvalidOperationException($"No game session exists for round {GameRound}.");

			var allowedCommands = ServerCommands.GetAllowedCommands(this, callingPlayerId, LastExecutedCommand);

			if (Player1.Id.Equals(callingPlayerId))
			{
				return activeSession.ToPayload(callingPlayerId, allowedCommands, false, !Player1.IsBot && allowedCommands.Contains(ServerCommands.MoveCommand));
			}
			else if (Player2.Id.Equals(callingPlayerId))
			{
				// invert for player 2
				return activeSession.ToPayload(callingPlayerId, allowedCommands, true, !Player2.IsBot && allowedCommands.Contains(ServerCommands.MoveCommand));
			}

			throw new InvalidOperationException("Player is not part of this match session.");
		}

		// <inheritdoc />
		public IMatchHistory GetHistory()
		{
			return MatchHistoryImpl.Create(this);
		}

		// <inheritdoc />
		public EventMatchStatePayload ToPayload(Guid callingPlayerId)
		{
            var payload = new EventMatchStatePayload();
            PopulateMatchState(payload, callingPlayerId);
            return payload;
        }

        private void PopulateMatchState(MatchStatePayload payload, Guid callingPlayerId)
        {
            payload.Id = Id;
            payload.Player1 = Player1.ToContract();
            payload.Player2 = Player2.ToContract();
            payload.GameRound = GameRound;
            payload.GameRounds = GetGameRoundContracts();
            payload.Variant = Variant;
            payload.Modus = Modus;
            payload.Type = Type;
            payload.AllowedCommands = ServerCommands.GetAllowedCommands(this, callingPlayerId, LastExecutedCommand);

			if (_isMatchOver.Invoke(this))
			{
				payload.Winner = Player1.Points > Player2.Points ? Player1.Id : Player2.Id;
				payload.WinnerPoints = Player1.Points > Player2.Points ? Player1.Points : Player2.Points;
				payload.Loser = Player1.Points < Player2.Points ? Player1.Id : Player2.Id;
				payload.LoserPoints = Player1.Points < Player2.Points ? Player1.Points : Player2.Points;
			}

		}

		// <inheritdoc />
		public IGameSessionModel? GetGameSession(int gameRound)
		{
			var targetIndex = gameRound - 1;
			if (targetIndex < GameSessions.Length)
			{
				var existingSession = GameSessions[targetIndex];
				return existingSession;
			}
			return null;
		}

		// <inheritdoc />
		public IGameSessionModel?[] GetGameSessions()
		{
			return GameSessions;
		}

		// <inheritdoc />
		public bool IsAllowedCommand(Guid callingPlayerId, string command)
		{
			return IsCommandCallValid(callingPlayerId, command);
		}

		public TurnObligation? PendingObligation(Guid callingPlayerId)
		{
			var game = GetGameSession(GameRound);
			var player = GetPlayer(callingPlayerId);

			// Each claimed player owes one roll in the current opening round.
			if (game == null)
			{
				var matchNotStarted =
					StartedAt == null &&
					Player1.Claimed && Player2.Claimed &&
					!player.StartDiceRoll.HasValue;

				if (matchNotStarted)
				{
					return new TurnObligation(TurnDeadlineAction.StartMatch);
				}

				return null;
			}

			// A finished game retains its last active player.
			if (game.Phase == GamePhase.GameOver)
			{
				return !player.NextGameAccepted && !_isMatchOver(this)
					? new TurnObligation(TurnDeadlineAction.AcceptNextGame, game.Id)
					: null;
			}

			if (game.ActivePlayer != player.Id)
            {
                return null;
            }

			// Roll and move phases can change while the same player still owes this turn.
            var action = this is IDoubleCubeMatchSession { IsDoubleOfferPending: true }
                ? TurnDeadlineAction.RespondToCube
                : TurnDeadlineAction.PlayTurn;

            return new TurnObligation(action, game.Id, game.TurnNumber);
		}


		#region Abstract Methods

		/// <summary>
		/// Calculates the game score for the winning player given by <paramref name="playerId"/>.
		/// </summary>
		/// <param name="playerId">Player who won the game round.</param>
		/// <returns>Amount of points/score.</returns>
		protected abstract GameResultModel ConcludeGame(Guid playerId);

		/// <summary>
		/// Calculates the amount of points for the score of the non-resigning player.
		/// </summary>
		/// <param name="winnerId">The non-resigning player.</param>
		/// <param name="gameSession">The game whose current board determines the score.</param>
		/// <returns>Amount of points/score.</returns>
		protected abstract int CalculateResignGamePoints(Guid winnerId, IGameSessionModel gameSession);

		/// <summary>
		/// Gets the amount and order of the max playable game modus
		/// </summary>
		/// <param name="matchType">Match type which determines the game modus played.</param>
		/// <returns>A ordered list of game modus played in this match.</returns>
		protected abstract GameModus[] GetGameModusList(MatchType matchType);

		#endregion Abstract Methods

		#region Protected Methods

		protected virtual bool IsCommandCallValid(Guid callingPlayerId, string calledCommand)
		{
			var availableCommands = ServerCommands.GetAllowedCommands(this, callingPlayerId, LastExecutedCommand);
			if (availableCommands.Contains(calledCommand))
			{
				return true;
			}
			return false;
		}

		protected bool GameOver(Guid playerId, out GameResultModel result)
		{
			var activeSession = GetGameSession(GameRound);
			if (activeSession == null)
				throw new InvalidOperationException($"No game session exists for round {GameRound}.");

			result = GameResultModel.Empty();
			var isWhite = IsWhite(playerId);
			if (!activeSession.GameOver(isWhite))
				return false;

			if (Player1.Id.Equals(playerId))
			{
				result = ConcludeGame(playerId);
				activeSession.StopGame(result);
				return true;
			}
			else if (Player2.Id.Equals(playerId))
			{
				result = ConcludeGame(playerId);
				activeSession.StopGame(result);
				return true;
			}
			else
			{
				throw new InvalidOperationException("Player is not part of this match session.");
			}
		}

		protected Guid GetOtherPlayerId(Guid playerId)
		{
			if (Player1.Id.Equals(playerId))
			{
				return Player2.Id;
			}
			else if (Player2.Id.Equals(playerId))
			{
				return Player1.Id;
			}
			throw new InvalidOperationException("Player is not part of this match session.");
		}

		protected MatchPlayerModel GetPlayer(Guid playerId)
		{
			if (Player1.Id.Equals(playerId))
			{
				return Player1;
			}
			else if (Player2.Id.Equals(playerId))
			{
				return Player2;
			}
			throw new InvalidOperationException("Player is not part of this match session.");
		}

		protected bool IsWhite(Guid playerId)
		{
			// player 1 plays always with white checkers
			if (Player1.Id.Equals(playerId))
			{
				return true;
			}
			// player 2 plays always with black checkers
			else if (Player2.Id.Equals(playerId))
			{
				return false;
			}
			throw new InvalidOperationException("Player is not part of this match session.");
		}

		#endregion

		#region Private Methods

		private IGameSessionModel StartGame(Guid callingPlayerId)
		{
			var gameSession = GetOrCreateGameSession(GameRound);
			var otherPlayerId = GetOtherPlayerId(callingPlayerId);

			if (gameSession.Phase != GamePhase.GameOver)
			{
				if (GameRound == 1)
				{
					StartedAt = DateTime.UtcNow;
				}
				gameSession.StartGame(callingPlayerId, otherPlayerId);
				return gameSession;
			}
			else if (GameRound <= Rounds.Length)
			{
				GameRound++;
				var newSession = GetOrCreateGameSession(GameRound);
				newSession.StartGame(callingPlayerId, otherPlayerId);
				return newSession;
			}
			else
			{
				throw new InvalidOperationException($"Cannot start game for round {GameRound}, no more rounds available.");
			}
		}

		private IGameSessionModel GetOrCreateGameSession(int round)
		{
			var existingSession = GetGameSession(round);
			if (existingSession == null)
			{
				var activeModus = GetGameModus();
				var newSession = _gameSessionFactory.Create(Id, activeModus);
				GameSessions[round - 1] = newSession;
				return newSession;
			}
			return existingSession;
		}

		private GameRoundContract[] GetGameRoundContracts()
		{
			var gameRoundContracts = new List<GameRoundContract>();
			for (int gameRoundIndex = 0; gameRoundIndex < GameSessions.Length; gameRoundIndex++)
			{
				var session = GameSessions[gameRoundIndex];
				// if game round is already started or played
				if (session != null)
				{
					var contract = session.ToContract(gameRoundIndex);
					gameRoundContracts.Add(contract);
				}
			}
			return gameRoundContracts.ToArray();
		}

		#endregion Private Methods

		#region ICloneable Impl

		// <inheritdoc />
		public abstract object Clone();

		#endregion ICloneable Impl
	}
}
