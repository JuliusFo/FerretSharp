// Just enough of a page and of AG Grid to run the cell editors of the real grid.js in Node (ADR 0031: no npm packages).
// What a browser does to a value is what these tests are about, so the fake does it, too – as the HTML standard says:
// an <input> drops line breaks, a <textarea> reads CRLF as LF, a <select> takes only the value of an option it has.
// Not a browser: layout, focus rules and AG Grid's own behavior are checked in the app (docs/e2e-testing.md).

class FakeElement {
  constructor(tag) {
    this.tagName = tag.toUpperCase();
    this.children = [];
    this.parentElement = null;
    this.className = '';
    this.style = {};
    this.disabled = false;
    this.checked = false;
    this.attributes = new Map();
    this.listeners = new Map();
    this.ownText = '';
    this.ownValue = '';
  }

  get value() {
    if (this.tagName !== 'SELECT') return this.ownValue;
    return this.selected?.value ?? '';
  }

  set value(value) {
    const text = String(value ?? '');
    if (this.tagName === 'SELECT') this.selected = this.options.find(o => o.value === text) ?? null;
    else if (this.tagName === 'INPUT') this.ownValue = text.replace(/[\r\n]/g, '');
    else if (this.tagName === 'TEXTAREA') this.ownValue = text.replace(/\r\n?/g, '\n');
    else this.ownValue = text;
  }

  get options() { return this.children.filter(c => c.tagName === 'OPTION'); }
  get textContent() { return this.ownText + this.children.map(c => c.textContent).join(''); }
  set textContent(text) {
    this.replaceChildren();
    this.ownText = text;
  }

  setAttribute(name, value) { this.attributes.set(name, value); }
  append(...nodes) { nodes.forEach(n => this.appendChild(n)); }
  appendChild(node) {
    node.parentElement = this;
    this.children.push(node);
    // A list shows its first entry until one is chosen.
    if (this.tagName === 'SELECT' && node.tagName === 'OPTION' && !this.selected) this.selected = node;
    return node;
  }

  replaceChildren(...nodes) {
    this.children.forEach(c => { c.parentElement = null; });
    this.children = [];
    this.append(...nodes);
  }

  remove() {
    if (this.parentElement) this.parentElement.children = this.parentElement.children.filter(c => c !== this);
    this.parentElement = null;
  }

  descendants() { return this.children.flatMap(c => [c, ...c.descendants()]); }
  querySelectorAll(selector) {
    return this.descendants().filter(e => selector === 'input:checked' ? e.tagName === 'INPUT' && e.checked
      : selector.startsWith('.') ? e.className.split(' ').includes(selector.slice(1))
      : e.tagName === selector.toUpperCase());
  }

  querySelector(selector) { return this.querySelectorAll(selector)[0] ?? null; }
  addEventListener(type, listener) { this.listeners.set(type, [...(this.listeners.get(type) ?? []), listener]); }
  removeEventListener() { }
  getClientRects() { return [{}]; }
  getBoundingClientRect() { return { top: 0, bottom: 0, left: 0, right: 0 }; }
  focus() { document.activeElement = this; }
  select() { }
  setSelectionRange() { }

  /** The event at this element and up its parents, until a listener stops it. */
  async fire(type, event = {}) {
    let stopped = false;
    const e = { type, target: this, preventDefault() { }, stopPropagation() { stopped = true; }, ...event };
    for (let at = this; at && !stopped; at = at.parentElement) {
      for (const listener of at.listeners.get(type) ?? []) await listener(e);
    }
  }

  key(key, modifiers = {}) {
    return this.fire('keydown', { key, shiftKey: false, ctrlKey: false, altKey: false, metaKey: false, ...modifiers });
  }
}

const host = new FakeElement('div');

export function installPage() {
  const document = {
    activeElement: null, documentElement: new FakeElement('html'), body: new FakeElement('body'), visibilityState: 'visible',
    createElement: tag => new FakeElement(tag), getElementById: () => host, querySelector: () => null, querySelectorAll: () => [],
    addEventListener() { }, removeEventListener() { },
  };
  console.debug = () => { }; // grid.js notes calls to .NET that fail: some tests let them
  Object.assign(globalThis, {
    document,
    window: { matchMedia: () => ({ matches: false, addEventListener() { } }), getSelection: () => null, addEventListener() { }, removeEventListener() { } },
    getComputedStyle: () => ({ getPropertyValue: () => '' }),
  });
}

/**
 * The cell of a grid grid.js made, edited as AG Grid 36 does it with readOnlyEdit: the editor is made and attached; when
 * it ends, its value goes to onCellEditRequest – unless it was cancelled (the grid's stopEditing(true), Esc) or the editor
 * itself says so (isCancelAfterEnd). The editor's own params.stopEditing(true) is no cancel: its flag means "do not move on". AG Grid also keeps quiet where the value equals the cell's; this one does not, so a test sees it.
 */
export class EditedCell {
  /** @param grid grid.js; @param dotnet { method: (...args) => result }; @param meta the column; @param node the row. */
  constructor(grid, dotnet, meta, node = {}) {
    this.calls = [];
    this.selectedRows = [];
    this.node = { rowIndex: 0, rowPinned: null, data: { [meta.id]: 'as shown' }, setData(data) { this.data = data; }, ...node };
    const api = {
      isDestroyed: () => false, getEditingCells: () => [], stopEditing: cancel => this.end(cancel), startEditingCell: () => this.open(),
      getSelectedNodes: () => this.selectedRows.map(rowIndex => ({ rowIndex })), refreshInfiniteCache() { }, getAllDisplayedColumns: () => [], destroy() { },
    };
    this.api = api;
    globalThis.agGrid = {
      themeQuartz: { withPart() { return this; }, withParams() { return this; } },
      createGrid: (_, options) => {
        this.options = options;
        return api;
      },
    };
    const bridge = {
      invokeMethodAsync: async (method, ...args) => {
        this.calls.push([method, ...args]);
        return dotnet[method]?.(...args) ?? null;
      },
    };
    grid.create('grid', bridge, [{ category: 'Text', name: meta.id, editable: true, ...meta }],
      { sorts: [], firstRow: 0, editable: true, edit: true, texts: { noMember: '{0} (no member)', noFlag: 'none' } });
    this.column = { getColId: () => meta.id, getActualWidth: () => 100 };
  }

  async open(eventKey = null) {
    const { component, params } = this.options.columnDefs[0].cellEditorSelector();
    this.editor = new component();
    this.editor.init({
      ...params, node: this.node, data: this.node.data, column: this.column, api: this.api, eventKey, stopEditing: () => this.end(),
    });
    this.gui = this.editor.getGui();
    this.editor.afterGuiAttached();
    await settle();
  }

  end(cancel = false) {
    const editor = this.editor;
    this.editor = null;
    if (!editor || cancel || editor.isCancelAfterEnd()) return;
    this.options.onCellEditRequest({ column: this.column, node: this.node, data: this.node.data, newValue: editor.getValue() });
  }

  /** Leaves the cell as a click elsewhere or Tab does. */
  async leave() {
    this.end();
    await settle();
  }

  get isOpen() { return !!this.editor; }
  /** The text box, the list or the boxes of the open editor. */
  box(at = 0) { return this.gui.querySelectorAll('textarea').concat(this.gui.querySelectorAll('select'), this.gui.querySelectorAll('input'))[at]; }
  /** What reached .NET as an edit: [text, the text it was typed over]. */
  get edits() { return this.calls.filter(c => c[0] === 'OnCellEdit').map(c => c.slice(5)); }
}

/** Lets the answers of .NET and what follows them run. */
export const settle = () => new Promise(resolve => setTimeout(resolve, 5));
