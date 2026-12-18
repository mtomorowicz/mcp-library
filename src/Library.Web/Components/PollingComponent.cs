using Library.Infrastructure;
using Microsoft.AspNetCore.Components;

namespace Library.Web.Components;

/// <summary>Reads its data at the start and again every few seconds for as long as the page is open.</summary>
public abstract class PollingComponent : ComponentBase, IDisposable
{
    private readonly CancellationTokenSource gone = new();

    /// <summary>True while the last reading failed and the data shown is old.</summary>
    protected bool Stale { get; private set; }

    protected abstract TimeSpan Interval { get; }

    protected abstract Task ReadAsync(CancellationToken cancellationToken);

    protected async Task RefreshAsync()
    {
        try
        {
            await ReadAsync(gone.Token);
            Stale = false;
        }
        catch (Exception ex) when (ServiceOutage.Identify(ex, gone.Token) is not null)
        {
            Stale = true;
        }
    }

    protected override Task OnInitializedAsync() => RefreshAsync();

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(gone.Token))
            {
                await RefreshAsync();
                StateHasChanged();
            }
        }
        catch (OperationCanceledException)
        {
            // The page was left.
        }
    }

    public void Dispose()
    {
        gone.Cancel();
        gone.Dispose();
        GC.SuppressFinalize(this);
    }
}
