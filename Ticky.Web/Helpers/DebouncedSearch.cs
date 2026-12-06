using Timer = System.Timers.Timer;

namespace Ticky.Web.Helpers;

/// <summary>
/// A search that runs once the term has stopped changing for a moment, for a component's search field. Results from a
/// lookup that finishes after the term changed again are dropped, so only the latest term's results ever show.
/// </summary>
public sealed class DebouncedSearch<TResult> : IDisposable
{
    private readonly Func<string?, Task<List<TResult>>> _search;
    private readonly Func<Exception, Task> _dispatchExceptionAsync;
    private readonly Action _changed;
    private readonly Timer _timer = new(Constants.Limits.DEBOUNCE_TIME_IN_MS) { AutoReset = false };
    private string? _term;

    /// <summary>Counts changes to the term, so a lookup that finishes after a newer one has started is ignored.</summary>
    private int _lookup;

    /// <param name="search">Looks up the results for a term.</param>
    /// <param name="invokeAsync">The component's <c>InvokeAsync</c>: the lookup runs on its renderer.</param>
    /// <param name="dispatchExceptionAsync">The component's <c>DispatchExceptionAsync</c>, which gets a failed lookup.</param>
    /// <param name="changed">The component's <c>StateHasChanged</c>, called when the results or the loading state change.</param>
    public DebouncedSearch(
        Func<string?, Task<List<TResult>>> search,
        Func<Func<Task>, Task> invokeAsync,
        Func<Exception, Task> dispatchExceptionAsync,
        Action changed
    )
    {
        _search = search;
        _dispatchExceptionAsync = dispatchExceptionAsync;
        _changed = changed;

        // The timer raises Elapsed off the renderer's thread, so the lookup goes through invokeAsync, and a failure
        // reaches the error UI rather than escaping unhandled and taking the server down.
        _timer.Elapsed += (_, _) => _ = invokeAsync(SearchAsync);
    }

    /// <summary>True from a change of the term until its results are in.</summary>
    public bool IsLoading { get; private set; }

    /// <summary>The latest term's results.</summary>
    public List<TResult> Results { get; private set; } = [];

    /// <summary>The term <see cref="Results"/> are for.</summary>
    public string? SearchedTerm { get; private set; }

    /// <summary>Sets the term, and looks it up once it hasn't changed for <see cref="Constants.Limits.DEBOUNCE_TIME_IN_MS"/>.</summary>
    public void Update(string? term)
    {
        _term = term;

        _timer.Stop();
        _timer.Start();

        // A lookup still running is for an older term now.
        _lookup++;
        IsLoading = true;
        _changed();
    }

    private async Task SearchAsync()
    {
        var lookup = _lookup;
        var term = _term;

        try
        {
            var results = await _search(term);

            if (lookup != _lookup)
                return;

            Results = results;
            SearchedTerm = term;
            IsLoading = false;
            _changed();
        }
        catch (Exception exception)
        {
            await _dispatchExceptionAsync(exception);
        }
    }

    public void Dispose() => _timer.Dispose();
}
