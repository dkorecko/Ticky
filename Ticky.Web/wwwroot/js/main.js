const OPEN_OFFSET = 8;
// Below Tailwind's `sm` breakpoint, dropdowns marked data-sheet open as a sheet along the bottom of the screen.
const SHEET_MAX_SCREEN_WIDTH = 640;
// Space a sheet leaves above itself, so the page behind stays in sight.
const SHEET_TOP_GAP = 48;

// Resolves once the dropdown is on screen (true), or when it was closed again before that (false).
function positionDropdown(dropdownElement, left, top, width = null) {
    const cssPositioned = dropdownElement.dataset.cssPositioned === 'true';
    const sheet = dropdownElement.dataset.sheet === 'true' && document.documentElement.clientWidth < SHEET_MAX_SCREEN_WIDTH;

    dropdownElement.classList.toggle('dropdown-sheet', sheet);
    dropdownElement.classList.remove('hidden');
    dropdownElement.style.visibility = 'hidden';
    if (width !== null) {
        dropdownElement.style.width = width + 'px';
    }

    if (sheet) {
        dropdownElement.style.left = '';
        dropdownElement.style.maxWidth = '';
    } else if (!cssPositioned) {
        // Measure it at the top left first. Placed near the right edge, it would be squeezed into the space left there
        // and keep that narrow width after being moved back on screen.
        dropdownElement.style.left = '0px';
        dropdownElement.style.top = '0px';
        dropdownElement.style.maxWidth = '';
        dropdownElement.style.maxHeight = '';
    }

    return new Promise(resolve => requestAnimationFrame(() => {
        requestAnimationFrame(() => {
            // Closed again before these frames ran (e.g. a quick tap outside): leave it closed.
            if (openDropdown !== dropdownElement) {
                resolve(false);
                return;
            }

            if (sheet) {
                placeSheet(dropdownElement);
                followViewportWithSheet(dropdownElement);
            } else if (!cssPositioned) {
                let x = left;
                let y = top;

                if (document.documentElement.clientWidth > 0 && document.documentElement.clientHeight > 0) {
                    // Use layout size, not getBoundingClientRect, so the entry animation's translate doesn't skew the math.
                    const width = dropdownElement.offsetWidth;
                    const height = dropdownElement.offsetHeight;
                    const availableWidth = document.documentElement.clientWidth - OPEN_OFFSET;
                    const availableHeight = document.documentElement.clientHeight - OPEN_OFFSET;

                    if (x + width > availableWidth) {
                        if (availableWidth - OPEN_OFFSET > width) {
                            x = availableWidth - width;
                        } else {
                            x = OPEN_OFFSET;
                            dropdownElement.style.maxWidth = (availableWidth - OPEN_OFFSET) + 'px';
                        }
                    }
                    if (y + height > availableHeight) {
                        if (availableHeight - OPEN_OFFSET > height) {
                            y = availableHeight - height;
                        } else {
                            y = OPEN_OFFSET;
                            dropdownElement.style.maxHeight = (availableHeight - OPEN_OFFSET) + 'px';
                        }
                    }
                }

                dropdownElement.style.left = x + 'px';
                dropdownElement.style.top = y + 'px';
            } else if (cssPositioned && document.documentElement.clientHeight > 0) {
                // CSS decides where it opens, so only cap the height to keep the bottom on screen; the box scrolls.
                dropdownElement.style.maxHeight = '';
                const translateY = new DOMMatrixReadOnly(getComputedStyle(dropdownElement).transform).m42;
                const top = dropdownElement.getBoundingClientRect().top - translateY;
                const availableHeight = document.documentElement.clientHeight - top - OPEN_OFFSET;
                if (dropdownElement.offsetHeight > availableHeight) {
                    dropdownElement.style.maxHeight = Math.max(availableHeight, 160) + 'px';
                }
            }
            dropdownElement.style.visibility = 'visible';
            void dropdownElement.offsetWidth;
            dropdownElement.classList.add('dropdown-animate-in');
            resolve(true);
        });
    }));
}

// Puts the sheet's bottom edge on the bottom of the visible screen, so it sits just above the on-screen keyboard.
function placeSheet(sheetElement) {
    const viewport = window.visualViewport;
    const viewTop = viewport ? viewport.offsetTop : 0;
    const viewHeight = viewport ? viewport.height : document.documentElement.clientHeight;

    // Never taller than the visible area, or its top (with the close button) would end up off screen.
    sheetElement.style.maxHeight = Math.min(viewHeight, Math.max(viewHeight - SHEET_TOP_GAP, 160)) + 'px';
    sheetElement.style.top = (viewTop + viewHeight - sheetElement.offsetHeight) + 'px';
}

let stopFollowingViewport = null;

// While a sheet is open, keep it in place when the keyboard opens or closes and when its content changes size.
function followViewportWithSheet(sheetElement) {
    stopFollowingViewportWithSheet();

    const place = () => placeSheet(sheetElement);
    const resizeObserver = new ResizeObserver(place);
    resizeObserver.observe(sheetElement, { box: 'border-box' });
    window.visualViewport?.addEventListener('resize', place);
    window.visualViewport?.addEventListener('scroll', place);

    stopFollowingViewport = () => {
        resizeObserver.disconnect();
        window.visualViewport?.removeEventListener('resize', place);
        window.visualViewport?.removeEventListener('scroll', place);
    };
}

function stopFollowingViewportWithSheet() {
    if (stopFollowingViewport) {
        stopFollowingViewport();
        stopFollowingViewport = null;
    }
}

let openDropdown = null
let lastClosedX = null
let lastClosedY = null
let lastClickTarget = null
let lastOpenedFromTrigger = null
// A field that closeDropdowns gave focus back to: that focus must not open its results again.
let refocusedField = null
let isPreviousDropdownClosingAnimComplete = true

function triggerConfetti(x, y) {
    if (typeof confetti === 'undefined') {
        console.warn('Confetti library not loaded. Skipping confetti trigger.')
        return
    }
    confetti({
        particleCount: 200,
        angle: 20 + (Math.random()*170),
        spread: 70,
        origin: { y: y, x: x },
        disableForReducedMotion: true
    });
}

// Enter in a field marked data-enter-submits submits it (handled in .NET), so it mustn't also type a line break: that
// arrives as a separate input event, after the form has already been cleared, and would put the text back.
document.addEventListener('keydown', (event) => {
    if (event.key === 'Enter' && !event.isComposing && event.target.closest?.('[data-enter-submits]'))
        event.preventDefault();
});

document.addEventListener('mouseup', (event) => {
    if (openDropdown) {
        if (openDropdown.contains(event.target))
            return

        //console.log('event mouseUp elsewhere')
        lastClosedX = event.clientX
        lastClosedY = event.clientY

        // A click on what opened it closes it for good, rather than closing and reopening it. The click usually lands on
        // something inside the trigger, such as the priority pill in its button.
        if (lastOpenedFromTrigger?.contains(event.target)) {
            // A field such as the search box keeps its results open while you click about in it.
            if (lastOpenedFromTrigger.hasAttribute('data-keeps-dropdown-open'))
                return

            lastClickTarget = lastOpenedFromTrigger
            //console.log('settign lastClickTarget')
        }

        closeDropdowns()

        setTimeout(resetLastClosed, 500)
    }
})

// Escape closes the open menu or popup, whether or not anything in it has focus (most menus and pickers have nothing
// focusable), and goes no further: a dialog under it stays open for the next Escape, which closeDropdowns gives focus
// to. Listening in the capture phase on window runs this before Blazor's handlers, which are on the document.
window.addEventListener('keydown', (event) => {
    if (event.key !== 'Escape' || event.isComposing || !openDropdown)
        return

    event.stopPropagation()
    event.preventDefault()
    closeDropdowns()
}, true)

// In an open menu (role=menu), the arrow keys, Home and End move between its items, as screen readers announce a menu
// to work. Tab still moves through them too.
document.addEventListener('keydown', (event) => {
    if (!openDropdown || event.isComposing || !openDropdown.contains(document.activeElement))
        return

    const menu = openDropdown.querySelector('[role=menu]')
    if (!menu)
        return

    const items = Array.from(menu.querySelectorAll('[role=menuitem]:not([disabled])'))
    const index = items.indexOf(document.activeElement)
    let next
    switch (event.key) {
        case 'ArrowDown': next = items[(index + 1) % items.length]; break
        case 'ArrowUp': next = items[(index - 1 + items.length) % items.length]; break
        case 'Home': next = items[0]; break
        case 'End': next = items[items.length - 1]; break
        default: return
    }

    event.preventDefault()
    next?.focus()
})

// ArrowDown or ArrowUp on a menu's trigger opens the menu at its first or last item, or moves into it if it is open.
// Dropdown.razor puts the menu right after its trigger.
document.addEventListener('keydown', (event) => {
    if ((event.key !== 'ArrowDown' && event.key !== 'ArrowUp') || event.isComposing || event.altKey || event.ctrlKey || event.metaKey)
        return

    const trigger = event.target.closest?.('.dropdown-trigger')
    const dropdownElement = trigger?.nextElementSibling
    if (!dropdownElement?.querySelector('[role=menu]'))
        return

    event.preventDefault()
    const toLast = event.key === 'ArrowUp'

    if (openDropdown === dropdownElement)
        focusMenuItem(dropdownElement, toLast)
    else
        onDropdownTriggerKeyed(dropdownElement, trigger, toLast)
})

// Focus leaving an open menu for anything but its trigger (Tab past its last item, say) closes it, as a click elsewhere
// does. Popups and search results stay as they are: their fields can sit apart from them.
document.addEventListener('focusin', (event) => {
    if (!openDropdown || !openDropdown.querySelector('[role=menu]'))
        return

    if (openDropdown.contains(event.target) || lastOpenedFromTrigger?.contains(event.target))
        return

    closeDropdowns()
})

function resetLastClosed() {
    lastClosedX = null
    lastClosedY = null
    lastClickTarget = null
    //console.log('reset lastClosed')
}

function closeDropdowns() {
    if (!openDropdown)
        return

    //console.log('closing dropdown')

    let targetDropdown = openDropdown
    const trigger = lastOpenedFromTrigger
    stopFollowingViewportWithSheet()
    isPreviousDropdownClosingAnimComplete = false
    targetDropdown.classList.remove('dropdown-animate-in')

    setTimeout(() => {
        targetDropdown.classList.add('hidden');
        isPreviousDropdownClosingAnimComplete = true
        //console.log('hidden')
    }, 100);

    openDropdown = null
    lastOpenedFromTrigger = null

    // Focus inside would drop to the page once the popup hides, e.g. when it closes after a save, and for a popup opened
    // in a dialog it may be there already (picking an option or its X takes it out of the field). Give it back to what
    // opened the popup or, if that can't take focus, to the dialog it is in, so the next Escape closes that.
    const focused = document.activeElement
    if (targetDropdown.contains(focused) || (focused === document.body && trigger?.closest('[role=dialog]'))) {
        if (trigger?.hasAttribute('data-keeps-dropdown-open'))
            refocusedField = trigger
        trigger?.focus({ preventScroll: true })

        if (document.activeElement !== trigger)
            trigger?.closest('[role=dialog]')?.focus({ preventScroll: true })
    }
}

// Both resolve to whether the dropdown opened, once it is on screen: what goes in it (focus) can wait for that.
function openDropDownOnElementId(dropdownElement, triggerElementId) {
    // The same id can exist twice (desktop + mobile layouts); anchor to the one that is actually visible.
    const candidates = Array.from(document.querySelectorAll('[id="' + CSS.escape(triggerElementId) + '"]'));
    const trigger = candidates.find(el => el.getClientRects().length > 0) || candidates[0] || null;
    return openDropDownOnElementPosition(dropdownElement, trigger);
}

function openDropDownOnElementPosition(dropdownElement, triggerElement, matchTriggerWidth = false) {
    if (!dropdownElement || !triggerElement)
        return Promise.resolve(false);

    //console.log('dropdownElement')
    //console.log(dropdownElement)

    //console.log('triggerElement')
    //console.log(triggerElement)

    if (triggerElement === lastClickTarget) {
        closeDropdowns();
        resetLastClosed();
        //console.log('matches lastClickTarget')
        return Promise.resolve(false);
    }

    lastOpenedFromTrigger = triggerElement;
    //console.log('lastOpened ')
    //console.log(lastOpenedFromTrigger)

    return new Promise(resolve => setTimeout(() => {
        const clientRect = triggerElement.getBoundingClientRect();
        if (matchTriggerWidth) {
            dropdownElement.style.width = clientRect.width + 'px';
            dropdownElement.style.minWidth = '0';
        }
        const shown = positionDropdown(dropdownElement, clientRect.left, clientRect.top + clientRect.height);
        openDropdown = dropdownElement;
        isPreviousDropdownClosingAnimComplete = true;
        shown.then(resolve);
    }, isPreviousDropdownClosingAnimComplete ? 0 : 100))
}

function onDropdownTriggerClicked(clientX, clientY, dropdownElement, triggerElement = null) {
    if (!dropdownElement)
        return

    if (lastClosedX == clientX && lastClosedY == clientY) {
        closeDropdowns()
        resetLastClosed()
        //console.log('dropdwonTriggerclicked reset')
        return
    }

    positionDropdown(dropdownElement, clientX + OPEN_OFFSET, clientY + OPEN_OFFSET);
    openDropdown = dropdownElement;
    lastOpenedFromTrigger = triggerElement;
}

// Results under a field, such as the search box: shown when it gets focus, is clicked or typed in, and never toggled
// closed by those (Escape or a click elsewhere closes them). The field needs data-keeps-dropdown-open. Focus that
// comes back to the field when its results close (Escape on a result, or picking one) leaves them closed.
function openDropDownUnderField(dropdownElement, fieldElement, onFocus = false) {
    if (onFocus && refocusedField === fieldElement) {
        refocusedField = null
        return Promise.resolve(false)
    }
    refocusedField = null

    if (!dropdownElement || !fieldElement || openDropdown === dropdownElement || lastOpenedFromTrigger === fieldElement)
        return Promise.resolve(true)

    closeDropdowns()
    return openDropDownOnElementPosition(dropdownElement, fieldElement, true)
}

// Enter or Space on a menu's trigger: there's no pointer to open at, so the menu opens under the trigger, and focus goes
// to its first item (its last for ArrowUp) so Tab and Escape work from there. Pressed again while the menu is open, it
// closes the menu.
async function onDropdownTriggerKeyed(dropdownElement, triggerElement, toLast = false) {
    if (!dropdownElement || !triggerElement)
        return

    if (openDropdown === dropdownElement) {
        closeDropdowns()
        return
    }

    closeDropdowns()

    // Focus is only taken into the menu if it is still on the trigger: opening can wait for a closing menu to finish,
    // and the user may have moved on meanwhile.
    if (await openDropDownOnElementPosition(dropdownElement, triggerElement) && document.activeElement === triggerElement)
        focusMenuItem(dropdownElement, toLast)
}

function focusMenuItem(dropdownElement, toLast) {
    const items = dropdownElement.querySelectorAll('[role=menuitem]:not([disabled])')
    items[toLast ? items.length - 1 : 0]?.focus({ preventScroll: true })
}

// A control removed while it has focus, such as a deadline's remove button once the deadline is gone, drops focus to
// the page, out of the dialog it was in, where Escape and Tab no longer reach the dialog. Focus moves instead to the
// first control left in the nearest part of the dialog still there, e.g. the deadline's edit button in the same row.
const FOCUSABLE = 'button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), a[href], [tabindex]:not([tabindex="-1"])'

// The focused control in a dialog, with its ancestors up to the dialog, nearest first: once it is removed, the part of
// the page above it can't be found from it any more.
let focusedInDialog = null

document.addEventListener('focusin', (event) => {
    const dialog = event.target.closest?.('[role=dialog]')
    if (!dialog) {
        focusedInDialog = null
        return
    }

    const ancestors = []
    for (let element = event.target.parentElement; element && element !== dialog; element = element.parentElement)
        ancestors.push(element)
    ancestors.push(dialog)
    focusedInDialog = { element: event.target, ancestors }
})

new MutationObserver(() => {
    if (!focusedInDialog || focusedInDialog.element.isConnected || document.activeElement !== document.body)
        return

    const { ancestors } = focusedInDialog
    focusedInDialog = null

    // A dialog that closed (DevityDialog marks it data-active=False) leaves nothing to keep focus in; it gives focus back
    // itself.
    const dialog = ancestors[ancestors.length - 1]
    if (!dialog.isConnected || dialog.dataset.active === 'False' || !dialog.getClientRects().length)
        return

    // The nearest part still there that holds a control: one left empty, such as the list of linked cards after the last
    // is removed, passes on to the part around it, with the Link button.
    for (const place of ancestors) {
        if (!place.isConnected)
            continue

        const control = Array.from(place.querySelectorAll(FOCUSABLE)).find(element => element.getClientRects().length > 0)
        if (control) {
            control.focus({ preventScroll: true })
            return
        }
    }

    dialog.focus({ preventScroll: true })
}).observe(document.documentElement, { childList: true, subtree: true })

async function copyText(text) {
    
    if (navigator.clipboard && window.isSecureContext) {
        await navigator.clipboard.writeText(text);
        return true;
    }

    
    try {
        const textArea = document.createElement("textarea");
        textArea.value = text;

        textArea.style.position = "absolute";
        textArea.style.left = "-9999px";
        textArea.style.top = "0";

        document.body.appendChild(textArea);

        textArea.focus();
        textArea.select();

        const success = document.execCommand('copy');

        document.body.removeChild(textArea);

        if (!success) {
            console.error('Copy command failed for both methods.');
            return false;
        }
    } catch (err) {
        console.error('Fallback copy operation failed:', err);
        return false;
    }
}


let pasteHandler = null;
let pasteDotNetRef = null;

function attachCardPasteHandler(dotNetReference, targetCardId, antiforgeryHeaderName, antiforgeryToken) {
    detachCardPasteHandler();
    pasteDotNetRef = dotNetReference;

    pasteHandler = function (e) {
        const clipboardItems = e.clipboardData && e.clipboardData.items ? e.clipboardData.items : null;

        if (!clipboardItems) 
            return;

        // Pasted into the comment box: the files go with the comment, so they're handed to the dialog as streams
        // rather than uploaded to the card.
        const intoComment = e.target instanceof Element && e.target.closest('[data-comment-input]') !== null;

        for (let i = 0; i < clipboardItems.length; i++) {
            const item = clipboardItems[i];

            const file = typeof item.getAsFile === 'function' ? item.getAsFile() : null;
            if (!file) continue;

            if (intoComment) {
                if (pasteDotNetRef)
                    pasteDotNetRef.invokeMethodAsync('OnFilePastedIntoComment', file.name, file.size, DotNet.createJSStreamReference(file));
                continue;
            }

            const formData = new FormData();
            formData.append('file', file, file.name);
            formData.append('cardId', targetCardId);

            const headers = {};
            if (antiforgeryHeaderName && antiforgeryToken)
                headers[antiforgeryHeaderName] = antiforgeryToken;

            fetch('/api/attachments/upload', {
                method: 'POST',
                headers: headers,
                body: formData,
                credentials: 'same-origin'
            }).then(response => {
                if (!response.ok) {
                    throw new Error(response.status);
                }
                if (pasteDotNetRef) pasteDotNetRef.invokeMethodAsync('OnPastedUploadFinished');
            }).catch(() => {
                if (pasteDotNetRef) pasteDotNetRef.invokeMethodAsync('OnPastedUploadFailed');
            });
        }
    };

    window.addEventListener('paste', pasteHandler);
}

function detachCardPasteHandler() {
    if (pasteHandler) window.removeEventListener('paste', pasteHandler);
    pasteHandler = null;
    pasteDotNetRef = null;
}

// FoldableText: tells the component whether its folded (line-clamped) text overflows, now, whenever the element's size
// changes (other width, fonts loaded) and when it's folded again, so it shows "Show more" only when something is hidden.
const foldedTextChecks = new WeakMap();

function observeFoldedText(element, dotNetReference) {
    if (!element)
        return;

    let state = foldedTextChecks.get(element);
    if (!state) {
        // The component starts out with no overflow, so text that fits doesn't need to tell it.
        state = { overflows: false, sending: false, stopped: false };
        state.check = () => {
            // One update at a time: checks while one is on its way are skipped, and it checks again when it lands.
            // Unfolded text isn't clamped, so it can't tell; keep the last answer until it's folded again.
            if (state.stopped || state.sending || element.dataset.folded !== 'true')
                return;

            const overflows = element.scrollHeight > element.clientHeight + 1;
            if (overflows === state.overflows)
                return;

            // Remembered only once the component has it: after a failed call, the next size change sends it again.
            state.sending = true;
            dotNetReference.invokeMethodAsync('SetOverflows', overflows)
                .then(() => {
                    state.overflows = overflows;
                    state.sending = false;
                    state.check();
                })
                .catch(() => { state.sending = false; });
        };
        state.observer = new ResizeObserver(state.check);
        state.observer.observe(element);
        // Folding doesn't always change the size: text that got wider while unfolded can now fit in the clamp.
        state.foldObserver = new MutationObserver(state.check);
        state.foldObserver.observe(element, { attributes: true, attributeFilter: ['data-folded'] });
        foldedTextChecks.set(element, state);
    }

    state.check();
}

function unobserveFoldedText(element) {
    const state = element ? foldedTextChecks.get(element) : null;
    if (!state)
        return;

    // A call still on its way must not check again for a component that's gone.
    state.stopped = true;
    state.observer.disconnect();
    state.foldObserver.disconnect();
    foldedTextChecks.delete(element);
}

function getElementScrollTop(element) {
    try {
        if (!element) return null;
        return element.scrollTop;
    } catch (e) {
        return null;
    }
}

function setElementScrollTop(element, value) {
    try {
        if (!element) return;
        element.scrollTop = value;
    } catch (e) {
    }
}