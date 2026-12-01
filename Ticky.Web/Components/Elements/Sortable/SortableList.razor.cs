using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Ticky.Web.Components.Elements.Sortable
{
    public partial class SortableList<T>
    {
        private DotNetObjectReference<SortableList<T>>? selfReference;

        [Parameter]
        public int Animation { get; set; } = 200;

        [Parameter]
        public string? Filter { get; set; }

        [Parameter]
        public bool ForceFallback { get; set; } = true;

        [Parameter]
        public string Group { get; set; } = Guid.NewGuid().ToString();

        [Parameter]
        public string? Handle { get; set; }

        [Parameter]
        public string Id { get; set; } = Guid.NewGuid().ToString();

        [Parameter]
        public int MaxItems { get; set; }

        [Parameter]
        [AllowNull]
        public IList<T> Items { get; set; }

        /// <summary>Holds back this list's renders while the user is dragging. Needs <see cref="ItemId"/>.</summary>
        [Parameter]
        public SortableGate? Gate { get; set; }

        /// <summary>The id an item's element has, for putting elements in the order of the items.</summary>
        [Parameter]
        public Func<T, object>? ItemId { get; set; }

        [Parameter]
        public EventCallback<(
            string movedItemId,
            string? targetItemId,
            string oldColumnId,
            string newColumnId,
            double x,
            double y
        )> OnRemove { get; set; }

        [Parameter]
        public EventCallback<(
            string movedItemId,
            string? targetItemId,
            string columnId
        )> OnUpdate { get; set; }

        [Parameter]
        public EventCallback OnExceededLimit { get; set; }

        [Parameter]
        public string? Pull { get; set; }

        [Parameter]
        public bool Put { get; set; } = true;

        [Parameter]
        public bool Sort { get; set; } = true;

        [Parameter]
        public string? Class { get; set; }

        [Parameter]
        public string? Style { get; set; }

        [Parameter]
        public string Direction { get; set; } = "vertical";

        [Parameter]
        public RenderFragment<T>? SortableItemTemplate { get; set; }

        private string? Order =>
            ItemId is null || Items is null ? null : string.Join(',', Items.Select(ItemId));

        protected override bool ShouldRender() => Gate is not { Closed: true };

        public void Dispose() => selfReference?.Dispose();

        [JSInvokable]
        public async Task OnStartJS()
        {
            if (Gate is not null)
                await Gate.HoldAsync();
        }

        [JSInvokable]
        public async Task OnRemoveJS(
            string movedItemId,
            string? targetItemId,
            string fromId,
            string toId,
            double x,
            double y
        )
        {
            var reopening = Gate?.HoldAsync() ?? Task.CompletedTask;
            await OnRemove.InvokeAsync((movedItemId, targetItemId, fromId, toId, x, y));
            await reopening;
        }

        [JSInvokable]
        public async Task OnUpdateJS(string movedItemId, string? targetItemId, string fromId)
        {
            var reopening = Gate?.HoldAsync() ?? Task.CompletedTask;
            await OnUpdate.InvokeAsync((movedItemId, targetItemId, fromId));
            await reopening;
        }

        [JSInvokable]
        public async Task OnExceededLimitJS() => await OnExceededLimit.InvokeAsync();

        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (firstRender)
            {
                selfReference = DotNetObjectReference.Create(this);
                try
                {
                    var module = await JS.InvokeAsync<IJSObjectReference>(
                        "import",
                        SortableGate.MODULE
                    );

                    await module.InvokeAsync<string>(
                        "init",
                        Id,
                        Group,
                        Pull,
                        Put,
                        Sort,
                        Handle,
                        Filter,
                        selfReference,
                        ForceFallback,
                        Direction,
                        Animation,
                        Gate is not null
                    );
                }
                catch (JSException ex)
                {
                    Console.WriteLine($"Sortable init skipped for Id={Id}: {ex.Message}");
                }
            }
        }
    }
}
