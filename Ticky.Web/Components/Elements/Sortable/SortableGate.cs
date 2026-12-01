using Microsoft.JSInterop;

namespace Ticky.Web.Components.Elements.Sortable
{
    /// <summary>
    /// Holds back the lists sharing it while the user is dragging. The browser already shows a drop, and rendering it
    /// replaces the dropped item's element, which may be in the user's hand again by then.
    /// </summary>
    /// <param name="js">The page's JavaScript runtime.</param>
    /// <param name="render">Renders every list sharing this gate, all at once.</param>
    public sealed class SortableGate(IJSRuntime js, Action render)
    {
        public const string MODULE = "../Components/Elements/Sortable/SortableList.razor.js";

        public bool Closed { get; private set; }

        /// <summary>Closes the gate until the user is done dragging, then renders the lists.</summary>
        public async Task HoldAsync()
        {
            // Whoever closed it waits for this drag as well.
            if (Closed)
                return;

            Closed = true;
            IJSObjectReference? module = null;

            try
            {
                module = await js.InvokeAsync<IJSObjectReference>("import", MODULE);
                // However long the user holds an item for.
                await module.InvokeVoidAsync("whenIdle", Timeout.InfiniteTimeSpan);
            }
            catch (Exception ex) when (IsUnavailable(ex)) { }

            Closed = false;
            render();

            if (module is null)
                return;

            try
            {
                await module.InvokeVoidAsync("settle");
                await module.DisposeAsync();
            }
            catch (Exception ex) when (IsUnavailable(ex)) { }
        }

        private static bool IsUnavailable(Exception ex) =>
            ex is JSException or JSDisconnectedException or OperationCanceledException;
    }
}
