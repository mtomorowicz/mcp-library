using Library.Infrastructure;
using Microsoft.AspNetCore.Components;

namespace Library.Web.Components;

/// <summary>Reads its data at the start and again every few seconds for as long as the page is open.</summary>
public abstract class PollingComponent : ComponentBase, IDisposable
{
    private readonly CancellationTokenSource gone = new();

    // Taken once: a reading still under way when the page is left ends after the source is disposed, and asking a
    // disposed source for its token throws.
    private readonly CancellationToken leaving;

    protected PollingComponent() => leaving = gone.Token;

    /// <summary>True while the last reading failed and the data shown is old.</summary>
    protected bool Stale { get; private set; }

    protected abstract TimeSpan Interval { get; }

    protected abstract Task ReadAsync(CancellationToken cancellationToken);

    protected async Task RefreshAsync()
    {
        try
        {
            await ReadAsync(leaving);
            Stale = false;
        }
        catch (Exception ex) when (ServiceOutage.Identify(ex, leaving) is not null)
        {
            Stale = true;
        }
        catch (Exception) when (leaving.IsCancellationRequested)
        {
            // The page was left while reading; a cancelled query ends in more than one kind of exception.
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
            while (await timer.WaitForNextTickAsync(leaving))
            {
                await RefreshAsync();
                if (!leaving.IsCancellationRequested)
                {
                    StateHasChanged();
                }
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
