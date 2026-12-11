using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace InventoryMVC.IntegrationTests;

internal sealed class StockWriteGate : DbCommandInterceptor
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _arrivals;

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains("UPDATE", StringComparison.OrdinalIgnoreCase)
            && command.CommandText.Contains("[Stocks]", StringComparison.Ordinal))
        {
            if (Interlocked.Increment(ref _arrivals) == 2)
                _ready.TrySetResult();

            await _ready.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
        }

        return result;
    }
}
