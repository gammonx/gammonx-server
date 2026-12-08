using GammonX.Models.Contracts;

using GammonX.Engine.Models;

using GammonX.Models.Enums;

namespace GammonX.Engine.Services
{
    /// <summary>
    /// Helper service to create different board setups for the given modus.
    /// </summary>
    public interface IBoardService
    {
        /// <summary>
        /// Gets the game mode on which the created board are based on.
        /// </summary>
        GameModus Modus { get; }

        /// <summary>
        /// Creates a new board with the initial setup for a game of the given modus.
        /// </summary>
        /// <remarks>
        /// Negative numbers in the array represent the number of pieces for the white player, 
        /// while positive numbers represent the pieces for the black player.
        /// </remarks>
        /// <returns>An instance of <see cref="IBoardModel"/>.</returns>
        IBoardModel CreateBoard();

        /// <summary>
        /// Creates a board based on the given <paramref name="contract"/>.
        /// </summary>
        /// <remarks>
        /// Creating a board from a contract does not provide any history information.
        /// </remarks>
        /// <param name="contract">Contract to parse from.</param>
        /// <returns>An instance of <see cref="IBoardModel"/>.s</returns>
        IBoardModel CreateBoard(BoardModelContract contract);

        /// <summary>
        /// Moves a piece from one position to another on the board.
        /// </summary>
        /// <param name="model">The board model to operate on.</param>
        /// <param name="from">Position to move from.</param>
        /// <param name="to">Position to move to.</param>
        /// <param name="isWhite">Indicates if white or black pieces move.</param>
        void MoveCheckerTo(IBoardModel model, int from, int to, bool isWhite);

        /// <summary>
        /// Moves a piece from one position to another on the board.
        /// </summary>
        /// <param name="model">The board model to operate on.</param>
        /// <param name="from">Position to move from.</param>
        /// <param name="roll">Value of the used dice roll.</param>
        /// <param name="isWhite">Indicates if white or black pieces move.</param>
        /// <returns>Indicates success of the move.</returns>
        internal bool MoveChecker(IBoardModel model, int from, int roll, bool isWhite);

		/// <summary>
		/// Undoes the given <paramref name="moveToUndo"/>.
		/// </summary>
		/// <remarks>
		/// Undoing a move on the board has no internal validation. The validation if an undo move is right
		/// is handled by the caller (e.g. game server).
		/// </remarks>
		/// <param name="model">Model to operate on.</param>
		/// <param name="moveToUndo">Move to undo.</param>
		/// <param name="isWhite">Indicates if white or black pieces move.</param>
		void UndoMove(IBoardModel model, MoveModel moveToUndo, bool isWhite);

        /// <summary>
        /// Adds the given <paramref name="rolls"/> to the board history for player <paramref name="isWhite"/>.
        /// </summary>
        /// <param name="model">Provides the history to add on.</param>
        /// <param name="isWhite">Indicates if white or black pieces move.</param>
        /// <param name="rolls">Roll Event values to add.</param>
        void AddRollEventToHistory(IBoardModel model, bool isWhite, int[] rolls);

        /// <summary>
        /// Adds the given <paramref name="cubeAction"/> to the board history for player <paramref name="isWhite"/>.
        /// </summary>
        /// <param name="model">Provides the history to add on.</param>
        /// <param name="isWhite">Indicates if white or black pieces move.</param>
        /// <param name="cubeAction">Cube action to add.</param>
        void AddCubeEventToHistory(IBoardModel model, bool isWhite, CubeAction cubeAction);

        /// <summary>
        /// Resolves a coordinate command to contiguous steps and their dice, or null when no legal
        /// interpretation exists. Prefers a single step, then tries combined paths in ascending die order.
        /// Leaves the board and the supplied dice untouched.
        /// </summary>
        /// <param name="model">Board at the start of the command.</param>
        /// <param name="isWhite">True for white checkers, false for black.</param>
        /// <param name="from">Starting point or bar entry position.</param>
        /// <param name="to">Requested destination or bear-off position.</param>
        /// <param name="rolls">Unused dice for the current turn, including each remaining double.</param>
        /// <returns>The ordered steps and the die spent on each, or <see langword="null"/> if the command is illegal.</returns>
        MoveSequenceModel? ResolveMoveSequence(IBoardModel model, bool isWhite, int from, int to, params int[] rolls);

        /// <summary>
        /// Checks whether any remaining die can be played from this position.
        /// </summary>
        /// <param name="model">Board to examine.</param>
        /// <param name="isWhite">True for white checkers, false for black.</param>
        /// <param name="rolls">Dice still available to the player.</param>
        /// <returns>True if any checker can move or bear off with an available die.</returns>
        bool CanUseAnyRoll(IBoardModel model, bool isWhite, params int[] rolls);

        /// <summary>
        /// Checks if the given checker can be moved from to a given position based
        /// on the roll.
        /// </summary>
        /// <param name="model">The board model to operate on.</param>
        /// <param name="from">Position to move from.</param>
        /// <param name="roll">Value of the used dice roll.</param>
        /// <param name="isWhite">Indicates if the white or black pieces move.</param>
        /// <returns>Indicates if the given dice roll value can be moved from.</returns>
        bool CanMoveChecker(IBoardModel model, int from, int roll, bool isWhite);

		/// <summary>
		/// Checks if the given checker can be born off.
		/// </summary>
		/// <param name="model">The board model to operate on.</param>
		/// <param name="from">Position to move from.</param>
		/// <param name="roll">Value of the used dice roll.</param>
		/// <param name="isWhite">Indicates if the white or black pieces move.</param>
		/// <returns>Indicates if the given dice roll value can bear of a checker from.</returns>
		bool CanBearOffChecker(IBoardModel model, int from, int roll, bool isWhite);

        /// <summary>
        /// Calculates all legal moves for the given player based on the current board state
        /// and the given dice rolls.
        /// </summary>
        /// <remarks>
        /// Flattens a combined move. E.g. (0,3) and (3,5) becomes (0,5).
        /// </remarks>
        /// <param name="model">Board model to operate on.</param>
        /// <param name="isWhite">Indicates if the white or black pieces should be moved.</param>
        /// <param name="rolls">1:n Dice roll values</param>
        /// <returns>A tuple array containing all legal moves from to as a flattened array.</returns>
        ValueTuple<int, int>[] GetLegalMovesAsFlattenedList(IBoardModel model, bool isWhite, params int[] rolls);

		/// <summary>
		/// Calculates all legal moves for the given player based on the current board state and the given dice rolls.
		/// </summary>
        /// <remarks>
        /// The moves within a move sequences must not be reordered. They have to be played in the exact same
        /// order as they were placed in the list.
        /// Includes distinct move orderings even when they lead to the same terminal board.
        /// Restores the board and its history before returning.
        /// </remarks>
		/// <param name="model">Board model to operate on.</param>
		/// <param name="isWhite">Indicates if the white or black pieces should be moved.</param>
		/// <param name="rolls">1:n Dice roll values</param>
		/// <returns>An array of move sequences.</returns>
		MoveSequenceModel[] GetLegalMoveSequences(IBoardModel model, bool isWhite, params int[] rolls);

        /// <summary>
        /// Calculates all legal moves for the given player based on the current board state and the given dice rolls.
        /// </summary>
        /// <remarks>
        /// Only returns move sequences which result in a unique end board state.
        /// Restores the board and its history before returning or propagating cancellation.
        /// </remarks>
        /// <param name="model">Board model to operate on.</param>
        /// <param name="isWhite">Indicates if the white or black pieces should be moved.</param>
        /// <param name="rolls">Dice roll values.</param>
        /// <param name="cancellationToken">Cancels traversal without returning partial move sequences.</param>
        /// <returns>An array of move sequences.</returns>
        /// <exception cref="OperationCanceledException">The cancellation token was cancelled.</exception>
        MoveSequenceModel[] GetUniqueLegalMoveSequences(IBoardModel model, bool isWhite, int[] rolls, CancellationToken cancellationToken);
        
		/// <summary>
		/// Explores legal move sequences and passes each one to the <paramref name="visitor"/>.
		/// Stops exploration early when the visitor returns <c>true</c> for a sequence that uses the most dice so far.
		/// </summary>
		/// <remarks>
		/// The visitor is a struct passed by reference, so the exploration calls it directly and the caller reads the
		/// visitor's state afterwards; no delegate or closure is allocated.
		/// </remarks>
		/// <typeparam name="TVisitor">The visitor type.</typeparam>
		/// <param name="model">Board model to operate on.</param>
		/// <param name="isWhite">Indicates if the white or black pieces should be moved.</param>
		/// <param name="rolls">1:n Dice roll values.</param>
		/// <param name="visitor">Receives each legal leaf sequence.</param>
		/// <returns><c>true</c> if the visitor returned <c>true</c> for a sequence that uses the most dice.</returns>
		bool ExploreLegalMoveSequences<TVisitor>(IBoardModel model, bool isWhite, int[] rolls, ref TVisitor visitor)
			where TVisitor : struct, IMoveSequenceVisitor;

		/// <summary>
		/// Applies a legal move without validating it and without writing history, and records how to undo it.
		/// </summary>
		/// <remarks>
		/// For searches on working boards whose history nobody reads; the move must come from the move generation of
		/// the same position.
		/// </remarks>
		/// <param name="model">Board model to operate on.</param>
		/// <param name="from">The start position of the move.</param>
		/// <param name="to">The target position of the move.</param>
		/// <param name="isWhite">Indicates if a white or black checker is moved.</param>
		/// <param name="undoLog">Receives the state to restore with <see cref="UndoLegalMove"/>.</param>
		internal void ApplyLegalMove(IBoardModel model, int from, int to, bool isWhite, MoveUndoLog undoLog);

		/// <summary>
		/// Undoes the last move applied with <see cref="ApplyLegalMove"/>.
		/// </summary>
		/// <param name="model">Board model to operate on.</param>
		/// <param name="undoLog">The log the move was recorded in.</param>
		internal void UndoLegalMove(IBoardModel model, MoveUndoLog undoLog);
	    }
}
