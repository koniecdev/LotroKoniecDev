// The search box on the start page of the catalog (#1974): it hides the names that do not match and opens what has a
// match. It lives in a file because the CSP sends script-src 'self', which blocks an inline script (#670). Without this
// file every name is there and Enter still looks for quests.
(function () {
    // On what the search opened, so it closes only that and never what the reader opened. An attribute and not a
    // variable: when Blazor draws the page again, it takes the attribute away together with the state.
    var openedMark = 'data-search-opened';

    function fold(text) {
        return text.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().trim();
    }

    // Without "The" at the start, which the game writes before some zones only: "the shire" means the Shire. A phone
    // types a curly apostrophe, and the names of the game have the straight one.
    function typedText(box) {
        return fold(box.value).replace(/\u2019/g, "'").replace(/^the\s+/, '');
    }

    function hasName(row, text) {
        return fold(row.dataset.catalogName).indexOf(text) !== -1;
    }

    // The list writes a part with its zone: "Moria: The Great Delving". Only a typed colon asks for that, or the name
    // of a zone alone would match all its parts and open it.
    function hasPartName(zoneRow, part, text) {
        return hasName(part, text)
            || (text.indexOf(':') !== -1
                && fold(zoneRow.dataset.catalogName + ': ' + part.dataset.catalogName).indexOf(text) !== -1);
    }

    function close(details) {
        details.open = false;
        details.removeAttribute(openedMark);
    }

    function openWhen(details, hasMatch) {
        var isOpened = details.hasAttribute(openedMark);
        if (hasMatch && !details.open && !isOpened) {
            details.open = true;
            details.setAttribute(openedMark, '');
        } else if (!hasMatch && isOpened) {
            close(details);
        }
    }

    function restore() {
        document.querySelectorAll('details[' + openedMark + ']').forEach(close);
        document.querySelectorAll('[data-catalog-name], [data-catalog-range], [data-catalog-group]')
            .forEach(function (element) { element.hidden = false; });
    }

    // A zone with parts stays when one of its parts matches, and then only the parts that match stay in it. When the
    // zone's own name matches, all its parts stay.
    function filterRow(row, text) {
        var isMatch = hasName(row, text);
        var zone = row.querySelector('details');
        if (zone) {
            var parts = Array.from(zone.querySelectorAll('[data-catalog-name]'));
            var matching = parts.filter(function (part) { return hasPartName(row, part, text); });
            parts.forEach(function (part) { part.hidden = !isMatch && matching.indexOf(part) === -1; });
            openWhen(zone, matching.length > 0);
            isMatch = isMatch || matching.length > 0;
        }
        row.hidden = !isMatch;
        return isMatch;
    }

    function filterGroup(group, text) {
        var rows = Array.from(group.querySelectorAll('[data-catalog-name]')).filter(function (row) {
            return !row.parentElement.closest('[data-catalog-name]');
        });
        var hasMatch = rows.map(function (row) { return filterRow(row, text); }).indexOf(true) !== -1;
        group.querySelectorAll('[data-catalog-range]').forEach(function (range) {
            range.hidden = !range.querySelector('[data-catalog-name]:not([hidden])');
        });
        openWhen(group, hasMatch);
        group.hidden = !hasMatch;
        return hasMatch;
    }

    function apply() {
        var box = document.querySelector('[data-catalog-search]');
        var noName = document.querySelector('[data-catalog-no-name]');
        // Another page, or the names are still loading.
        if (!box || !noName) { return; }
        var text = typedText(box);
        if (!text) {
            restore();
            noName.hidden = true;
            return;
        }
        var matches = Array.from(document.querySelectorAll('[data-catalog-group]'))
            .map(function (group) { return filterGroup(group, text); });
        noName.hidden = matches.indexOf(true) !== -1;
    }

    // One listener on the document: Blazor draws the box later when it changes pages in place.
    document.addEventListener('input', function (event) {
        if (event.target.closest('[data-catalog-search]')) { apply(); }
    });

    // The names come after the page, so a reader can type before them.
    if (window.Blazor) {
        window.Blazor.addEventListener('enhancedload', function () {
            // An error here would stop Blazor's update of the page.
            try { apply(); } catch (error) { console.error(error); }
        });
    }

    apply();
})();
