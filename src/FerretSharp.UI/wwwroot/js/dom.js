// Small DOM helpers that Blazor cannot do on its own.

import { TypedText, optionsOf, pickTyped, typedCharOf } from './cellTyping.js';
import { returnFocus } from './keyboard.js';

/** block: 'nearest' keeps the element just visible (keyboard navigation), 'start' jumps to it (letter index). */
export function scrollIntoViewById(id, block = 'nearest') {
  document.getElementById(id)?.scrollIntoView({ block });
}

/** Lights an element up once by a class with a CSS animation ("Show in explorer", WP-70); the class goes when it ends. */
export function flashById(id, className) {
  const element = document.getElementById(id);
  if (!element) return;
  element.classList.remove(className);
  void element.offsetWidth; // restarts the animation if the same element is shown again
  element.classList.add(className);
  element.addEventListener('animationend', () => element.classList.remove(className), { once: true });
}

/** Tells .NET when the page is hidden (its window minimized) or seen again, until .NET let the object go. */
export function watchVisibility(dotnet, method) {
  const report = () => dotnet.invokeMethodAsync(method, document.visibilityState !== 'hidden')
    .catch(() => document.removeEventListener('visibilitychange', report)); // disposed: the page was left
  document.addEventListener('visibilitychange', report);
  if (document.visibilityState === 'hidden') report(); // loaded anew in a minimized window
}

/** Scrolls an element by a distance: keeps what was clicked in place while content grows to the left of or above it. */
export function scrollByPx(id, dx, dy) {
  document.getElementById(id)?.scrollBy(dx, dy);
}

export function focusAndSelect(element) {
  element?.focus();
  element?.select();
}

/** Selects the text only if the element still has the focus (it may have moved on, e.g. with Tab). */
export function selectIfFocused(element) {
  if (element && document.activeElement === element) element.select();
}

/**
 * Escape in a search field with text clears it and goes no further: stopped at the field, Blazor's handlers above it
 * (a popover's or dialog's Escape) never see it, so they act only on the next Escape. The input event updates the binding.
 * A text starting with `keep` (the command prefix of the quick open, WP-38) is cleared back to it, and with only `keep`
 * left Escape goes on as in an empty field.
 */
export function clearOnEscape(input, keep = '') {
  input?.addEventListener('keydown', e => {
    if (e.key !== 'Escape' || e.isComposing || input.value === '' || (keep && input.value.trim() === keep)) return;
    e.stopPropagation();
    e.preventDefault();
    input.value = keep && input.value.trimStart().startsWith(keep) ? keep : '';
    input.dispatchEvent(new Event('input', { bubbles: true }));
  });
}

/**
 * Text pasted into a list value (an input with `data-list` inside `root`) is turned into the list by .NET (`ListFromPaste`:
 * lines or an IN list become `A; B`, null leaves the text as it is, "" refuses it) and inserted where the selection was. The input event
 * updates the binding.
 */
export function listPaste(root, dotnet) {
  root?.addEventListener('paste', async e => {
    const input = e.target.closest?.('input[data-list]');
    const text = e.clipboardData?.getData('text/plain');
    if (!input || !text) return;
    e.preventDefault();
    const [start, end] = [input.selectionStart, input.selectionEnd];
    let value = text;
    try {
      value = await dotnet.invokeMethodAsync('ListFromPaste', text) ?? text;
    } catch (err) {
      console.debug('FerretSharp: list paste could not ask .NET', err);
    }
    if (!value) return;
    input.setRangeText(value, start ?? input.value.length, end ?? input.value.length, 'end');
    input.dispatchEvent(new Event('input', { bubbles: true }));
  });
}

/** A menu without a filter field opened: it takes the focus and gives it back when it closes. */
export function focusMenu(id) {
  const menu = document.getElementById(id);
  returnFocus(menu);
  menu?.focus();
}

/**
 * A popover with a search field opened (find a column, the connection switcher): the field takes the focus, which goes back when
 * the popover closes. One call – between two, a key typed right after opening went to the grid.
 */
export function openPopover(box) {
  returnFocus(box);
  box?.querySelector('input')?.focus();
}

/** The size of the window, for placing a right-click menu Blazor opened (its mouse event does not carry it). */
export function viewportSize() {
  return [window.innerWidth, window.innerHeight];
}

/** The window's size and the element's box below which a menu opens (MenuButton BelowButton): width, height, left, bottom, top. */
export function placeBelow(element) {
  const rect = element?.getBoundingClientRect();
  return [window.innerWidth, window.innerHeight, rect?.left ?? 0, rect?.bottom ?? 0, rect?.top ?? 0];
}

/**
 * The room a popup that grows with its content (the column lists) has beside `element`, the box it opens below: from its
 * left edge to the window's right edge, or with `toLeft` (a popup anchored on the right) from its right edge to the window's
 * left edge. Measured before the popup opens, so it never shows a frame past the edge; CSS alone does not know where the
 * box sits. Null without an element.
 */
export function roomBeside(element, toLeft = false, margin = 8) {
  if (!element) return null;
  const rect = element.getBoundingClientRect();
  return Math.max(0, Math.floor(toLeft ? rect.right - margin : window.innerWidth - rect.left - margin));
}

/** Drops the text selection: Shift+click on rows that are picked (the columns view) would extend it over them. */
export function clearTextSelection() {
  window.getSelection()?.removeAllRanges();
}

/**
 * Moves a fixed popup up if it reaches below the window (its height is only known once rendered). With `above` (the top of
 * the button it opens below) it goes above the button instead, if it fits there – it would cover the button otherwise.
 */
export function keepInViewport(id, margin = 8, above = null) {
  const element = document.getElementById(id);
  if (!element) return;
  const rect = element.getBoundingClientRect();
  if (rect.bottom > window.innerHeight - margin) {
    element.style.top = (fitsAbove(above, rect.height, margin)
      ? above - rect.height - 2
      : Math.max(margin, window.innerHeight - rect.height - margin)) + 'px';
  }
}

/** A popup of this height fits between the window's top and `above` (null: no button to open above). */
function fitsAbove(above, height, margin) {
  return above != null && above - height - 2 >= margin;
}

/**
 * The keys of a right-click menu with a filter field (WP-61), which gets the focus: ↑ ↓ move it through the entries (buttons
 * and the field as shown, disabled ones skipped), Enter and Space click the focused one as browsers do; a character or
 * Backspace while an entry has the focus focuses the field first, so the key lands there. The menu stays in the window as it
 * grows or shrinks (a folded list opened, the filter typed): at `top` if it fits, else as far up as needed. With `above` (the
 * top of the button it opens below) a menu that does not fit below goes above the button – decided once, at its first size,
 * so it does not jump sides while the filter shrinks it; it then grows and shrinks upwards from the button.
 */
export function menuKeys(id, top, above = null) {
  const menu = document.getElementById(id);
  if (!menu) return;
  returnFocus(menu);
  const field = () => menu.querySelector('.ctx-filter input');
  (field() ?? menu).focus();
  menu.addEventListener('keydown', e => {
    if (e.isComposing) return;
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      const entries = [...menu.querySelectorAll('button:not(:disabled):not([tabindex="-1"]), input:not(:disabled)')]
        .filter(element => element.getClientRects().length > 0);
      if (entries.length === 0) return;
      e.preventDefault();
      const at = entries.indexOf(document.activeElement);
      const next = e.key === 'ArrowDown' ? (at + 1) % entries.length : at <= 0 ? entries.length - 1 : at - 1;
      entries[next].focus();
      entries[next].scrollIntoView({ block: 'nearest' });
      return;
    }
    const input = field();
    if (!input || document.activeElement === input || e.ctrlKey || e.altKey || e.metaKey) return;
    if ((e.key.length === 1 && e.key !== ' ') || e.key === 'Backspace') input.focus();
  });
  let upwards = null;
  new ResizeObserver(() => {
    const height = menu.getBoundingClientRect().height;
    upwards ??= top + height > window.innerHeight - 8 && fitsAbove(above, height, 8);
    menu.style.top = (upwards
      ? Math.max(8, above - height - 2)
      : Math.max(8, Math.min(top, window.innerHeight - height - 8))) + 'px';
  }).observe(menu);
}

/**
 * ↑ ↓ in a list's search field move the list's highlight (.NET handles the key), not the caret to the start or end of the
 * text (review 3.54.0, A25). Bound to the popover; the listener goes with it.
 */
export function arrowsMoveList(id) {
  document.getElementById(id)?.addEventListener('keydown', e => {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') e.preventDefault();
  });
}

/** Pixels the pointer moves on a resize handle before it drags: a click – also either half of a double click – keeps the size. Same as ResizeClick.DragThreshold (C#). */
const dragThreshold = 3;

/** The nearest ancestor with a box of its own: `display: contents` has none (each connection's explorer sits in one). */
function boxParent(element) {
  let parent = element.parentElement;
  while (parent && getComputedStyle(parent).display === 'contents') parent = parent.parentElement;
  return parent ?? document.documentElement;
}

/**
 * Drags a resize handle (ResizeHandle.razor: the form and the change overview at their left edge, WP-21/WP-30; the explorer
 * at its right edge; the SQL and LINQ editors at their bottom edge; the query dock of the relations view at its top edge,
 * WP-97: dragging up makes it higher) while the pointer is down. The size follows the pointer
 * between min and maxFraction of `within` (a selector of an ancestor of the handle; else the nearest ancestor of the sized
 * element with a box). The sized element is `measure` inside `within` (else the handle's parent). With `variable` the size
 * goes into that CSS custom property on `variableOn` (an ancestor of the handle; else the app root), where the owner
 * renders it too – the explorer's width on the app root for every connection, an editor's height on its tab's view –,
 * else into the element's own width or height. Resolves with the final size, 0 if the pointer never moved past
 * dragThreshold.
 */
export function dragSize(handle, pointerId, startX, startY, options) {
  const { edge, min, maxFraction, variable, variableOn, measure, within } = options;
  const container = within ? handle.closest(within) : null;
  const element = measure ? (container ?? document).querySelector(measure) : handle.parentElement;
  if (!element) return Promise.resolve(0);
  const vertical = edge === 'bottom' || edge === 'top';
  const length = rect => (vertical ? rect.height : rect.width);
  const start = vertical ? startY : startX;
  const startSize = length(element.getBoundingClientRect());
  const max = Math.max(min, length((container ?? boxParent(element)).getBoundingClientRect()) * maxFraction);
  const grow = edge === 'left' || edge === 'top' ? -1 : 1;
  const host = variable ? (handle.closest(variableOn ?? '.app') ?? document.documentElement) : null;
  let size = 0;
  return trackDrag(handle, pointerId, start, e => (vertical ? e.clientY : e.clientX), at => {
    size = Math.round(Math.min(max, Math.max(min, startSize + grow * (at - start))));
    if (host) host.style.setProperty(variable, size + 'px');
    else element.style[vertical ? 'height' : 'width'] = size + 'px';
  }).then(moved => (moved ? size : 0));
}

/**
 * Follows the pointer on a captured handle until it is released; `apply` gets the coordinate once the pointer moved
 * dragThreshold pixels from `start`. Resolves with whether it did.
 */
function trackDrag(handle, pointerId, start, coordinate, apply) {
  return new Promise(resolve => {
    let moved = false;
    let done = false;
    // Ends like dragToDrop (review 3.54.0, A27): also when the capture goes (Alt+Tab, the host) or the button came up
    // unseen – the promise stayed open, the listeners on the handle, and the size was never kept.
    const end = () => {
      if (done) return;
      done = true;
      handle.removeEventListener('pointermove', onMove);
      handle.removeEventListener('pointerup', up);
      handle.removeEventListener('pointercancel', end);
      handle.removeEventListener('lostpointercapture', end);
      if (handle.hasPointerCapture(pointerId)) handle.releasePointerCapture(pointerId);
      resolve(moved);
    };
    const move = e => {
      const at = coordinate(e);
      if (!moved && Math.abs(at - start) < dragThreshold) return;
      moved = true;
      apply(at);
    };
    const onMove = e => ((e.buttons & 1) === 0 ? end() : move(e));
    const up = e => { move(e); end(); };
    try {
      handle.setPointerCapture(pointerId);
    } catch {
      resolve(false); // released before the capture: nothing to drag
      return;
    }
    handle.addEventListener('pointermove', onMove);
    handle.addEventListener('pointerup', up);
    handle.addEventListener('pointercancel', end);
    handle.addEventListener('lostpointercapture', end);
  });
}

/**
 * Drags something onto a drop target while the pointer is down (a filter row into a group, WP-50): the target under the
 * pointer – the closest element matching the selector – gets hoverClass, root gets 'dragging'. Resolves with the
 * target's data-drop when the pointer is released over one, else null. Pointer events, not HTML5 drag and drop.
 */
export function dragToDrop(root, pointerId, selector, hoverClass) {
  return new Promise(resolve => {
    let over = null;
    const move = e => {
      const target = document.elementFromPoint(e.clientX, e.clientY)?.closest(selector) ?? null;
      if (target !== over) {
        over?.classList.remove(hoverClass);
        target?.classList.add(hoverClass);
        over = target;
      }
    };
    let done = false;
    const onMove = e => ((e.buttons & 1) === 0 ? end(e) : move(e)); // the button came up unseen: no drop
    const end = e => {
      if (done) return;
      done = true;
      root.removeEventListener('pointermove', onMove);
      root.removeEventListener('pointerup', end);
      root.removeEventListener('pointercancel', end);
      root.removeEventListener('lostpointercapture', end);
      root.classList.remove('dragging');
      over?.classList.remove(hoverClass);
      if (root.hasPointerCapture(pointerId)) root.releasePointerCapture(pointerId);
      resolve(e.type === 'pointerup' && over ? over.dataset.drop ?? null : null);
    };
    try {
      root.setPointerCapture(pointerId);
    } catch {
      // released before the capture: nothing to drag
    }
    // A mouse button released while the call came here leaves no capture (and no exception): a later click elsewhere in
    // the bar must not drop the row there (review of WP-50).
    if (!root.hasPointerCapture(pointerId)) {
      resolve(null);
      return;
    }
    root.classList.add('dragging');
    root.addEventListener('pointermove', onMove);
    root.addEventListener('pointerup', end);
    root.addEventListener('pointercancel', end);
    root.addEventListener('lostpointercapture', end); // the bar went away, or the capture ended otherwise
  });
}

/**
 * Like dragToDrop, but only once the pointer moved `threshold` pixels with the button down (WP-66: connections and group
 * heads, which also take clicks and double clicks). Released before: resolves null without capturing, so the click goes
 * to the row as usual.
 */
export function dragAfter(root, pointerId, startX, startY, selector, hoverClass, threshold = 5) {
  return movedAway(pointerId, startX, startY, threshold).then(moved => (moved ? dragToDrop(root, pointerId, selector, hoverClass) : null));
}

/** Resolves true once the pointer moved `threshold` pixels with the button down, false when it was released before. */
function movedAway(pointerId, startX, startY, threshold) {
  return new Promise(resolve => {
    const stop = () => {
      document.removeEventListener('pointermove', wait, true);
      document.removeEventListener('pointerup', release, true);
      document.removeEventListener('pointercancel', release, true);
    };
    const release = e => {
      if (e.pointerId !== pointerId) return;
      stop();
      resolve(false);
    };
    const wait = e => {
      if (e.pointerId !== pointerId) return;
      if ((e.buttons & 1) === 0) {
        release(e);
        return;
      }
      if (Math.hypot(e.clientX - startX, e.clientY - startY) < threshold) return;
      stop();
      window.getSelection()?.removeAllRanges();
      resolve(true);
    };
    document.addEventListener('pointermove', wait, true);
    document.addEventListener('pointerup', release, true);
    document.addEventListener('pointercancel', release, true);
  });
}

/** How far beyond the page a tab has to be dragged to tear off into a window of its own (WP-115): past the native title bar. */
export const TEAR_OFF = 40;

/**
 * Whether a point of the page (client coordinates) lies far enough outside it to tear a tab off (WP-115): the host's HWND
 * control keeps the capture, the coordinates go beyond the window. A few pixels over the edge – reordering, overshooting
 * into the title bar right above the tab bar – do not (review WP-115).
 */
export const tornOff = (x, y, width, height) => x < -TEAR_OFF || y < -TEAR_OFF || x >= width + TEAR_OFF || y >= height + TEAR_OFF;

const outside = e => tornOff(e.clientX, e.clientY, window.innerWidth, window.innerHeight);

/**
 * Drags a tab in the tab bar (small-tab-bar-rework) once the pointer moved 5 pixels; released before, the click goes to
 * the tab as usual. Tabs carry their id in data-drop; targets are the tabs of the dragged one's group (pinned or not), the
 * half under the pointer says the side, shown as a line (`drop-before`/`drop-after`). Near an end of the bar it scrolls –
 * sideways in one row, up and down in several. Resolves with "id:before" or "id:after" when released over a tab,
 * "out:screenX:screenY" when released outside the window (WP-115: the tab goes into a window of its own), else null.
 */
export function dragTab(bar, pointerId, startX, startY, sourceId) {
  return movedAway(pointerId, startX, startY, 5).then(moved => {
    const source = moved ? [...bar.querySelectorAll('.tab[data-drop]')].find(t => t.dataset.drop === sourceId) : null;
    if (!source) return null;
    const selector = source.classList.contains('pinned') ? '.tab.pinned[data-drop]' : '.tab:not(.pinned)[data-drop]';
    return new Promise(resolve => {
      let over = null;
      let side = null;
      let x = startX;
      let y = startY;
      const mark = (target, newSide) => {
        if (target === over && newSide === side) return;
        over?.classList.remove('drop-before', 'drop-after');
        over = target;
        side = newSide;
        over?.classList.add(side === 'after' ? 'drop-after' : 'drop-before');
      };
      const find = () => {
        const target = document.elementFromPoint(x, y)?.closest(selector) ?? null;
        if (!target || !bar.contains(target)) {
          mark(null, null);
          return;
        }
        const rect = target.getBoundingClientRect();
        mark(target, x < rect.left + rect.width / 2 ? 'before' : 'after');
      };
      // Scrolls while the pointer rests near an end, a step every 30 ms; pointer moves alone would not scroll on.
      const edge = 28;
      const timer = setInterval(() => {
        // The bar went away while dragging (disconnected, another connection shown): its own `lostpointercapture` never
        // comes then (it goes to the document), and the timer ran on for the page's lifetime (code review #2).
        if (!bar.isConnected) {
          end();
          return;
        }
        const rect = bar.getBoundingClientRect();
        if (bar.classList.contains('multi')) {
          const step = y < rect.top + 10 ? -8 : y > rect.top + bar.clientHeight - 10 ? 8 : 0;
          if (step === 0) return;
          bar.scrollTop += step;
        } else {
          const pinned = source.classList.contains('pinned') ? 0 : bar.querySelector('.tabs-pinned')?.offsetWidth ?? 0;
          const step = x < rect.left + pinned + edge ? -12 : x > rect.left + bar.clientWidth - edge ? 12 : 0;
          if (step === 0) return;
          bar.scrollLeft += step;
        }
        find();
      }, 30);
      let done = false;
      const end = e => {
        if (done) return;
        done = true;
        clearInterval(timer);
        if (e?.type === 'pointerup') {
          // Where it is released counts: the last move may lie a few pixels before, on the other half of a tab.
          x = e.clientX;
          y = e.clientY;
          find();
        }
        bar.removeEventListener('pointermove', onMove);
        bar.removeEventListener('pointerup', end);
        bar.removeEventListener('pointercancel', end);
        bar.removeEventListener('lostpointercapture', end);
        bar.classList.remove('dragging', 'drag-out');
        source.classList.remove('drag-source');
        // Released outside the window (WP-115): the tab goes into a window of its own, opened at the screen point.
        const out = e?.type === 'pointerup' && outside(e);
        const drop = out ? `out:${e.screenX}:${e.screenY}` : e?.type === 'pointerup' && over?.dataset.drop ? `${over.dataset.drop}:${side}` : null;
        mark(null, null);
        if (bar.hasPointerCapture(pointerId)) bar.releasePointerCapture(pointerId);
        resolve(drop);
      };
      const onMove = e => {
        if ((e.buttons & 1) === 0) {
          end(e); // the button came up unseen: no drop
          return;
        }
        x = e.clientX;
        y = e.clientY;
        bar.classList.toggle('drag-out', outside(e));
        find();
      };
      try {
        bar.setPointerCapture(pointerId);
      } catch {
        // released before the capture: nothing to drag
      }
      if (!bar.hasPointerCapture(pointerId)) {
        clearInterval(timer);
        resolve(null);
        return;
      }
      bar.classList.add('dragging');
      source.classList.add('drag-source');
      bar.addEventListener('pointermove', onMove);
      bar.addEventListener('pointerup', end);
      bar.addEventListener('pointercancel', end);
      bar.addEventListener('lostpointercapture', end);
    });
  });
}

/** Puts the focus on the dialog box only when it was lost – on the page or on a button that was just disabled. */
function focusIfLost(box) {
  const active = document.activeElement;
  if (box?.isConnected && (!active || active === document.body || active.disabled)) {
    box.focus();
  }
}

/**
 * A dialog opened (ModalFrame): it lies above the ones already open – all have the same z-index, and one that opens by itself
 * went under the other and took the focus there –, Tab stays inside, the focus goes in unless a field of it has it already, and
 * back when it closes. Below 70, where the notices lie.
 */
export function openDialog(box) {
  const backdrop = box?.parentElement;
  if (!backdrop) return;
  const others = [...document.querySelectorAll('.modal-backdrop')].filter(other => other !== backdrop);
  const top = Math.max(0, ...others.map(other => Number(getComputedStyle(other).zIndex) || 0));
  if (top > 0) backdrop.style.zIndex = Math.min(69, top + 1);
  trapFocus(box);
  if (!box.contains(document.activeElement)) box.focus();
}

/** Focuses the first enabled input, select or text area inside the element (a new row in the form). */
export function focusFirstInput(element) {
  element?.querySelector('input:not([disabled]):not([readonly]), select:not([disabled]), textarea:not([disabled]):not([readonly])')?.focus();
}

const focusable = 'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

/** Tab and Shift+Tab stay inside the dialog box (review 3.40.0, A15): they went on to the buttons behind the backdrop, and
 *  Enter there committed from the status bar while a confirmation was open. Tab inside Monaco or a grid that handles it
 *  stays theirs. A press that starts in the box and ends on the backdrop (selecting text past the edge) is no click on
 *  the backdrop: Chromium sends its click to the common ancestor, and a dialog that closes on a click outside closed
 *  (review of the server load dialog) – the click stops at the backdrop, before Blazor's listener on the document.
 *  The listeners are on the backdrop and go with it. */
export function trapFocus(box) {
  const backdrop = box?.parentElement;
  if (!backdrop || backdrop._focusTrap) {
    return;
  }

  backdrop._focusTrap = true;
  returnFocus(box);
  let pressedInBox = false;
  // Capture: a handler inside that stops the press (a menu, Monaco) must not leave the flag of the press before.
  backdrop.addEventListener('pointerdown', e => { pressedInBox = box.contains(e.target); }, true);
  backdrop.addEventListener('click', e => {
    if (e.target === backdrop && pressedInBox) {
      e.stopPropagation();
    }

    pressedInBox = false;
  });
  // The button pressed goes or is disabled (a dialog that reads anew, the end of a list): the focus fell on the page, where Escape and
  // Tab do not reach the dialog (review 3.86.0, A13). Only one the dialog had: not over a dialog above it, nor out of a field elsewhere.
  let held = false;
  backdrop.addEventListener('focusin', () => { held = true; });
  backdrop.addEventListener('focusout', e => { held = !e.relatedTarget || backdrop.contains(e.relatedTarget); });
  new MutationObserver(() => {
    if (held) {
      focusIfLost(box);
    }
  }).observe(box, { childList: true, subtree: true, attributes: true, attributeFilter: ['disabled'] });
  backdrop.addEventListener('keydown', e => {
    if (e.key !== 'Tab' || e.defaultPrevented || e.target.closest?.('.monaco-editor')) {
      return;
    }

    // Buttons with tabindex="-1" (the quick open's rows) are skipped by Tab: counted, they let the focus out past the last stop.
    const items = [...box.querySelectorAll(focusable)].filter(el => el.offsetParent !== null && el.tabIndex >= 0);
    const active = document.activeElement;
    if (items.length === 0) {
      e.preventDefault();
      box.focus();
    } else if (e.shiftKey && (active === items[0] || !items.includes(active))) {
      e.preventDefault();
      items[items.length - 1].focus();
    } else if (!e.shiftKey && (active === items[items.length - 1] || !items.includes(active))) {
      e.preventDefault();
      items[0].focus();
    }
  });
}

/**
 * Typing in the member lists (native selects) below root – the enum fields of the form: as in the grid's cell editor the
 * value first, then the label (cellTyping.js); the list's own search knows only the labels, digits found nothing. The pick
 * goes to Blazor as typed text (an input event): the field keeps it as a draft like any typed text – taken with Enter,
 * on leaving the list or before a write or another row, dropped with Esc. The listeners are on root and go with it.
 */
export function typeInLists(root) {
  if (!root || root._typeInLists) {
    return;
  }

  root._typeInLists = true;
  const typed = new WeakMap(); // select → TypedText
  root.addEventListener('keydown', e => {
    const select = e.target;
    if (!(select instanceof HTMLSelectElement)) return;
    let text = typed.get(select);
    if (!text) typed.set(select, text = new TypedText());
    const char = typedCharOf(e);
    const now = Date.now();
    // A space on its own opens the list as before; while typing it belongs to the text. Other keys end the typing.
    if (char === null || (char === ' ' && !text.active(now))) {
      text.reset();
      return;
    }

    e.preventDefault();
    e.stopPropagation();
    const value = pickTyped(optionsOf(select.options), text.add(char, now), select.value);
    if (value === null || value === select.value) return;
    select.value = value;
    select.dispatchEvent(new Event('input', { bubbles: true }));
  }, true);
  root.addEventListener('focusout', e => {
    if (e.target instanceof HTMLSelectElement) typed.get(e.target)?.reset();
  }, true);
}

/** Shows a checkbox as partly checked ("some of them"): a property only, no attribute Blazor could render. */
export function setIndeterminate(element, on) {
  if (element) element.indeterminate = on;
}

/** True if the element contains the focused element (Ctrl+F: the form's search or the grid's column jump). */
export function containsFocus(element) {
  return !!element && element.contains(document.activeElement);
}

/** Sets `className` on the element while its content does not fit its width without that class – the tab bar narrows
 *  pinned tabs then (WP-34). Measured without the class each time (in one layout, nothing is painted in between), so it
 *  does not flip back and forth. Follows the element's size and its content (tabs opened, closed, renamed); the observers
 *  go with the element. */
export function watchOverflow(element, className) {
  if (!element || element._overflowWatch) {
    return;
  }

  const update = () => {
    element.classList.remove(className);
    element.classList.toggle(className, element.scrollWidth > element.clientWidth + 1);
  };
  const resize = new ResizeObserver(update);
  const content = new MutationObserver(update);
  resize.observe(element);
  content.observe(element, { childList: true, subtree: true, characterData: true });
  element._overflowWatch = true;
  update();
}

/** Keeps the element's height in the CSS property `property` on its parent, for something sticky below it to stick at:
 *  the table designer's head wraps and grows (chips, buttons), the head row of its columns sticks right under it. The
 *  observer goes with the element. */
export function shareHeight(element, property) {
  if (!element || element._shareHeight) {
    return;
  }

  const update = () => element.parentElement?.style.setProperty(property, `${element.getBoundingClientRect().height}px`);
  // The border box is what is measured: the content box alone misses a change of padding or border.
  new ResizeObserver(update).observe(element, { box: 'border-box' });
  element._shareHeight = true;
  update();
}

/** The middle button closes a tab or a chip: Chromium would also start its autoscroll, and a bar that overflows ran after the
 *  mouse (review WP-121). */
function withoutAutoscroll(element) {
  element.addEventListener('mousedown', e => {
    if (e.button === 1) e.preventDefault();
  });
}

/** Makes the tab bar easy to scroll: the mouse wheel scrolls it sideways (a plain wheel only scrolls vertically, the bar
 *  could only be reached with Shift), and a newly activated tab – opened, or picked by shortcut – is scrolled into view
 *  next to the pinned group, which stays at the left (sticky). With several rows (class `multi`) the wheel scrolls the
 *  rows as usual and the tab's row comes into view. Only a change of the active tab scrolls, so a bar scrolled away by
 *  hand stays put while the tabs re-render. The class `hover` shows the thumb: Chromium does not repaint it for `:hover`
 *  on the bar. */
export function scrollableTabs(element) {
  if (!element || element._scrollableTabs) {
    return;
  }

  element.addEventListener('mouseenter', () => element.classList.add('hover'));
  element.addEventListener('mouseleave', () => element.classList.remove('hover'));

  element.addEventListener('wheel', e => {
    const delta = Math.abs(e.deltaX) > Math.abs(e.deltaY) ? e.deltaX : e.deltaY;
    // Several rows: the wheel scrolls the rows. Not by the widths – a tab wider than the bar made it scroll sideways
    // there, with no scrollbar back (code review #1).
    if (e.ctrlKey || delta === 0 || element.classList.contains('multi') || element.scrollWidth <= element.clientWidth) {
      return;
    }
    e.preventDefault();
    element.scrollLeft += delta;
  }, { passive: false });

  withoutAutoscroll(element);

  let shown = null;
  let shownMulti = null;
  const reveal = () => {
    const tab = element.querySelector('.tab.active');
    const multi = element.classList.contains('multi');
    // Hidden (the settings page in front, where the layout is switched): later, once the bar shows again (ResizeObserver).
    if ((tab === shown && multi === shownMulti) || element.clientWidth === 0) {
      return;
    }
    shown = tab;
    shownMulti = multi; // one row ↔ several: the active tab comes into view in the new layout

    if (!tab) {
      return;
    }
    const bar = element.getBoundingClientRect();
    const rect = tab.getBoundingClientRect();
    // Several rows (setting "Tab bar"): its row comes into view, the rows themselves never move.
    if (multi) {
      const bottom = bar.top + element.clientHeight;
      if (rect.top < bar.top) {
        element.scrollTop -= bar.top - rect.top;
      } else if (rect.bottom > bottom) {
        element.scrollTop += rect.bottom - bottom;
      }
      return;
    }
    if (tab.classList.contains('pinned')) {
      return;
    }
    const left = bar.left + (element.querySelector('.tabs-pinned')?.offsetWidth ?? 0);
    const right = bar.left + element.clientWidth;
    // The last tab brings the buttons for new tabs with it: an empty SQL/LINQ tab opens there, the next click needs them.
    const last = tab.nextElementSibling?.classList.contains('tab') ? tab : element.lastElementChild;
    const end = last.getBoundingClientRect().right + (last === tab ? 0 : parseFloat(getComputedStyle(last).marginRight) || 0);
    if (rect.left < left) {
      element.scrollLeft -= left - rect.left;
    } else if (end > right) {
      element.scrollLeft += Math.min(end - right, rect.left - left);
    }
  };
  new MutationObserver(reveal).observe(element, { childList: true, subtree: true, attributes: true, attributeFilter: ['class'] });
  new ResizeObserver(reveal).observe(element);
  element._scrollableTabs = true;
  reveal();
}

/**
 * The chips of the workspace bar (WP-121). With several connections in it (.among) that do not fit, their group names are cut short, then the
 * connections in the background fold up to their name (data-fit; not Blazor's, so a render leaves it alone). What still does not fit
 * scrolls with the wheel; the shown chip comes into view.
 */
export function workspaceBar(element) {
  if (!element || element._workspaceBar) {
    return;
  }

  element.addEventListener('wheel', e => {
    const delta = Math.abs(e.deltaX) > Math.abs(e.deltaY) ? e.deltaX : e.deltaY;
    if (e.ctrlKey || delta === 0 || element.scrollWidth <= element.clientWidth) {
      return;
    }
    e.preventDefault();
    element.scrollLeft += delta;
  }, { passive: false });
  withoutAutoscroll(element);

  let shown = null;
  const fit = resized => {
    // Step by step until it fits; all before the next paint.
    const scrolled = element.scrollLeft;
    element.removeAttribute('data-fit');
    if (element.classList.contains('among')) {
      for (const step of ['short', 'fold']) {
        if (element.scrollWidth <= element.clientWidth) break;
        element.setAttribute('data-fit', step);
      }
    }
    element.scrollLeft = scrolled;

    const chip = element.querySelector('.ws.active');
    if (chip && (resized || chip !== shown)) { // not on every render: it would undo the wheel
      chip.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    }
    shown = chip;
  };
  new MutationObserver(() => fit(false)).observe(element, { childList: true, subtree: true, characterData: true, attributes: true, attributeFilter: ['class'] });
  // The room is the parent's: folded up, the element itself is no wider than its content, whatever the window does.
  new ResizeObserver(() => fit(true)).observe(element.parentElement);
  element._workspaceBar = true;
  fit(true);
}

/** Returns false if the clipboard refused the write. */
export async function copyText(text) {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    return false;
  }
}

/** The language of the page (WP-29): screen readers, spell checking and hyphenation follow it. The texts of Blazor's error
 *  bar come along: the bar shows when Blazor itself has failed, so it cannot render them. */
export function setDocumentLanguage(lang, errorText, reloadText) {
  document.documentElement.lang = lang;
  const bar = document.getElementById('blazor-error-ui');
  const message = bar?.querySelector('.message');
  const reload = bar?.querySelector('.reload');
  if (message) message.textContent = errorText;
  if (reload) reload.textContent = reloadText;
}
