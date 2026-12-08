using GammonX.Engine.History;
using GammonX.Engine.Board;

using GammonX.Models.Enums;

// ReSharper disable NonReadonlyMemberInGetHashCode

namespace GammonX.Engine.Models
{
	/// <summary>
	/// Provides some standard functionality for the most common board models.
	/// </summary>
	internal abstract class BoardBaseImpl : IBoardModel, ICloneable, IEquatable<IBoardModel>
	{
		// <inheritdoc />
		public abstract GameModus Modus { get; }

		// <inheritdoc />
		public abstract int[] Fields { get; protected set; }

		// <inheritdoc />
		public IBoardHistory History { get; init; } = new BoardHistoryImpl();

		// <inheritdoc />
		public abstract Range HomeRangeWhite { get; }

		// <inheritdoc />
		public abstract Range HomeRangeBlack { get; }

		// <inheritdoc />
		public virtual Range StartRangeWhite { get; } = new(0, 5);

		// <inheritdoc />
		public virtual Range StartRangeBlack { get; } = new(23, 18);

		// <inheritdoc />
		public virtual int BearOffCountWhite { get; protected set; }

		// <inheritdoc />
		public virtual int BearOffCountBlack { get; protected set; }

		// <inheritdoc />
		public virtual int WinConditionCount => 15;

		// <inheritdoc />
		public abstract int BlockAmount { get; }

		// <inheritdoc />
		public int PipCountWhite => GetPipCount(true);

		// <inheritdoc />
		public int PipCountBlack => GetPipCount(false);

		// <inheritdoc />
		public abstract BoardGeometry Geometry { get; }

		// <inheritdoc />
		public virtual void BearOffChecker(bool isWhite, int amount)
		{
			if (isWhite)
			{
				BearOffCountWhite += amount;
			}
			else
			{
				BearOffCountBlack += amount;
			}
		}

		// <inheritdoc />
		public abstract IBoardModel InvertBoard();

		/// <summary>
		/// Overwrites the <see cref="Fields"/> property.
		/// </summary>
		/// <remarks>
		/// Marked as internal and should only be used for unit test purposes.
		/// </remarks>
		/// <param name="fields">Fields array to set.</param>
		public void SetFields(int[] fields)
		{
			fields.CopyTo(Fields, 0);
		}

		// <inheritdoc />
		public object Clone() => CloneWithHistory((IBoardHistory)((ICloneable)History).Clone());

		/// <summary>
		/// Copies checker positions and variant state with an empty history for comparisons and move traversal.
		/// </summary>
		internal BoardBaseImpl CreatePositionSnapshot() => CloneWithHistory(new BoardHistoryImpl());

		/// <summary>
		/// Clones the board with the specified history.
		/// </summary>
		/// <param name="history">The history to associate with the cloned board.</param>
		/// <returns>A cloned board with the specified history.</returns>
		protected abstract BoardBaseImpl CloneWithHistory(IBoardHistory history);

		// <inheritdoc />
		public bool Equals(IBoardModel? other)
		{
			if (ReferenceEquals(this, other))
			{
				return true;
			}

			if (other is not BoardBaseImpl otherBoard || Modus != otherBoard.Modus)
			{
				return false;
			}

			var length = PositionKey.Length(this);
			if (PositionKey.Length(otherBoard) != length)
			{
				return false;
			}

			Span<int> key = stackalloc int[length];
			Span<int> otherKey = stackalloc int[length];
			PositionKey.Write(this, key);
			PositionKey.Write(otherBoard, otherKey);
			return key.SequenceEqual(otherKey);
		}

		// <inheritdoc />
		public override bool Equals(object? obj)
		{
			return obj is IBoardModel other && Equals(other);
		}

		// <inheritdoc />
		public override int GetHashCode()
		{
			Span<int> key = stackalloc int[PositionKey.Length(this)];
			PositionKey.Write(this, key);
			return HashCode.Combine(Modus, PositionKey.Hash(key));
		}

		/// <summary>
		/// Calculates the pip count of one color: every checker on the board needs its bear-off pips, every checker on
		/// the bar one pip more than the farthest board point.
		/// </summary>
		/// <param name="isWhite">Indicates whether to calculate the pip count of white.</param>
		/// <returns>The pip count of the color.</returns>
		protected virtual int GetPipCount(bool isWhite)
		{
			var geometry = Geometry.Of(isWhite);
			var pipCount = GetPipCount(Fields, geometry, isWhite);
			if (this is IHomeBarModel homeBar)
			{
				var barCount = isWhite ? homeBar.HomeBarCountWhite : homeBar.HomeBarCountBlack;
				pipCount += barCount * (Fields.Length + 1);
			}

			return pipCount;
		}

		/// <summary>
		/// Calculates the bear-off pips of one color's checkers in a signed field array.
		/// </summary>
		/// <param name="fields">The fields or pinned fields; negative counts are white checkers, positive counts black checkers.</param>
		/// <param name="geometry">The geometry of the color.</param>
		/// <param name="isWhite">Indicates whether to count white checkers.</param>
		/// <returns>The pips of the color's checkers in <paramref name="fields"/>.</returns>
		protected static int GetPipCount(int[] fields, PlayerGeometry geometry, bool isWhite)
		{
			var pipCount = 0;
			for (var index = 0; index < fields.Length; index++)
			{
				var checkers = BoardView.CheckerCount(fields[index], isWhite);
				pipCount += checkers * geometry.BearOffPips(index);
			}

			return pipCount;
		}
	}
}
