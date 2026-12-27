// Keyboard shortcuts (WP-25: changeable in the settings). Global combos (e.g. "ctrl+shift+o") are caught before the grid
// and the editors and forwarded to .NET; local ones (the grid's form key) are only looked up here by grid.js.
// The text form is KeyChord's in FerretSharp.Core – keep keyOf in step with KeyChord.NormalizeKey.
import { topDialog } from './keyboard.js';
import { isBrowserKey, refuseFiles } from './pageGuard.js';

let handler = null;
let recording = null;
const local = new Map();

const modifierKeys = new Set(['control', 'shift', 'alt', 'meta', 'altgraph', 'os']);

// What several keys report alike – ^ and ´ of a German keyboard, an input method –: no key to tell apart (settings-keys, SK12).
const unclearKeys = new Set(['dead', 'process', 'unidentified']);

// Every dialog renders a .modal-backdrop; those of tabs in the background are mounted but not displayed.
const modalOpen = () => [...document.querySelectorAll('.modal-backdrop')].some(el => el.getClientRects().length > 0);

// A grid cell being edited in the visible tab, inline or in a popup (flags editor); the grids of tabs in the background
// are mounted but not displayed. Also asked by the tab bar before closing.
export const cellEditing = () => [...document.querySelectorAll('.ag-cell-inline-editing, .ag-cell-popup-editing')].some(el => el.getClientRects().length > 0);

/**
 * Something typed that .NET does not have yet: a grid cell being edited, or a visible Monaco editor whose last keys still
 * wait for its debounce (monaco.js) – closing the tab now would lose it (review WP-77).
 */
export const typing = () => cellEditing()
  || [...(globalThis.ferretSharpEditorTyping ?? [])].some(id => (document.getElementById(id)?.getClientRects().length ?? 0) > 0);

// Keys of Monaco's own (find, replace, undo, clipboard, …) that a global shortcut may also use (Ctrl+F is "find column").
// In a Monaco editor inside a dialog (LOB editor) they stay with the editor: .NET ignores shortcuts behind a dialog
// anyway, so taking them would only break the editor. Keys with a browser default (F5) are still taken. The settings
// warn about the same keys (Shortcuts.TakenFromEditors in FerretSharp.Core) – keep both in step. Ctrl+Enter ("apply
// filter", fixed) is Monaco's "insert line below" there.
const editorKeys = new Set([
  'ctrl+f', 'ctrl+h', 'f3', 'shift+f3', 'ctrl+z', 'ctrl+y', 'ctrl+shift+z', 'ctrl+a', 'ctrl+c', 'ctrl+x', 'ctrl+v',
  'ctrl+space', 'ctrl+d', 'ctrl+g', 'ctrl+shift+k', 'alt+arrowup', 'alt+arrowdown', 'ctrl+enter',
  'ctrl+arrowleft', 'ctrl+arrowright', 'ctrl+backspace', 'ctrl+delete', 'ctrl+home', 'ctrl+end', 'ctrl+arrowup', 'ctrl+arrowdown',
  'ctrl+shift+arrowup', 'ctrl+shift+arrowdown',
]);
const inPaneFilter = e => e.target instanceof Element && !!e.target.closest('.detail-pane .filterbar');
const inDialog = e => e.target instanceof Element && !!e.target.closest('.modal');
const inDialogEditor = e => e.target instanceof Element && !!e.target.closest('.modal .monaco-editor');

// Ctrl+F in a dialog with a Monaco editor, the focus outside it (small-ddl-search: DDL proposal, view definitions, LOB
// editor): the search of the first editor of the dialog in front opens – .NET ignores shortcuts behind a dialog, and the
// key did nothing until a click into the text. Monaco's own key, whatever "Find column" is bound to. False without one.
function findInDialog() {
  const host = topDialog()?.querySelector('.monaco-host[id]');
  if (!host) return false;
  import('./monaco.js').then(m => m.find(host.id)).catch(err => console.error('Find failed', err));
  return true;
}

function keyOf(e) {
  if (e.key === ' ') return 'space';
  if (e.key === '+') return 'plus';
  return e.key.toLowerCase();
}

// "ctrl+shift+alt+key" of a key event; null for a modifier pressed alone and a key that cannot be told apart.
export function comboOf(e) {
  if (!e.key || modifierKeys.has(e.key.toLowerCase()) || unclearKeys.has(e.key.toLowerCase())) return null;
  const parts = [];
  if (e.ctrlKey) parts.push('ctrl');
  if (e.shiftKey) parts.push('shift');
  if (e.altKey) parts.push('alt');
  parts.push(keyOf(e));
  return parts.join('+');
}

// Ends open cell editors, taking their values; resolves false if one was refused (grid.js registers it on load).
let finishEditing = null;

export function setEditFinisher(finish) {
  finishEditing = finish;
}

// takeEditFirst: combos that write or read the grid anew (Ctrl+S, commit, F5, "apply filters"). The value in an open cell editor
// goes to .NET first – the grid loads again, which cancelled the editor and lost the value (R4a; settings-keys, SK2).
export function register(dotnet, combos, takeEditFirst = []) {
  unregister();
  const wanted = new Set(combos);
  const editFirst = new Set(takeEditFirst);

  handler = e => {
    if (recording) return;
    const combo = comboOf(e);
    if (isBrowserKey(combo)) e.preventDefault(); // only the browser's own meaning goes: Monaco still finds with F3
    // In a cell editor Ctrl+Enter belongs to the grid (WP-59): it sets the value for all marked cells, or is an Enter.
    // As "apply filters" it reloaded the grid, and the typed value was lost.
    // In a dialog it is the dialog's ("Set value" in a long text; .NET ignores shortcuts behind one).
    if (combo === 'ctrl+enter' && (cellEditing() || inDialog(e))) return;
    // In the detail pane's filter bar "apply filters" applies the pane's rows (FilterBar.OnBarKeyDown); sent to .NET as a
    // global shortcut it applied the tab's edited rows instead (code review of small-detail-pane-filters).
    if (combo && combo === local.get('applyFilters') && inPaneFilter(e)) return;
    if (editorKeys.has(combo) && inDialogEditor(e)) return;
    if (combo === 'ctrl+f' && findInDialog()) {
      e.preventDefault();
      e.stopPropagation();
      return;
    }
    if (combo && wanted.has(combo)) {
      // Taken also while a dialog is open (.NET then ignores it): F5 would reload the whole WebView otherwise.
      e.preventDefault();
      e.stopPropagation();
      // One press, one action: held a moment too long, Ctrl+Enter ran the same INSERT again and again (settings-keys, SK1).
      if (e.repeat) return;
      // The third value only decides whether closing a tab asks first (typed but not taken yet).
      const send = () => dotnet.invokeMethodAsync('OnShortcut', combo, modalOpen(), typing());
      const fail = err => console.error('Shortcut failed', err);
      if (editFirst.has(combo) && finishEditing && !modalOpen() && cellEditing()) {
        // A refused value keeps its editor open with the reason: nothing is written or read then.
        finishEditing().then(taken => taken ? send() : null).catch(fail);
      } else {
        send().catch(fail);
      }
    }
  };

  document.addEventListener('keydown', handler, true);
  refuseFiles(document);
}

export function unregister() {
  if (handler) {
    document.removeEventListener('keydown', handler, true);
    handler = null;
  }
}

// Combos handled where they happen (name → combo or null), e.g. { form: 'alt+enter' } for grid.js.
export function setLocal(combos) {
  local.clear();
  for (const [name, combo] of Object.entries(combos)) local.set(name, combo);
}

export function localCombo(name) {
  return local.get(name) ?? null;
}

// The next key combination pressed (settings page): resolves with its text form, or null on Esc or cancelRecord.
// Global shortcuts rest meanwhile, and the key does nothing else.
export function record() {
  cancelRecord();
  return new Promise(resolve => {
    const listener = e => {
      e.preventDefault();
      e.stopPropagation();
      if (e.key === 'Escape' && !e.ctrlKey && !e.shiftKey && !e.altKey) {
        finish(null);
        return;
      }

      const combo = comboOf(e);
      if (combo) finish(combo);
    };
    const finish = combo => {
      window.removeEventListener('keydown', listener, true);
      recording = null;
      resolve(combo);
    };
    recording = { finish };
    window.addEventListener('keydown', listener, true);
  });
}

export function cancelRecord() {
  recording?.finish(null);
}
