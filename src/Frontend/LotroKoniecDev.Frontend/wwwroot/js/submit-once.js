// A form marked data-submit-once is sent once per page view, and its button shows that the work is in progress
// (#1952). It lives in a file because the CSP sends script-src 'self', which blocks an inline script (#670).
// Without this file a second click sends the form again, and the server has to cope with that. The sign-in server has
// a script of its own for its pages.
(function () {
    // The state is an attribute and not a variable: when Blazor draws the same page again, it takes the attribute
    // away together with the button's words, so a form that looks ready is ready.
    var sentMark = 'data-sent';

    function markSent(form, button) {
        form.setAttribute(sentMark, '');
        if (!button || !button.dataset.busyLabel) { return; }
        button.dataset.idleLabel = button.textContent;
        button.textContent = button.dataset.busyLabel;
        // Not `disabled`: the browser leaves the value of a disabled button out of the posted data.
        button.classList.add('is-disabled');
    }

    function release(form) {
        form.removeAttribute(sentMark);
        form.querySelectorAll('[data-idle-label]').forEach(function (button) {
            button.textContent = button.dataset.idleLabel;
            button.classList.remove('is-disabled');
            delete button.dataset.idleLabel;
        });
    }

    // One listener on the document: Blazor replaces the forms when it changes pages in place.
    document.addEventListener('submit', function (event) {
        var form = event.target;
        if (!form.hasAttribute('data-submit-once')) { return; }
        if (form.hasAttribute(sentMark)) {
            event.preventDefault();
            return;
        }
        markSent(form, event.submitter);
    });

    // Back can bring this page from the browser's cache as it was left, although no request is running any more.
    window.addEventListener('pageshow', function (event) {
        if (event.persisted) { document.querySelectorAll('form[' + sentMark + ']').forEach(release); }
    });
})();
