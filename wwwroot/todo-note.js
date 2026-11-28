// Sticky note of pending items (Components/Shared/TodoNote.razor).
// The note never takes the focus by itself and never keeps it: it is an ordinary part of the
// page, so a click on the page types on the page and a click on the note types on the note.
// This file adds what the browser does not do alone:
//  - F2 jumps from the page to the note and back to the same field that had the focus.
//  - Escape inside the note gives the focus back to the page and folds the note.
//  - If the element that had the focus inside the note disappears (a pending item marked as
//    done), the focus stays in the note instead of falling to the page body.
//  - Folded, it always sits in the top-right corner, just under the bar with the user and
//    "Salir". Open, it can be dragged by the header and resized by the edges, and it remembers
//    that place and size. The first time it opens right where the folded tab is.
// The bright / dim look comes only from CSS (:focus-within), so it always matches where the
// keyboard is typing.
(function () {
    var PLACE_KEY = 'todoNote.place';
    var SIZE_KEY = 'todoNote.size';
    var MARGIN = 8;          // kept free between the note and the window edges
    var DEFAULT_SIZE = { w: 400, h: 520 };
    var MIN_W = 300, MIN_H = 320;
    var state = null;

    function read(key) {
        try { return JSON.parse(localStorage.getItem(key)); } catch (e) { return null; }
    }

    function write(key, value) {
        try { localStorage.setItem(key, JSON.stringify(value)); } catch (e) { }
    }

    function isNumber(n) { return typeof n === 'number' && isFinite(n); }

    // Any modal (of the page or of the note) blocks the jumps: nothing is typed behind it.
    function modalOpen() {
        return !!document.querySelector('.modal-overlay');
    }

    function canFocus(el) {
        return !!el && el.isConnected && !el.disabled && typeof el.focus === 'function'
            && el.getClientRects().length > 0;
    }

    function inNote(el) {
        return !!state && !!el && state.root.contains(el);
    }

    function isOpen() {
        return !!state && state.root.classList.contains('expanded');
    }

    // Back to the field of the page that had the focus; if it is gone, nothing keeps the focus.
    function returnFocus() {
        if (!state) return;
        state.inside = false;
        if (canFocus(state.lastOutside)) {
            state.lastOutside.focus();
        } else if (inNote(document.activeElement)) {
            document.activeElement.blur();
        }
    }

    function focusInput() {
        var input = state.root.querySelector('.todo-note-input');
        if (!canFocus(input)) return false;
        input.focus();
        return true;
    }

    // The visible area without the scrollbars (what fixed positions are measured against).
    function viewWidth() { return document.documentElement.clientWidth || window.innerWidth; }
    function viewHeight() { return document.documentElement.clientHeight || window.innerHeight; }

    function clamp(value, low, high) {
        if (high < low) return Math.max(0, high); // the window is smaller than the note
        return Math.min(Math.max(value, low), high);
    }

    // Open: the size the user chose (never bigger than the window). Folded: just the tab.
    function applySize() {
        var root = state.root;
        var open = isOpen();
        setStyle(root, 'width', open ? Math.min(state.size.w, viewWidth() - 2 * MARGIN) + 'px' : '');
        setStyle(root, 'height', open ? Math.min(state.size.h, viewHeight() - 2 * MARGIN) + 'px' : '');
    }

    // Only writes what changed, so nothing is resized for nothing.
    function setStyle(el, name, value) {
        if (el.style[name] !== value) el.style[name] = value;
    }

    // For the ResizeObserver: once per frame, after the browser delivered the sizes.
    function placeLater() {
        if (!state || state.frame) return;
        state.frame = requestAnimationFrame(function () {
            if (!state) return;
            state.frame = 0;
            place();
        });
    }

    // The folded place: top-right, a little under the bar with the user and "Salir"
    // (MainLayout's top-row).
    function corner() {
        var bar = document.querySelector('main > .top-row');
        var bottom = bar ? bar.getBoundingClientRect().bottom : 0;
        return { top: (bottom > 0 ? bottom : 56) + MARGIN, right: 16 };
    }

    // Folded: in the corner. Open: where the user left it, always inside the window.
    function place() {
        if (!state) return;
        var root = state.root;
        applySize();
        var w = root.offsetWidth, h = root.offsetHeight;
        var vw = viewWidth(), vh = viewHeight();
        var open = isOpen();
        var pos = open ? state.pos || corner() : corner();
        var top = clamp(pos.top, MARGIN, vh - h - MARGIN);
        var right = clamp(pos.right, MARGIN, vw - w - MARGIN);
        setStyle(root, 'top', top + 'px');
        setStyle(root, 'right', right + 'px');
        setStyle(root, 'bottom', 'auto');
        // Only the open place is remembered. A window without a real size yet (minimized,
        // still loading) does not move it.
        if (!open || vw < 240 || vh < 200) return;
        state.pos = { top: top, right: right };
        var saved = JSON.stringify(state.pos);
        if (saved !== state.saved) {
            state.saved = saved;
            write(PLACE_KEY, state.pos);
        }
    }

    // Where it is on screen now (what the drag and the resize start from).
    function shownPlace() {
        return { top: parseFloat(state.root.style.top) || 0, right: parseFloat(state.root.style.right) || 0 };
    }

    function onFocusIn(e) {
        if (inNote(e.target)) {
            state.inside = true;
        } else {
            state.inside = false;
            state.lastOutside = e.target;
        }
    }

    // A press anywhere outside the note leaves it, even on an empty spot that takes no focus.
    function onDocumentPointerDown(e) {
        if (state && !inNote(e.target)) state.inside = false;
    }

    function refocusNote() {
        if (state && state.inside && state.root.isConnected
            && (!document.activeElement || document.activeElement === document.body)) {
            state.root.focus({ preventScroll: true });
        }
    }

    // The focus left without going to another element: either a click on an empty spot of the
    // page (the element is still there: the note is left) or the element was removed (the user is
    // still working on the note).
    function onFocusOut(e) {
        if (e.relatedTarget || !inNote(e.target)) return;
        var target = e.target;
        setTimeout(function () {
            if (!state) return;
            if (document.activeElement && document.activeElement !== document.body) return;
            if (target.isConnected) {
                state.inside = false;
            } else {
                refocusNote();
            }
        }, 0);
    }

    function onKeyDown(e) {
        if (e.key !== 'F2' || !state) return;
        e.preventDefault();
        if (e.repeat || modalOpen()) return;
        if (inNote(document.activeElement)) {
            returnFocus();
        } else if (!focusInput()) {
            state.dotnet.invokeMethodAsync('OpenFromKeyboard');
        }
    }

    function onNoteKeyDown(e) {
        if (!state) return;
        // In the new pending box, Enter adds it (TodoNote.razor) instead of starting a new line;
        // Shift+Enter is a new line.
        if (e.key === 'Enter' && !e.shiftKey && !e.isComposing
            && e.target.classList && e.target.classList.contains('todo-note-input')) {
            e.preventDefault();
            return;
        }
        if (e.key !== 'Escape') return;
        // A modal of the note (new customer) and the customer list close first, on their own.
        if (e.target.closest && e.target.closest('.modal-overlay')) return;
        if (state.root.querySelector('.search-results-floating')) return;
        e.preventDefault();
        returnFocus();
        state.dotnet.invokeMethodAsync('Collapse');
    }

    function resizeEdge(e) {
        var handle = e.target.closest && e.target.closest('.todo-note-resize');
        return handle ? handle.getAttribute('data-edge') || '' : null;
    }

    // Only the open note moves; folded, it stays in its corner.
    function isDragStart(e) {
        return isOpen() && e.target.closest
            && e.target.closest('.todo-note-header')
            && !e.target.closest('button, a, input, select, textarea');
    }

    // Moving or resizing the note does not move the focus.
    function onMouseDown(e) {
        if (e.button === 0 && (isDragStart(e) || resizeEdge(e) !== null)) e.preventDefault();
    }

    function track(e, onMove, onEnd) {
        var root = state.root;
        root.setPointerCapture(e.pointerId);
        root.classList.add('dragging');

        function end() {
            root.removeEventListener('pointermove', onMove);
            root.removeEventListener('pointerup', end);
            root.removeEventListener('pointercancel', end);
            root.classList.remove('dragging');
            if (state) onEnd();
        }

        root.addEventListener('pointermove', onMove);
        root.addEventListener('pointerup', end);
        root.addEventListener('pointercancel', end);
    }

    function startDrag(e) {
        var at = shownPlace();
        var start = { x: e.clientX, y: e.clientY, top: at.top, right: at.right };
        track(e, function (ev) {
            state.pos = {
                top: start.top + (ev.clientY - start.y),
                right: start.right - (ev.clientX - start.x)
            };
            place(); // keeps it inside the window and saves where it really is
        }, function () { });
    }

    // Edges: l (left), r (right), b (bottom) and their corners. The top stays where the header
    // is; the right edge moves the place too, since the place is measured from the right.
    function startResize(e, edge) {
        var root = state.root;
        var vw = viewWidth(), vh = viewHeight();
        var start = {
            x: e.clientX, y: e.clientY,
            w: root.offsetWidth, h: root.offsetHeight,
            top: shownPlace().top, right: shownPlace().right
        };
        track(e, function (ev) {
            var dx = ev.clientX - start.x, dy = ev.clientY - start.y;
            var w = start.w, h = start.h, right = start.right;
            if (edge.indexOf('l') >= 0) {
                w = clamp(start.w - dx, MIN_W, vw - start.right - MARGIN);
            }
            if (edge.indexOf('r') >= 0) {
                w = clamp(start.w + dx, MIN_W, start.w + start.right - MARGIN);
                right = start.right - (w - start.w);
            }
            if (edge.indexOf('b') >= 0) {
                h = clamp(start.h + dy, MIN_H, vh - start.top - MARGIN);
            }
            state.size = { w: w, h: h };
            state.pos = { top: start.top, right: right };
            place();
        }, function () {
            write(SIZE_KEY, state.size);
        });
    }

    function onPointerDown(e) {
        if (e.button !== 0) return;
        var edge = resizeEdge(e);
        if (edge !== null) {
            e.preventDefault();
            if (isOpen()) startResize(e, edge);
        } else if (isDragStart(e)) {
            e.preventDefault();
            startDrag(e);
        }
    }

    function readSize() {
        var s = read(SIZE_KEY);
        return s && isNumber(s.w) && isNumber(s.h)
            ? { w: Math.max(MIN_W, s.w), h: Math.max(MIN_H, s.h) }
            : { w: DEFAULT_SIZE.w, h: DEFAULT_SIZE.h };
    }

    function readPlace() {
        var p = read(PLACE_KEY);
        return p && isNumber(p.top) && isNumber(p.right) ? p : null;
    }

    window.todoNote = {
        init: function (root, dotnet) {
            window.todoNote.dispose();
            var active = document.activeElement;
            state = {
                root: root,
                dotnet: dotnet,
                pos: readPlace(),
                saved: JSON.stringify(readPlace()),
                size: readSize(),
                lastOutside: active && active !== document.body && !root.contains(active) ? active : null,
                inside: false
            };
            document.addEventListener('focusin', onFocusIn, true);
            document.addEventListener('focusout', onFocusOut, true);
            document.addEventListener('keydown', onKeyDown, true);
            document.addEventListener('pointerdown', onDocumentPointerDown, true);
            window.addEventListener('resize', place);
            root.addEventListener('keydown', onNoteKeyDown);
            root.addEventListener('mousedown', onMouseDown);
            root.addEventListener('pointerdown', onPointerDown);
            state.observer = new MutationObserver(refocusNote);
            state.observer.observe(root, { childList: true, subtree: true });
            // place() changes the size itself (open size), so inside the observer it would make
            // the browser report "ResizeObserver loop completed with undelivered notifications".
            // It waits for the next frame instead.
            state.resize = new ResizeObserver(placeLater);
            state.resize.observe(root);
            place();
            // The emoji / fonts can change the size once loaded.
            if (document.fonts && document.fonts.ready) document.fonts.ready.then(place);
        },

        // Called after opening or folding: the size changed, it must stay inside the window.
        place: place,

        returnFocus: returnFocus,

        dispose: function () {
            if (!state) return;
            document.removeEventListener('focusin', onFocusIn, true);
            document.removeEventListener('focusout', onFocusOut, true);
            document.removeEventListener('keydown', onKeyDown, true);
            document.removeEventListener('pointerdown', onDocumentPointerDown, true);
            window.removeEventListener('resize', place);
            state.root.removeEventListener('keydown', onNoteKeyDown);
            state.root.removeEventListener('mousedown', onMouseDown);
            state.root.removeEventListener('pointerdown', onPointerDown);
            state.observer.disconnect();
            state.resize.disconnect();
            if (state.frame) cancelAnimationFrame(state.frame);
            state = null;
        }
    };
})();
