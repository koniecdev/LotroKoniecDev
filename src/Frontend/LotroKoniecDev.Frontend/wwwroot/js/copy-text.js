// The copy buttons of the translation list (#1683). It lives in a file because the CSP sends
// script-src 'self', which blocks an inline script (#670). The server draws every button hidden, and only
// this file shows them, so a page without it has no dead icon.
(function () {
    var copiedLabel = 'Skopiowano';
    var refusedLabel = 'Nie udało się skopiować';
    var labelTime = 2000;
    var note = null;
    var timers = [];

    if (!navigator.clipboard || !('adoptedStyleSheets' in document)) { return; }

    // The region is gone when the reader has left the list before the browser answered.
    function announce(text) {
        var region = document.querySelector('[data-copy-text-status]');
        if (region) { region.textContent = text; }
    }

    // Above the icon, with the right edges in line. On a phone the icon can stand near the left edge of the
    // screen, and the label is wider than that.
    function placeLabel() {
        if (!note) { return; }
        var icon = note.parentElement.getBoundingClientRect();
        var box = note.getBoundingClientRect();
        note.style.left = Math.max(8, icon.right - box.width) + 'px';
        note.style.top = icon.top - box.height - 4 + 'px';
    }

    function clearLabel() {
        timers.forEach(clearTimeout);
        if (note) { note.remove(); }
        note = null;
        announce('');
    }

    function showLabel(button, label) {
        clearLabel();
        note = document.createElement('span');
        note.className = 'copy-text-note';
        note.textContent = label;
        button.appendChild(note);
        placeLabel();
        timers = [
            // Later than the clearing on the click: a screen reader can skip the same words when the region
            // was empty for a few milliseconds only.
            setTimeout(function () { announce(label); }, 100),
            setTimeout(clearLabel, labelTime)
        ];
    }

    // One listener on the document: Blazor replaces the rows on every page of the list.
    document.addEventListener('click', function (event) {
        var button = event.target.closest('[data-copy-text]');
        if (!button) { return; }
        clearLabel();
        // textContent, not innerText: innerText would lose the spaces the page does not show.
        navigator.clipboard.writeText(button.parentElement.querySelector('[data-copy-source]').textContent).then(
            function () { showLabel(button, copiedLabel); },
            function () { showLabel(button, refusedLabel); });
    });

    // The label is fixed on the screen, so it has to follow its icon. A table's own scroll does not bubble.
    document.addEventListener('scroll', placeLabel, true);
    window.addEventListener('resize', placeLabel);

    // A rule instead of removing `hidden` from each button: Blazor draws new hidden buttons on every page,
    // and an error in a listener of its page update would stop that update.
    var sheet = new CSSStyleSheet();
    sheet.replaceSync('[data-copy-text][hidden] { display: inline-flex; }');
    document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
})();
