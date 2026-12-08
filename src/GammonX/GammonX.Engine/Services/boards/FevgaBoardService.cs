using GammonX.Engine.Models;
using GammonX.Engine.Board;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Engine.Services
{
    // <inheritdoc />
    internal class FevgaBoardService : BoardBaseServiceImpl, IFevgaBoardService
	{
        // black must pass this in order to move others
        private readonly int _whiteStartCheckerIndex = 0;
        // white must pass this in order to move others
        private readonly int _blackStartCheckerIndex = 12;

        // <inheritdoc />
        public override GameModus Modus => GameModus.Fevga;

        // <inheritdoc />
        public override IBoardModel CreateBoard()
        {
            return new FevgaBoardModelImpl();
        }

        // <inheritdoc />
        public override IBoardModel CreateBoard(BoardModelContract contract)
        {
            return new FevgaBoardModelImpl(contract);
        }

        // <inheritdoc />
        public override bool CanMoveChecker(IBoardModel model, int from, int roll, bool isWhite)
        {
			if (model is IHomeBarModel homeBarModel)
			{
				// in Fevga, the first checker needs to pass the start index of the opponent
				// until then no other checker may be moved.
				if (HasPassedOpponentsStart(model, isWhite))
				{
					// we have a special case for black fevga checkers.
					// their last home field is index 11
					// their start field index is 12 (24)
					// black checkers must not move past the start field
					// except they can bear off
					if (!isWhite && !CanBearOffChecker(model, from, roll, isWhite))
					{
						var homeEndField = model.HomeRangeBlack.End.Value;
						// checkers must not pass their original start field
						if (from <= homeEndField && from + roll > homeEndField)
						{
							return false;
						}
					}

					if (CreatesAnInvalidStartFieldPrime(model, from, roll, isWhite))
						return false;

					return base.CanMoveChecker(model, from, roll, isWhite);
				}
				else
				{
					int furthest = GetFurthestCheckerIndex(model, isWhite);
					if (from == furthest)
						return base.CanMoveChecker(model, from, roll, isWhite);
					else if (furthest == -1)
                    {
                        var startIndex = isWhite ? homeBarModel.StartIndexWhite : homeBarModel.StartIndexBlack;
                        if (startIndex == from)
							return base.CanMoveChecker(model, startIndex, roll, isWhite);
					}
				}

				return false;
			}

			throw new InvalidOperationException("FevgaBoardService requires a board model that implements IHomeBarModel.");
		}

		// <inheritdoc />
		protected override int GetMoveableCheckerFields(IBoardModel model, bool isWhite, Span<int> destination)
		{
			if (model is IHomeBarModel homeBarModel)
			{
				if (HasPassedOpponentsStart(model, isWhite))
				{
					return base.GetMoveableCheckerFields(model, isWhite, destination);
				}

				// until the first checker passed the opponent's start, only that checker moves
				var furthest = GetFurthestCheckerIndex(model, isWhite);
				var startIndex = isWhite ? homeBarModel.StartIndexWhite : homeBarModel.StartIndexBlack;
				destination[0] = furthest == -1 ? startIndex : furthest;
				return 1;
			}

			throw new InvalidOperationException("FevgaBoardService requires a board model that implements IHomeBarModel.");
		}

		// <inheritdoc />
		public bool HasPassedOpponentsStart(IBoardModel model, bool isWhite)
		{
			var fields = model.Fields;
			var bearOffCount = isWhite ? model.BearOffCountWhite : model.BearOffCountBlack;
			// a color has passed if a checker got borne off
			if (bearOffCount > 0)
			{
				return true;
			}

			// a color has passed if 3 checkers are on the board
			var checkersOnBoard = 0;
			for (var index = 0; index < fields.Length; index++)
			{
				checkersOnBoard += BoardView.CheckerCount(fields[index], isWhite);
			}

			if (checkersOnBoard >= 3)
			{
				return true;
			}

			// only applicable for start: the first checker stands beyond the opponent's start point
			var first = isWhite ? _blackStartCheckerIndex : _whiteStartCheckerIndex;
			var end = isWhite ? fields.Length : _blackStartCheckerIndex;
			var single = isWhite ? -1 : 1;
			return IndexOf(fields, single, first, end) != -1;
		}

		private int GetFurthestCheckerIndex(IBoardModel model, bool isWhite)
		{
			// returns -1 if none checkers have been moved
			var fields = model.Fields;
			var start = isWhite ? _whiteStartCheckerIndex : _blackStartCheckerIndex;
			var sign = isWhite ? -1 : 1;

			// if the color rolled a one at start, both checkers share the furthest point
			var furthest = IndexOf(fields, 2 * sign, start, fields.Length);
			if (furthest == -1)
			{
				furthest = IndexOf(fields, sign, start + 1, fields.Length);
			}

			return furthest;
		}

		private static int IndexOf(int[] fields, int value, int start, int end)
		{
			for (var index = start; index < end; index++)
			{
				if (fields[index] == value)
				{
					return index;
				}
			}

			return -1;
		}

		private static bool CreatesAnInvalidStartFieldPrime(IBoardModel model, int from, int roll, bool isWhite)
		{
			var to = model.Geometry.Of(isWhite).Destination(from, roll);
			// check if this move would create a 6er prime on the opponents starting field
			var fieldCount = model.Fields.Length;
			var opponentStart = isWhite ? model.StartRangeBlack : model.StartRangeWhite;
			if (!IsIndexInRange(to, opponentStart, fieldCount))
			{
				return false;
			}

			// the move is applied as a delta while counting instead of on a cloned board
			var sign = isWhite ? -1 : 1;
			var bar = isWhite ? BoardPositions.HomeBarWhite : BoardPositions.HomeBarBlack;
			var bearOff = isWhite ? BoardPositions.BearOffWhite : BoardPositions.BearOffBlack;
			var (offset, length) = opponentStart.GetOffsetAndLength(fieldCount);
			var primeCounter = 0;
			for (var index = offset; index <= offset + length; index++)
			{
				var value = model.Fields[index];
				if (index == from && from != bar)
				{
					value -= sign;
				}

				if (index == to && to != bearOff)
				{
					value += sign;
				}

				var own = isWhite ? value < 0 : value > 0;
				if (!own)
				{
					break;
				}

				primeCounter++;
			}

			return primeCounter == 6;
		}

		private static bool IsIndexInRange(int index, Range range, int arrayLength)
		{
			var (start, length) = range.GetOffsetAndLength(arrayLength);
			int end = start + length + 1; // end inklusiv
			return index >= start && index < end;
		}
	}
}