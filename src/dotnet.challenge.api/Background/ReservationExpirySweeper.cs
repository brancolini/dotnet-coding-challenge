using dotnet.challenge.api.Services;

namespace dotnet.challenge.api.Background;

/// <summary>
/// Periodically sweeps Active reservations whose ExpiresAt has passed and returns
/// their quantity to the owning product's Stock.
/// </summary>
public sealed class ReservationExpirySweeper : BackgroundService
{
    private readonly IInventoryService _inventory;
    private readonly ILogger<ReservationExpirySweeper> _logger;

    public ReservationExpirySweeper(
        IInventoryService inventory, ILogger<ReservationExpirySweeper> logger)
    {
        _inventory = inventory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await _inventory.SweepExpiredAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Expiry sweep failed");
            }
        }
    }
}
