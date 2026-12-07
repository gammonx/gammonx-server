using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

using GammonX.Engine.Services;

namespace GammonX.Mars.Training.Generator;

internal sealed class RolloutDice : IDiceService
{
    // SHA-256 blocks keep streams reproducible across processes, platforms and trial ordering.

    private const int CounterOffset = 4 + 14 + 4;
    
    private readonly byte[] _input = new byte[CounterOffset + 8];
    
    private readonly byte[] _block = new byte[32];
    
    private int _offset = 32;
    
    private ulong _counter;

    internal RolloutDice(int pilotSeed, string positionId, int trialIndex)
    {
        BinaryPrimitives.WriteInt32LittleEndian(_input, pilotSeed);
        Encoding.ASCII.GetBytes(positionId, _input.AsSpan(4, 14));
        BinaryPrimitives.WriteInt32LittleEndian(_input.AsSpan(18), trialIndex);
    }

    /// <inheritdoc />
    public int[] Roll(int numberOfDice, int sidesPerDie)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(numberOfDice);
        ArgumentOutOfRangeException.ThrowIfLessThan(sidesPerDie, 2);
        var rolls = new int[numberOfDice];
        // Reject the short remainder of the 2^32 range to keep each face equiprobable.
        ulong limit = (1UL << 32) / (uint)sidesPerDie * (uint)sidesPerDie;
        for (int i = 0; i < rolls.Length; i++)
        {
            uint sample;
            do
            {
                if (_offset == _block.Length)
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(_input.AsSpan(CounterOffset), _counter++);
                    SHA256.HashData(_input, _block);
                    _offset = 0;
                }

                sample = BinaryPrimitives.ReadUInt32LittleEndian(_block.AsSpan(_offset));
                _offset += sizeof(uint);
            } while (sample >= limit);

            rolls[i] = (int)(sample % (uint)sidesPerDie) + 1;
        }

        return rolls;
    }
}
