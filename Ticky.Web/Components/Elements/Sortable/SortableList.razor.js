// Lists with a gate (see SortableGate) aren't rendered from when an item is dragged until the user hasn't held one for
// this long.
const QUIET_MS = 1000;

// How long the server has to render, during which nothing can be picked up, before it's given up on.
const RENDER_LIMIT_MS = 3000;

const GATED_LISTS = '[data-order]';
const GATED_ITEMS = `${GATED_LISTS} > *`;

let listening = false;
let held = false;
let unrendered = false;
let rendering = false;
let lastHeld = 0;
let renderTimeout;
let delayedPress = null;

const observer = new MutationObserver(arrange);

function listen(pressEvent) {
    if (listening)
        return;

    listening = true;
    window.addEventListener(pressEvent, onPress, true);
    window.addEventListener('pointerup', onRelease, true);
    window.addEventListener('pointercancel', onRelease, true);
}

function onPress(event) {
    const item = event.target.closest?.(GATED_ITEMS);

    if (event.button !== 0 || !item)
        return;

    if (!rendering) {
        held = true;
        // Sortable doesn't pick up an item that's still animating to where it was just dropped.
        item.animated = false;
        return;
    }

    // The element under the pointer is about to be replaced. Press on the new one once it's there.
    event.stopImmediatePropagation();
    delayedPress = event;
}

function onRelease() {
    if (held)
        lastHeld = Date.now();

    held = false;
    delayedPress = null;
    document.body.classList.remove('sorting');
}

function endRendering() {
    clearTimeout(renderTimeout);
    rendering = false;

    const press = delayedPress;
    delayedPress = null;

    if (press)
        document.elementFromPoint(press.clientX, press.clientY)?.dispatchEvent(new press.constructor(press.type, press));
}

/** Waits until the user isn't dragging. Nothing can be picked up from then on until settle. */
export async function whenIdle() {
    while (held || Date.now() - lastHeld < QUIET_MS)
        await new Promise(resolve => setTimeout(resolve, 50));

    rendering = true;
    renderTimeout = setTimeout(endRendering, RENDER_LIMIT_MS);
}

/** The server rendered every drop so far, or refused it, which leaves nothing to render. */
export function settle() {
    unrendered = false;
    arrange();
    endRendering();
}

// Sortable moves elements without Blazor knowing, so Blazor can insert or move others to the wrong place, and can't
// move back one whose drop was refused. This puts the elements where the server last rendered them.
function arrange() {
    if (held || (unrendered && !rendering))
        return;

    const lists = Array.from(document.querySelectorAll(GATED_LISTS));
    const elements = new Map();

    for (const element of lists.flatMap(list => Array.from(list.children)))
        if (!elements.has(element.id))
            elements.set(element.id, element);

    for (const list of lists) {
        let previous = null;

        for (const id of list.dataset.order.split(',')) {
            const element = elements.get(id);

            if (!element)
                continue;

            elements.delete(id);

            if (element.parentNode !== list || element.previousElementSibling !== previous)
                list.insertBefore(element, previous ? previous.nextSibling : list.firstChild);

            previous = element;
        }
    }

    // Not what was just done here, which could go on forever.
    observer.takeRecords();
}

export function init(id, group, pull, put, sort, handle, filter, component, forceFallback, direction, animation, gated) {
    const DEBUG_MODE = false;

    if (DEBUG_MODE) {
        console.log("Init for Id:", id);
    }

    let htmlElement = document.getElementById(id);

    if (!htmlElement) {
        if (DEBUG_MODE) console.warn("Sortable init: element with id '" + id + "' not found. Aborting init.");
        return;
    }

    var sortable = new Sortable(htmlElement, {
        animation: animation,
        delayOnTouchOnly: true,
        delay: 200,
        group: {
            name: group,
            pull: pull || true,
            put: put
        },
        filter: filter || undefined,
        sort: sort,
        forceFallback: forceFallback,
        handle: handle || undefined,
        direction: direction,
        onStart: () => {
            if (!gated)
                return;

            document.body.classList.add('sorting');
            component.invokeMethodAsync('OnStartJS');
        },
        onUpdate: (event) => {
            let customChildNodes = Array.from(event.to.childNodes).filter(node => node.tagName === 'DIV');

            if (customChildNodes.length === 1) {
                if (DEBUG_MODE)
                    console.log('ignoring move because moved into the same place')
                return
            }

            let movedCard = event.item
            let movedCardId = movedCard.id

            let cardBelow = customChildNodes[event.newIndex + 1]
            let cardBelowId = null

            if (cardBelow)
                cardBelowId = cardBelow.id

            if (DEBUG_MODE) {
                console.log(event)
                console.log("onUpdate item:");
                console.log(event.item);
                console.log('event from: ', event.from)
                console.log('event to: ', event.to)
                console.log('event oldIndex: ', event.oldIndex)
                console.log('event newIndex: ', event.newIndex)
                console.log('event to childNodes: ', customChildNodes)
                console.log('movedCard: ', movedCard)
                console.log('insert before: ', cardBelow)
                console.log('movedCardId: ', movedCardId)
                console.log('insert before Id: ', cardBelowId)
            }

            if (gated)
                unrendered = true;

            component.invokeMethodAsync('OnUpdateJS', movedCardId, cardBelowId, event.from.id);
        },
        onRemove: (event) => {
            let customFromChildNodes = Array.from(event.from.childNodes).filter(node => node.tagName === 'DIV');
            let customToChildNodes = Array.from(event.to.childNodes).filter(node => node.tagName === 'DIV');

            let movedCard = customToChildNodes[event.newIndex]
            let cardBelow = customToChildNodes[event.newIndex + 1]
            let cardBelowId = null
            let movedCardId = movedCard.id

            if (cardBelow)
                cardBelowId = cardBelow.id

            if (DEBUG_MODE) {
                console.log(event)
                console.log("onRemove item:");
                console.log(event.item);
                console.log('event from: ', event.from)
                console.log('event to: ', event.to)
                console.log('event oldIndex: ', event.oldIndex)
                console.log('event newIndex: ', event.newIndex)
                console.log('event to childNodes: ', customToChildNodes)
                console.log('moved card: ', movedCard)
                console.log('card below inserted: ', cardBelow)
                console.log('moved card ID: ', movedCardId)
                console.log('card below inserted ID: ', cardBelowId)
            }

            if (event.to.dataset.maxItems != 0 && customToChildNodes.length-1 >= event.to.dataset.maxItems) {
                event.item.remove();

                event.from.insertBefore(event.item, customFromChildNodes[event.oldIndex]);
                component.invokeMethodAsync('OnExceededLimitJS');
                return;
            }

            if (gated)
                unrendered = true;

            component.invokeMethodAsync('OnRemoveJS', movedCardId, cardBelowId, event.from.id, event.to.id, event.originalEvent.clientX / event.originalEvent.view.outerWidth, event.originalEvent.clientY / event.originalEvent.view.outerHeight);
        },
        onMove: (event) => {
            // This event fires continually as you drag.
            // You typically wouldn't do DOM manipulation here.
            // It's useful for preventing drops, etc.
            // If you return false, the item cannot be dropped at that position.
            // return !event.related.classList.contains('no-drop');
            return true; // Allow all moves by default
        }
    });

    if (gated) {
        // It listens to one or the other, depending on the browser.
        listen(sortable.options.supportPointer ? 'pointerdown' : 'mousedown');
        observer.observe(htmlElement, { childList: true, attributeFilter: ['data-order'] });
    }
}
