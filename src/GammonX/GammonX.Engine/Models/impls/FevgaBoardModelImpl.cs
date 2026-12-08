using GammonX.Engine.History;
using GammonX.Engine.Board;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

namespace GammonX.Engine.Models
{
	/// <summary>
	/// Fevga implementation.
	/// <seealso href="https://www.bkgm.com/variants/Fevga.html"/>
	/// <seealso href="https://www.bkgm.com/variants/Tavli.html"/>
	/// </summary>
	internal sealed class FevgaBoardModelImpl : BoardBaseImpl, IHomeBarModel, IFevgaBoardModel
	{
		internal FevgaBoardModelImpl(BoardModelContract contract)
		{
			Fields = contract.Fields;
			BearOffCountWhite = contract.BearOffCountWhite;
			BearOffCountBlack = contract.BearOffCountBlack;
			HomeBarCountWhite = contract.HomeBarCountWhite;
			HomeBarCountBlack = contract.HomeBarCountBlack;
		}

		public FevgaBoardModelImpl()
		{
			Fields =
			[
				-1, // Field 1  :: 1 White Checkers
				0, // Field 2
				0, // Field 3
				0, // Field 4
				0, // Field 5
				0, // Field 6
				0, // Field 7  :: Black Home
				0, // Field 8  :: Black Home
				0, // Field 9  :: Black Home
				0, // Field 10 :: Black Home
				0, // Field 11 :: Black Home
				0, // Field 12 :: Black Home
				1, // Field 13 :: 1 Black Checkers
				0, // Field 14
				0, // Field 15
				0, // Field 16
				0, // Field 17
				0, // Field 18
				0, // Field 19 :: White Home
				0, // Field 20 :: White Home
				0, // Field 21 :: White Home
				0, // Field 22 :: White Home
				0, // Field 23 :: White Home 
				0 // Field 24 :: White Home
			];
		}

		// <inheritdoc />
		public override GameModus Modus => GameModus.Fevga;

		// <inheritdoc />
		public override int[] Fields { get; protected set; }

		// <inheritdoc />
		public override BoardGeometry Geometry => BoardGeometry.Fevga;

		// <inheritdoc />
		public override Range HomeRangeWhite { get; } = new(18, 23);

		// <inheritdoc />
		public override Range HomeRangeBlack { get; } = new(6, 11);

		// <inheritdoc />
		public override Range StartRangeBlack { get; } = new(12, 17);

		// <inheritdoc />
		public override int BlockAmount => 1;


		// <inheritdoc />
		public int HomeBarCountWhite { get; private set; } = 14;

		// <inheritdoc />
		public int HomeBarCountBlack { get; private set; } = 14;

		// <inheritdoc />
		public int StartIndexWhite => BoardPositions.HomeBarWhite;

		// <inheritdoc />
		public int StartIndexBlack => BoardPositions.HomeBarBlack;

		// <inheritdoc />
		public bool MustEnterFromHomebar => false;

		// <inheritdoc />
		public bool CanSendToHomeBar => false;

		// <inheritdoc />
		public override IBoardModel InvertBoard()
		{
			var invertedFields = InvertFevgaBoardDiagonalHorizontally(Fields);
			return new FevgaBoardModelImpl()
			{
				// assign white values to black
				BearOffCountBlack = BearOffCountWhite,
				HomeBarCountBlack = HomeBarCountWhite,
				// assign black values to white
				BearOffCountWhite = BearOffCountBlack,
				HomeBarCountWhite = HomeBarCountBlack,
				// inverted board fields
				Fields = invertedFields,
			};
		}

		// <inheritdoc />
		public IBoardModel InvertBoardVertically()
		{
			var invertedFields = InvertFevgaBoardVertically(Fields);
			return new FevgaBoardModelImpl()
			{
				// inverted board fields
				Fields = invertedFields,
			};
		}

		// <inheritdoc />
		public bool HasPassedOpponentStart(bool isWhite)
		{
			throw new NotImplementedException();
		}

		// <inheritdoc />
		protected override BoardBaseImpl CloneWithHistory(IBoardHistory history)
		{
			return new FevgaBoardModelImpl()
			{
				BearOffCountWhite = BearOffCountWhite,
				BearOffCountBlack = BearOffCountBlack,
				HomeBarCountBlack = HomeBarCountBlack,
				HomeBarCountWhite = HomeBarCountWhite,
				// clone is okay for primitive types
				Fields = (int[])Fields.Clone(),
				History = history
			};
		}

		// <inheritdoc />
		public void AddToHomeBar(bool isWhite, int amount)
		{
			if (isWhite)
			{
				HomeBarCountWhite += amount;
			}
			else
			{
				HomeBarCountBlack += amount;
			}
		}

		// <inheritdoc />
		public void RemoveFromHomeBar(bool isWhite, int amount)
		{
			if (isWhite)
			{
				HomeBarCountWhite -= amount;
			}
			else
			{
				HomeBarCountBlack -= amount;
			}
		}

		private static int[] InvertFevgaBoardDiagonalHorizontally(int[] originalFields)
		{
			int[] invertedFields = new int[24];
			for (int i = 0; i < 24; i++)
			{
				// first half (0–11) mirrors to (12–23)
				// second half (12–23) mirrors to (0–11)
				int mirroredIndex = (i < 12) ? i + 12 : i - 12;
				invertedFields[mirroredIndex] = -originalFields[i];
			}

			return invertedFields;
		}

		private static int[] InvertFevgaBoardVertically(int[] originalFields)
		{
			int[] invertedFields = new int[24];
			for (int i = 0; i < 12; i++)
			{
				// inverts upper half index 0 to 11
				int mirroredIndex = 11 - i;
				invertedFields[mirroredIndex] = originalFields[i];
			}

			for (int i = 12; i < 24; i++)
			{
				// inverts lower half index 12 to 23
				int mirroredIndex = 35 - i;
				invertedFields[mirroredIndex] = originalFields[i];
			}

			return invertedFields;
		}
	}
}
