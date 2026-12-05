using GammonX.Models.Contracts;
using GammonX.Models.Enums;

using Serilog;

namespace GammonX.Server.Services
{
    // <inheritdoc />
    public sealed class BotMatchmakingWorker(IServiceProvider serviceProvider) 
	: MatchmakingWorker(serviceProvider, MatchModus.Bot)
	{
		// pass
	}

	// <inheritdoc />
	public sealed class RankedMatchmakingWorker : MatchmakingWorker
	{
		public RankedMatchmakingWorker(IServiceProvider serviceProvider)
			: base(serviceProvider, MatchModus.Ranked)
		{
			// pass
		}
	}

	// <inheritdoc />
	public sealed class NormalMatchmakingWorker : MatchmakingWorker
	{
		public NormalMatchmakingWorker(IServiceProvider serviceProvider) 
			: base(serviceProvider, MatchModus.Normal)
		{
			// pass
		}
	}

	// <inheritdoc />
	public abstract class MatchmakingWorker : BackgroundService
	{
		private readonly IMatchmakingService _matchmakingService;

        private readonly LobbyCleanupService _lobbyCleanup;

		private readonly WorkerActivityGate _activity;

		private readonly TimeSpan _interval = TimeSpan.FromSeconds(2);
		
		private readonly MatchModus _modus;

		protected MatchmakingWorker(IServiceProvider serviceProvider, MatchModus matchModus)
		{
			_modus = matchModus;
			_matchmakingService = serviceProvider.GetRequiredKeyedService<IMatchmakingService>(matchModus);
            _lobbyCleanup = serviceProvider.GetRequiredService<LobbyCleanupService>();
			_activity = serviceProvider.GetRequiredService<WorkerActivityGate>();
		}

		// <inheritdoc />
		protected override async Task ExecuteAsync(CancellationToken stoppingToken)
		{
			Log.Logger.Information("Matchmaking Worker for '{matchModus}' started", _modus);
			while (!stoppingToken.IsCancellationRequested)
			{
				try
				{
					await _activity.WaitUntilActiveAsync(stoppingToken);
					await _matchmakingService.ExpireTicketsAsync(LobbyRules.Inactivity, stoppingToken);
                    await _lobbyCleanup.CleanupExpiredAsync(_matchmakingService, DateTime.UtcNow, stoppingToken);
                    await _matchmakingService.MatchQueuedPlayersAsync(stoppingToken);
				}
				catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
				{
					break;
				}
				catch (Exception ex)
				{
					Log.Logger.Information("An error occurred while try to match players: {errorMessage}", ex.Message);
				}
				await Task.Delay(_interval, stoppingToken);
			}
			Log.Logger.Information("Matchmaking Worker for '{matchModus}' stopped", _modus);
		}
	}
}
