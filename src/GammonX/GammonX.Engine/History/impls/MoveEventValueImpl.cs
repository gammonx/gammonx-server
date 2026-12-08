using GammonX.Models.Enums;

namespace GammonX.Engine.History
{
	// <inheritdoc />
	internal sealed class MoveEventValueImpl : IHistoryEventValue
	{
		// a single move is stored without arrays, because every applied move creates one value
		private readonly int _from;
		private readonly int _to;
		private readonly Tuple<int, int>[]? _moves;

		public MoveEventValueImpl(params Tuple<int, int>[] moves)
		{
			_moves = moves.ToArray();
		}

		internal MoveEventValueImpl(int from, int to)
		{
			_from = from;
			_to = to;
		}

		// <inheritdoc />
		public object GetValue()
		{
			if (_moves == null)
			{
				return new[] { Tuple.Create(_from, _to) };
			}

			return _moves.ToArray();
		}

		/// <summary>
		/// Converts the <see cref="GetValue"/> into a string representation.
		/// </summary>
		/// <returns>Converted string representation.</returns>
		public override string ToString()
		{
			if (_moves == null)
			{
				return $"{Convert(_from)}/{Convert(_to)}";
			}

			return string.Join(' ', _moves.Select(m => $"{Convert(m.Item1)}/{Convert(m.Item2)}"));
		}

		private static string Convert(int position)
		{
			if (position == BoardPositions.BearOffWhite || position == BoardPositions.BearOffBlack)
			{
				return "off";
			}
			if (position == BoardPositions.HomeBarWhite || position == BoardPositions.HomeBarBlack)
			{
				return "bar";
			}
			return $"{position}";
		}

		// <inheritdoc />
        public object Clone()
        {
            return _moves == null ? new MoveEventValueImpl(_from, _to) : new MoveEventValueImpl(_moves.ToArray());
        }
    }
}
