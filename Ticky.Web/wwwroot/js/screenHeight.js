function setViewportHeight() {
    document.documentElement.style.setProperty('--vvh', `${window.visualViewport.height * 0.01}px`);
}

// Scrolls the new card form fully into view, Create button included, inside its column and the board.
function revealNewCardForm(form) {
    form.scrollIntoView({ block: 'nearest', inline: 'nearest' });
}

// Set the height on initial load and when the keyboard appears/disappears. Here rather than in main.js, so it runs
// after --vvh has shrunk the app: a phone's keyboard opening for the new card form would otherwise leave the form's
// lower half, with its Create button, below the column's new bottom edge.
window.visualViewport.addEventListener('resize', () => {
    setViewportHeight();

    const form = document.activeElement?.closest?.('.new-card-form');
    if (form)
        revealNewCardForm(form);
});

// When the form opens, its field takes focus. That's enough to bring it into view with reduced motion; otherwise it
// is still growing out of the "New card" button then, and only once it has its full height is all of it in view.
document.addEventListener('focusin', event => {
    const form = event.target.closest?.('.new-card-form');
    if (form && !form.contains(event.relatedTarget))
        revealNewCardForm(form);
});

document.addEventListener('animationend', event => {
    if (event.animationName === 'new-card-expand' && event.target.matches('.new-card-form'))
        revealNewCardForm(event.target);
});

// Call it once on page load to set the initial value
setViewportHeight();
