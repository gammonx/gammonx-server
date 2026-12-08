using GammonX.Engine.Extensions;
using GammonX.Engine.Services;

using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using Newtonsoft.Json;

namespace GammonX.Server.Performance.NN;

internal partial class NeuralBenchmarks
{
    private static readonly GameModus[] ColdStartModi =
        [GameModus.Backgammon, GameModus.Tavla, GameModus.Portes, GameModus.Fevga, GameModus.Plakoto];

    /// <summary>
    /// Prints one Mars request body per game modus and route, for measuring the first requests against a started server.
    /// </summary>
    /// <remarks>
    /// Each line is <c>REQUEST,modus,route,json</c>. The bodies use the start position of the modus and the roll 6-5.
    /// </remarks>
    /// <returns>A completed task.</returns>
    public Task WriteColdStartRequests()
    {
        foreach (var modus in ColdStartModi)
        {
            var board = BoardServiceFactory.Create(modus).CreateBoard().ToContract(false);
            foreach (var level in new[] { BotLevel.Expert, BotLevel.Hard })
            {
                var move = new EvalMoveRequestContract
                {
                    Modus = modus,
                    IsWhite = true,
                    Rolls = [6, 5],
                    Board = board,
                    BotLevel = level,
                    TurnNumber = 0,
                };
                output.WriteLine($"REQUEST,{modus},move-{level},{JsonConvert.SerializeObject(move)}");
            }

            var position = new EvalBoardRequestContract
            {
                Modus = modus,
                IsWhite = true,
                Board = board,
                BotLevel = BotLevel.Expert,
                TurnNumber = 0,
            };
            output.WriteLine($"REQUEST,{modus},board-Expert,{JsonConvert.SerializeObject(position)}");
        }

        return Task.CompletedTask;
    }
}
