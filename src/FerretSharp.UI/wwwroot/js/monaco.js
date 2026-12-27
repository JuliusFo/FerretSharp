// Bridge to the Monaco editor (vendored AMD build, ADR 0011) for the LINQ console and the SQL editor. Loads the editor
// once in the UI language (German texts for "de", Monaco's built-in English otherwise), follows light/dark, reports text
// changes to .NET, shows diagnostics as markers and asks .NET for completion items (SQL editor, LINQ console), for
// formatting (SQL editor, WP-111) and for inlay hints and quick fixes (SQL editor, WP-108). No logic and no texts here: what
// the user reads comes from .NET.

const base = './_content/FerretSharp.UI/lib/monaco/vs';
const editors = new Map();
const pendingTexts = new Map(); // element id → sends the text if a change is still waiting for the debounce
// Element ids of editors with typing not yet sent to .NET (the debounce): shortcuts.js reports them when a tab closes, so a
// script tab without changes .NET knows of does not close without asking right after typing (review WP-77).
const typing = new Set();
globalThis.ferretSharpEditorTyping = typing;
const startVersions = new Map(); // element id → the model's version when created (edited or not, reportEdits)
const replacing = new Set(); // element ids whose text is being replaced from .NET (replaceText): no change to report
const completions = new Map(); // model uri → { id, dotnet } of editors that ask .NET for completion items
const providers = new Set(); // languages with a registered completion provider
const hovers = new Map(); // model uri → { id, dotnet } of editors that ask .NET for hovers (WP-89)
const hoverProviders = new Set(); // languages with a registered hover provider
const formatProviders = new Map(); // element id → disposables of its formatting providers (WP-111)
const hintProviders = new Map(); // element id → { disposable, changed } of its inlay hints provider (WP-108)
const fixProviders = new Map(); // element id → disposable of its quick fix provider (WP-108)
const fixes = new Map(); // element id → Map(marker owner → [{ range, message, fix, fixTitle, fixFor }]) for the quick fixes (WP-108)
const media = window.matchMedia('(prefers-color-scheme: dark)');
let loading = null;

/**
 * Loads Monaco once per page (it is global). uiLanguage is the two-letter UI language; it is fixed for the page (switching
 * the language takes a restart), so the first editor decides.
 */
function load(uiLanguage) {
  if (window.monaco) return Promise.resolve(window.monaco);
  loading ??= (async () => {
    const style = document.createElement('link');
    style.rel = 'stylesheet';
    style.href = `${base}/editor/editor.main.css`;
    document.head.appendChild(style);
    // German UI texts: a plain script setting globals (no AMD module – asking the loader for it via 'vs/nls' never
    // completes), so it goes in before the editor. English is Monaco's built-in default.
    if (uiLanguage === 'de') await script(`${base}/nls/lang/de.js`);
    await script(`${base}/loader.js`);
    window.require.config({ paths: { vs: base } });
    return await new Promise((resolve, reject) => window.require(['vs/editor/editor.main'], () => resolve(window.monaco), reject));
  })();
  return loading;
}

function script(src) {
  return new Promise((resolve, reject) => {
    const element = document.createElement('script');
    element.src = src;
    element.onload = resolve;
    element.onerror = () => reject(new Error(`${src} could not be loaded.`));
    document.head.appendChild(element);
  });
}

function theme() { return media.matches ? 'vs-dark' : 'vs'; }

// PL/SQL colouring for the source of packages, procedures and triggers (WP-28): Monaco's own 'sql' follows T-SQL and
// knows neither ELSIF nor LOOP nor PACKAGE. Only tokens – no logic.
const plsqlKeywords = [
  'ACCESSIBLE', 'AFTER', 'AGGREGATE', 'ALL', 'ALTER', 'AND', 'ANY', 'ARRAY', 'AS', 'ASC', 'AUTHID', 'AUTONOMOUS_TRANSACTION',
  'BEFORE', 'BEGIN', 'BETWEEN', 'BODY', 'BULK', 'BY', 'CALL', 'CASE', 'CLOSE', 'COLLECT', 'COMMIT', 'COMPOUND', 'CONSTANT',
  'CONTINUE', 'CREATE', 'CROSS', 'CURRENT_USER', 'CURSOR', 'DECLARE', 'DEFAULT', 'DEFINER', 'DELETE', 'DESC', 'DETERMINISTIC',
  'DISTINCT', 'EACH', 'EDITIONABLE', 'ELSE', 'ELSIF', 'END', 'ERRORS', 'EXCEPTION', 'EXCEPTION_INIT', 'EXCEPTIONS', 'EXECUTE',
  'EXISTS', 'EXIT', 'FETCH', 'FOR', 'FORALL', 'FROM', 'FULL', 'FUNCTION', 'GOTO', 'GROUP', 'HAVING', 'IF', 'IMMEDIATE', 'IN',
  'INDEX', 'INDICES', 'INNER', 'INSERT', 'INSTEAD', 'INTERSECT', 'INTO', 'IS', 'JOIN', 'LEFT', 'LIKE', 'LIMIT', 'LOOP', 'MERGE',
  'MINUS', 'NEW', 'NOCOPY', 'NOT', 'NULL', 'OF', 'OLD', 'ON', 'OPEN', 'OR', 'ORDER', 'OTHERS', 'OUT', 'OUTER', 'OVER', 'PACKAGE',
  'PARALLEL_ENABLE', 'PARENT', 'PARTITION', 'PIPE', 'PIPELINED', 'PRAGMA', 'PRIOR', 'PROCEDURE', 'RAISE', 'RECORD', 'REF',
  'REFERENCING', 'REPLACE', 'RESULT_CACHE', 'RETURN', 'RETURNING', 'REVERSE', 'RIGHT', 'ROLLBACK', 'ROW', 'ROWTYPE', 'SAVEPOINT',
  'SELECT', 'SERIALLY_REUSABLE', 'SET', 'SQL', 'STATEMENT', 'SUBTYPE', 'TABLE', 'THEN', 'TO', 'TRIGGER', 'TYPE', 'UNION', 'UPDATE',
  'USING', 'VALUES', 'VARRAY', 'VIEW', 'WHEN', 'WHERE', 'WHILE', 'WITH', 'WRAPPED',
];
const plsqlTypes = [
  'BFILE', 'BINARY_DOUBLE', 'BINARY_FLOAT', 'BINARY_INTEGER', 'BLOB', 'BOOLEAN', 'CHAR', 'CLOB', 'DATE', 'DECIMAL', 'FLOAT',
  'INTEGER', 'INTERVAL', 'LONG', 'NATURAL', 'NCHAR', 'NCLOB', 'NUMBER', 'NVARCHAR2', 'PLS_INTEGER', 'POSITIVE', 'RAW', 'ROWID',
  'SIMPLE_INTEGER', 'SYS_REFCURSOR', 'TIMESTAMP', 'UROWID', 'VARCHAR', 'VARCHAR2', 'XMLTYPE',
];
const plsqlConstants = ['TRUE', 'FALSE', 'SQLCODE', 'SQLERRM', 'SYSDATE', 'SYSTIMESTAMP', 'USER'];

function registerPlSql(monaco) {
  if (monaco.languages.getLanguages().some(l => l.id === 'plsql')) return;
  monaco.languages.register({ id: 'plsql' });
  monaco.languages.setLanguageConfiguration('plsql', {
    comments: { lineComment: '--', blockComment: ['/*', '*/'] },
    brackets: [['(', ')']],
  });
  monaco.languages.setMonarchTokensProvider('plsql', {
    ignoreCase: true,
    keywords: plsqlKeywords,
    typeKeywords: plsqlTypes,
    constants: plsqlConstants,
    tokenizer: {
      root: [
        [/--.*$/, 'comment'],
        [/\/\*/, 'comment', '@comment'],
        [/[qQ]'\[/, 'string', '@qBracket'],
        [/[qQ]'\(/, 'string', '@qParen'],
        [/[qQ]'\{/, 'string', '@qBrace'],
        [/[qQ]'</, 'string', '@qAngle'],
        [/[nN]?'/, 'string', '@string'],
        [/"[^"]*"/, 'identifier'],
        [/:[a-zA-Z_][\w$#]*/, 'variable'],
        [/\d+(\.\d+)?([eE][+-]?\d+)?/, 'number'],
        [/[a-zA-Z_][\w$#]*/, { cases: { '@keywords': 'keyword', '@typeKeywords': 'type', '@constants': 'constant', '@default': 'identifier' } }],
        [/[;,.()]/, 'delimiter'],
        [/:=|=>|\|\||<>|!=|<=|>=|[=<>+\-*/%]/, 'operator'],
      ],
      comment: [[/\*\//, 'comment', '@pop'], [/./, 'comment']],
      string: [[/''/, 'string'], [/'/, 'string', '@pop'], [/[^']+/, 'string']],
      qBracket: [[/\]'/, 'string', '@pop'], [/./, 'string']],
      qParen: [[/\)'/, 'string', '@pop'], [/./, 'string']],
      qBrace: [[/\}'/, 'string', '@pop'], [/./, 'string']],
      qAngle: [[/>'/, 'string', '@pop'], [/./, 'string']],
    },
  });
}

// JSON in a CLOB (LOB editor): Monarch colouring like Monaco's own JSON (keys and values apart, same theme colours via the
// '.json' postfix), without its language service – that would start a worker of the trimmed build (lib/monaco/README.md).
function registerJson(monaco) {
  if (monaco.languages.getLanguages().some(l => l.id === 'fs-json')) return;
  monaco.languages.register({ id: 'fs-json' });
  monaco.languages.setLanguageConfiguration('fs-json', {
    brackets: [['{', '}'], ['[', ']']],
    autoClosingPairs: [{ open: '{', close: '}' }, { open: '[', close: ']' }, { open: '"', close: '"', notIn: ['string'] }],
  });
  monaco.languages.setMonarchTokensProvider('fs-json', {
    tokenPostfix: '.json',
    tokenizer: {
      root: [
        [/"(?:[^"\\]|\\.)*"(?=\s*:)/, 'string.key'],
        [/"(?:[^"\\]|\\.)*"/, 'string.value'],
        [/-?\d+(\.\d+)?([eE][+-]?\d+)?/, 'number'],
        [/\b(?:true|false|null)\b/, 'keyword'],
        [/[{}[\]]/, '@brackets'],
        [/[,:]/, 'delimiter'],
      ],
    },
  });
}

/** Registers the languages FerretSharp colours itself; Monaco's own ('sql', 'xml', 'csharp' …) need nothing. */
function registerLanguage(monaco, language) {
  if (language === 'plsql') registerPlSql(monaco);
  if (language === 'fs-json') registerJson(monaco);
}

media.addEventListener('change', () => { if (window.monaco) window.monaco.editor.setTheme(theme()); });

/**
 * Creates an editor in the element. options: { language, minimal (no line numbers/minimap, for the variables),
 * placeholder, readOnly (view only), readOnlyMessage (the hint when typing in it), wordWrap (long lines wrap at the
 * edge), lineFeed (new line breaks are \n unless the text has \r\n), reportEdits (see below), uiLanguage (Monaco's own
 * texts, see load), contextActions ([{ id, label }] at the top of the context menu, run through OnContextAction(id,
 * actionId)), fitHeight (the height follows the lines, see fitHeight) }. Text changes reach .NET through OnTextChanged(id, text), debounced; with reportEdits only
 * OnEdited(id, edited, length) – a value editor (LOB) takes the text itself before a decision (getEditedText).
 */
export async function create(elementId, dotnet, text, options) {
  const monaco = await load(options.uiLanguage);
  registerLanguage(monaco, options.language);
  destroy(elementId);
  const element = document.getElementById(elementId);
  if (!element) return;
  const field = !!options.field;
  const editor = monaco.editor.create(element, {
    readOnly: !!options.readOnly,
    domReadOnly: !!options.readOnly,
    readOnlyMessage: options.readOnlyMessage ? { value: options.readOnlyMessage } : undefined,
    // Monaco hides markers in read-only editors by default ('editable'); the compile errors must show.
    renderValidationDecorations: 'on',
    value: text ?? '',
    language: options.language ?? 'csharp',
    theme: theme(),
    automaticLayout: true,
    minimap: { enabled: false },
    lineNumbers: options.minimal || field ? 'off' : 'on',
    glyphMargin: false,
    folding: !options.minimal && !field,
    lineDecorationsWidth: options.minimal || field ? 8 : 10,
    scrollBeyondLastLine: false,
    renderLineHighlight: options.minimal || field ? 'none' : 'line',
    // A field (the condition of a table tab, WP-79): no rulers, a vertical scrollbar only past its highest size.
    overviewRulerLanes: field ? 0 : undefined,
    hideCursorInOverviewRuler: field,
    // The wheel goes on to the page where the editor has nothing to scroll (a field; read-only SQL in a scrolling page, review).
    scrollbar: field ? { horizontal: 'hidden', vertical: 'auto', alwaysConsumeMouseWheel: false }
      : options.fitHeight ? { alwaysConsumeMouseWheel: false } : undefined,
    // Read-only SQL as high as its lines (fitHeight): some room above and below like the SQL blocks; no ruler border on a short text.
    padding: field ? { top: 5, bottom: 5 } : options.fitHeight ? { top: 8, bottom: 8 } : undefined,
    overviewRulerBorder: !options.fitHeight,
    fontFamily: '"Cascadia Mono", "Cascadia Code", Consolas, monospace',
    fontSize: 13,
    tabSize: 4,
    wordWrap: options.wordWrap ? 'on' : 'off',
    fixedOverflowWidgets: true,
    placeholder: options.placeholder ?? undefined,
    // A script's header lines are comments (WP-89): suggestions while typing there too; .NET answers only on a header line.
    quickSuggestions: options.commentSuggestions ? { other: true, comments: true, strings: false } : undefined,
    // 'prompt' asked with a native English dialog and removed U+2028/U+2029 on OK – they are text like any other here.
    unusualLineTerminators: 'off',
  });
  // A text without line breaks gets the platform's \r\n for new ones; a text with \n keeps it, one with \r\n as well.
  if (options.lineFeed && !(text ?? '').includes('\r\n')) editor.getModel().setEOL(monaco.editor.EndOfLineSequence.LF);
  // Creating the model already rewrites the text (one kind of line end, no BOM): only an edit after this counts.
  startVersions.set(elementId, editor.getModel().getAlternativeVersionId());
  let timer = null;
  const send = () => {
    timer = null;
    typing.delete(elementId);
    const sent = options.reportEdits
      ? dotnet.invokeMethodAsync('OnEdited', elementId, isEdited(elementId, editor), editor.getModel().getValueLength())
      : dotnet.invokeMethodAsync('OnTextChanged', elementId, editor.getValue());
    sent.catch(err => console.error('Text not sent', err));
  };
  editor.onDidChangeModelContent(() => {
    if (replacing.has(elementId)) return;
    clearTimeout(timer);
    typing.add(elementId);
    timer = setTimeout(send, 250);
  });
  // destroy sends what was typed in the last 250 ms instead of dropping it, and no timer runs on a disposed editor (R4a).
  pendingTexts.set(elementId, () => {
    if (timer !== null) {
      clearTimeout(timer);
      send();
    }
  });
  // Own entries ('0_ferret' sorts before Monaco's groups); .NET runs them (OnContextAction) and reports its own errors.
  (options.contextActions ?? []).forEach((action, index) => keep(elementId, editor.addAction({
    id: `ferretsharp.${action.id}`,
    label: action.label,
    contextMenuGroupId: '0_ferret',
    contextMenuOrder: index,
    run: () => dotnet.invokeMethodAsync('OnContextAction', elementId, action.id).catch(err => console.error('Action not run', err)),
  })));
  // Enter carries the text: a change still waiting for the debounce would arrive after it. .NET takes it as the new text.
  if (field) makeField(elementId, element, editor, () => {
    clearTimeout(timer);
    timer = null;
    typing.delete(elementId);
    dotnet.invokeMethodAsync('OnFieldEnter', elementId, editor.getValue()).catch(err => console.error('Enter not sent', err));
  });
  if (options.fitHeight && !field) fitHeight(element, editor);
  editors.set(elementId, editor);
  if (options.completion) {
    completions.set(editor.getModel().uri.toString(), { id: elementId, dotnet });
    registerProvider(monaco, options.language ?? 'csharp');
  }
  if (options.hover) {
    hovers.set(editor.getModel().uri.toString(), { id: elementId, dotnet });
    registerHoverProvider(monaco, options.language ?? 'csharp');
  }
  if (options.format) registerFormatting(monaco, elementId, editor, dotnet);
  if (options.inlayHints) registerInlayHints(monaco, elementId, editor, dotnet);
  if (options.quickFixes) registerQuickFixes(monaco, elementId, editor);
}

/**
 * A one-line field that grows with its lines up to fieldMaxLines (the condition of a table tab, WP-79): Enter hands the text to
 * .NET (OnFieldEnter, with the text – the debounce may still hold it) unless the completion list is open, Shift+Enter starts a new
 * line.
 */
const fieldMaxLines = 8;
function makeField(elementId, element, editor, enter) {
  const lineHeight = () => editor.getOption(window.monaco.editor.EditorOption.lineHeight);
  const fit = () => {
    // The host's border (border-box) comes on top of what Monaco needs for the lines and its padding.
    const height = Math.min(editor.getContentHeight(), lineHeight() * fieldMaxLines + 10) + 2;
    if (element.style.height !== `${height}px`) {
      element.style.height = `${height}px`;
      editor.layout();
    }
  };
  editor.onDidContentSizeChange(fit);
  fit();
  // A key is bound in the keybinding service all editors share, not in this editor (review of WP-79: Enter in the SQL editor
  // applied the condition of the field made last). A context key of this editor alone limits it to this field.
  const key = `fsConditionField${++fieldCount}`;
  editor.createContextKey(key, true);
  const when = `${key} && !suggestWidgetVisible`;
  const keys = window.monaco.KeyCode;
  bindKey(elementId, `${key}.enter`, keys.Enter, enter, when);
  bindKey(elementId, `${key}.line`, window.monaco.KeyMod.Shift | keys.Enter, () => editor.trigger('keyboard', 'type', { text: '\n' }), when);
}
let fieldCount = 0;

/**
 * What Monaco registers beside an editor – commands, keys, menu entries –, let go in destroy: disposing the editor leaves them, and
 * their handlers kept every closed editor with its DOM until the page was loaded anew (deep review 3.84.0 long-run, LM1).
 */
const registered = new Map();
function keep(elementId, disposable) {
  registered.set(elementId, [...(registered.get(elementId) ?? []), disposable]);
}

/** Binds a key for the editors where <when> holds; unlike editor.addCommand it can be taken back. */
function bindKey(elementId, name, keybinding, run, when) {
  const command = `ferretsharp.key.${name}`;
  keep(elementId, window.monaco.editor.registerCommand(command, () => run()));
  keep(elementId, window.monaco.editor.addKeybindingRules([{ keybinding, command, when }]));
}

/**
 * The host as high as the lines (read-only SQL, DDL view): CSS caps it (max-height, or a flex parent that shrinks it), then
 * the editor scrolls itself – its search reveals hits only inside the editor. The least height is that of the lines up to
 * fitMinHeight, so a short text gets no empty space below and a long one keeps some lines when the parent shrinks it.
 */
const fitMinHeight = 160;
function fitHeight(element, editor) {
  const fit = () => {
    // The host's border (border-box) comes on top of what Monaco needs for the lines and a horizontal scrollbar.
    const height = editor.getContentHeight() + 2;
    if (element.style.height !== `${height}px`) {
      element.style.height = `${height}px`;
      element.style.minHeight = `${Math.min(height, fitMinHeight)}px`;
      editor.layout();
    }
  };
  editor.onDidContentSizeChange(fit);
  fit();
}

function rangeOf(model, start, end) {
  const from = model.getPositionAt(start);
  const to = model.getPositionAt(end);
  return { startLineNumber: from.lineNumber, startColumn: from.column, endLineNumber: to.lineNumber, endColumn: to.column };
}

/** One provider per language; it asks the .NET side of the editor whose model is being edited. */
function registerProvider(monaco, language) {
  if (providers.has(language)) return;
  providers.add(language);
  const kinds = monaco.languages.CompletionItemKind;
  const kindOf = {
    // SQL editor
    Table: kinds.Class, View: kinds.Interface, Synonym: kinds.Reference, Column: kinds.Field, Keyword: kinds.Keyword,
    // LINQ console
    Property: kinds.Property, Field: kinds.Field, Method: kinds.Method, ExtensionMethod: kinds.Function, Class: kinds.Class,
    Struct: kinds.Struct, Interface: kinds.Interface, Enum: kinds.Enum, EnumMember: kinds.EnumMember, Variable: kinds.Variable,
    Namespace: kinds.Module, Event: kinds.Event,
  };
  monaco.languages.registerCompletionItemProvider(language, {
    // '@' starts a header line of a SQL script (WP-89); in C# it starts a verbatim string.
    triggerCharacters: language === 'sql' ? ['.', '@'] : ['.'],
    provideCompletionItems: async (model, position) => {
      const target = completions.get(model.uri.toString());
      if (!target) return { suggestions: [] };
      const word = model.getWordUntilPosition(position);
      const range = { startLineNumber: position.lineNumber, endLineNumber: position.lineNumber, startColumn: word.startColumn, endColumn: word.endColumn };
      let items = [];
      try {
        items = await target.dotnet.invokeMethodAsync('OnComplete', target.id, model.getValue(), model.getOffsetAt(position));
      } catch (err) {
        console.debug('Completion not received', err); // .NET reports its own errors (GuardAsync); this is the interop
        return { suggestions: [] };
      }
      return {
        // sortText keeps the order .NET chose (columns in schema order); Monaco still ranks by how well they match.
        // With an offset .NET says what the item replaces – and what is typed there filters it: Monaco's word ends at ", $ and #.
        suggestions: items.map((i, index) => ({
          filterText: i.start == null ? undefined : (model.getValue()[i.start] === '"' ? '"' : '') + i.label,
          label: { label: i.label, description: i.detail ?? undefined },
          kind: kindOf[i.kind] ?? kinds.Text,
          insertText: i.insertText,
          detail: i.detail ?? undefined,
          sortText: `${i.rank}${String(index).padStart(5, '0')}`,
          range: i.start == null ? range : rangeOf(model, i.start, i.end),
        })),
      };
    },
  });
}

/** One hover provider per language; it asks the .NET side of the editor whose model is hovered (WP-89). */
function registerHoverProvider(monaco, language) {
  if (hoverProviders.has(language)) return;
  hoverProviders.add(language);
  monaco.languages.registerHoverProvider(language, {
    provideHover: async (model, position) => {
      const target = hovers.get(model.uri.toString());
      if (!target) return null;
      let hover = null;
      try {
        hover = await target.dotnet.invokeMethodAsync('OnHover', target.id, model.getValue(), model.getOffsetAt(position));
      } catch (err) {
        console.debug('Hover not received', err);
        return null;
      }
      if (!hover) return null;
      const from = model.getPositionAt(hover.start);
      const to = model.getPositionAt(hover.start + hover.length);
      return {
        range: new monaco.Range(from.lineNumber, from.column, to.lineNumber, to.column),
        // Untrusted Markdown: no HTML, no command links – names in it come from the user's files.
        contents: hover.paragraphs.map(value => ({ value, isTrusted: false, supportHtml: false })),
      };
    },
  });
}

/**
 * Formatting for one editor (WP-111): "Format Document" and "Format Selection" (context menu; Ctrl+K Ctrl+F never completes: shortcuts.js takes Ctrl+F) ask .NET for
 * edits by offsets; Monaco applies them as one undo step. Which statements change and how is decided in .NET (SqlFormat), the
 * formatting itself in sqlFormat.js. The providers are registered for this editor's model alone (scheme and path, both from
 * its URI): registered per language, every other SQL editor (the condition field) offered a "Format Document" that did
 * nothing (review WP-111). Shift+Alt+F formats the selection if there is one, else the whole script.
 */
function registerFormatting(monaco, elementId, editor, dotnet) {
  const uri = editor.getModel().uri;
  const selector = { scheme: uri.scheme, pattern: uri.fsPath };
  const edits = async (model, start, end) => {
    let result = [];
    try {
      result = await dotnet.invokeMethodAsync('OnFormat', elementId, model.getValue(), start, end);
    } catch (err) {
      console.debug('Formatting not received', err); // .NET reports its own errors (GuardAsync); this is the interop
      return [];
    }
    return result.map(e => ({
      range: monaco.Range.fromPositions(model.getPositionAt(e.start), model.getPositionAt(e.start + e.length)),
      text: e.text,
    }));
  };
  formatProviders.set(elementId, [
    monaco.languages.registerDocumentFormattingEditProvider(selector, {
      provideDocumentFormattingEdits: model => edits(model, 0, 0),
    }),
    monaco.languages.registerDocumentRangeFormattingEditProvider(selector, {
      provideDocumentRangeFormattingEdits: (model, range) => edits(model, model.getOffsetAt(range.getStartPosition()), model.getOffsetAt(range.getEndPosition())),
    }),
  ]);
  // Shift+Alt+F is Monaco's "Format Document"; here the selection if there is one, else the whole script (what Monaco's
  // "editor.action.format" does for the focused editor). A key is bound for all editors: a context key of this editor
  // limits it (see makeField).
  const key = `fsFormatting${++formattingCount}`;
  editor.createContextKey(key, true);
  bindKey(elementId, `${key}.format`, monaco.KeyMod.Shift | monaco.KeyMod.Alt | monaco.KeyCode.KeyF,
    () => editor.getAction(editor.getSelection()?.isEmpty() === false ? 'editor.action.formatSelection' : 'editor.action.formatDocument')?.run(),
    key);
}
let formattingCount = 0;

/** The selector of this editor's model alone (see registerFormatting): a provider per language would serve every SQL editor. */
function selectorOf(editor) {
  const uri = editor.getModel().uri;
  return { scheme: uri.scheme, pattern: uri.fsPath };
}

/**
 * Inlay hints for one editor (WP-108: the enum member after a literal): Monaco asks for the visible range, .NET answers with
 * offsets and labels. refreshInlayHints makes Monaco ask again (a setting changed).
 */
function registerInlayHints(monaco, elementId, editor, dotnet) {
  const changed = new monaco.Emitter();
  const disposable = monaco.languages.registerInlayHintsProvider(selectorOf(editor), {
    onDidChangeInlayHints: changed.event,
    provideInlayHints: async (model, range) => {
      let hints = [];
      try {
        hints = await dotnet.invokeMethodAsync('OnInlayHints', elementId, model.getValue(),
          model.getOffsetAt(range.getStartPosition()), model.getOffsetAt(range.getEndPosition()));
      } catch (err) {
        console.debug('Inlay hints not received', err); // .NET reports its own errors (GuardAsync); this is the interop
      }
      return {
        hints: hints.map(h => ({ position: model.getPositionAt(h.offset), label: h.label, kind: monaco.languages.InlayHintKind.Type, paddingLeft: true })),
        dispose: () => {},
      };
    },
  });
  hintProviders.set(elementId, { disposable, changed });
}

/** Monaco asks for the inlay hints of the editor again. */
export function refreshInlayHints(elementId) {
  hintProviders.get(elementId)?.changed.fire();
}

/**
 * Quick fixes for one editor (WP-108): a marker set with a fix (setOffsetMarkers) offers it at the light bulb and with Ctrl+.
 * The fix and its title come from .NET; here only the marker is matched to its fix by range and message, and offered only
 * while the range still holds the text the fix was made for (marks do not move with edits, review WP-108, 5).
 */
function registerQuickFixes(monaco, elementId, editor) {
  fixProviders.set(elementId, monaco.languages.registerCodeActionProvider(selectorOf(editor), {
    provideCodeActions: (model, range, context) => {
      const known = [...(fixes.get(elementId)?.values() ?? [])].flat();
      const actions = context.markers.flatMap(marker => known
        .filter(f => f.message === marker.message && monaco.Range.equalsRange(f.range, marker)
          && (f.fixFor == null || model.getValueInRange(f.range) === f.fixFor))
        .map(f => ({
          title: f.fixTitle,
          kind: 'quickfix',
          diagnostics: [marker],
          isPreferred: true,
          edit: { edits: [{ resource: model.uri, textEdit: { range: f.range, text: f.fix }, versionId: model.getVersionId() }] },
        })));
      return { actions, dispose: () => {} };
    },
  }, { providedCodeActionKinds: ['quickfix'] }));
}

/** Text, selection and cursor as offsets: what Ctrl+Enter runs is decided in .NET. */
export function getRunContext(elementId) {
  const editor = editors.get(elementId);
  if (!editor) return null;
  const model = editor.getModel();
  const selection = editor.getSelection();
  return {
    text: model.getValue(),
    start: model.getOffsetAt(selection.getStartPosition()),
    end: model.getOffsetAt(selection.getEndPosition()),
  };
}

/** Briefly highlights the statement that runs. */
export function flash(elementId, start, length) {
  const editor = editors.get(elementId);
  if (!editor || !window.monaco) return;
  const model = editor.getModel();
  const range = window.monaco.Range.fromPositions(model.getPositionAt(start), model.getPositionAt(start + length));
  const decorations = editor.createDecorationsCollection([{ range, options: { className: 'fs-ran-statement', isWholeLine: false } }]);
  setTimeout(() => decorations.clear(), 900);
}

/**
 * Markers by text offsets: [{ start, length, severity: 'error'|'warning'|'info', message, fix?, fixTitle?, fixFor? }]. owner: marks
 * of one owner replace only that owner's (a run's errors, the header marks while typing). A fix is offered as a quick fix
 * (registerQuickFixes).
 */
export function setOffsetMarkers(elementId, markers, owner) {
  const editor = editors.get(elementId);
  if (!editor || !window.monaco) return;
  const model = editor.getModel();
  const severity = window.monaco.MarkerSeverity;
  const shown = (markers ?? []).map(m => {
    const from = model.getPositionAt(m.start);
    const to = model.getPositionAt(m.start + Math.max(1, m.length));
    return {
      startLineNumber: from.lineNumber, startColumn: from.column, endLineNumber: to.lineNumber, endColumn: to.column,
      severity: m.severity === 'error' ? severity.Error : m.severity === 'info' ? severity.Info : severity.Warning, message: m.message,
      fix: m.fix, fixTitle: m.fixTitle, fixFor: m.fixFor,
    };
  });
  const byOwner = fixes.get(elementId) ?? new Map();
  byOwner.set(owner ?? 'ferretsharp', shown.filter(m => m.fix != null).map(m => ({
    range: new window.monaco.Range(m.startLineNumber, m.startColumn, m.endLineNumber, m.endColumn), message: m.message, fix: m.fix, fixTitle: m.fixTitle,
    fixFor: m.fixFor,
  })));
  fixes.set(elementId, byOwner);
  window.monaco.editor.setModelMarkers(model, owner ?? 'ferretsharp', shown.map(({ fix, fixTitle, fixFor, ...marker }) => marker));
}

/** Puts the cursor at a text offset, shows it and focuses the editor. */
export function revealOffset(elementId, offset) {
  const editor = editors.get(elementId);
  if (!editor) return;
  const position = editor.getModel().getPositionAt(offset);
  editor.setPosition(position);
  editor.revealPositionInCenterIfOutsideViewport(position);
  editor.focus();
}

/** Selects text by offsets, shows it and focuses the editor (a result's statement taken back, WP-81). */
export function selectRange(elementId, start, length) {
  const editor = editors.get(elementId);
  if (!editor || !window.monaco) return;
  const model = editor.getModel();
  const range = window.monaco.Range.fromPositions(model.getPositionAt(start), model.getPositionAt(start + length));
  editor.setSelection(range);
  editor.revealRangeInCenterIfOutsideViewport(range);
  editor.focus();
}

/** Puts the cursor at the end of the text, shows it and focuses the editor (a SQL tab just opened, WP-73). */
export function focusEnd(elementId) {
  const editor = editors.get(elementId);
  if (!editor) return;
  editor.layout(); // the tab may just have become visible
  const model = editor.getModel();
  const position = model.getPositionAt(model.getValueLength());
  editor.setPosition(position);
  editor.revealPositionInCenterIfOutsideViewport(position);
  editor.focus();
}

/** Replaces the whole text (e.g. after adding suggested declarations), keeping undo. */
export function setText(elementId, text) {
  const editor = editors.get(elementId);
  if (!editor) return;
  const model = editor.getModel();
  editor.executeEdits('ferretsharp', [{ range: model.getFullModelRange(), text: text ?? '' }]);
  editor.pushUndoStop();
}

/**
 * Replaces the text of a read-only editor (setText's edits do nothing there), keeping the open search: a new text, not an
 * edit – nothing goes to .NET, and closing the tab right after does not count it as typing.
 */
export function replaceText(elementId, text) {
  const editor = editors.get(elementId);
  if (!editor) return;
  replacing.add(elementId);
  try {
    editor.getModel().setValue(text ?? '');
  } finally {
    replacing.delete(elementId);
  }
}

export function getText(elementId) {
  return editors.get(elementId)?.getValue() ?? null;
}

/** Undo back to the start counts as not edited, as Monaco's own version id does. */
function isEdited(elementId, editor) {
  return editor.getModel().getAlternativeVersionId() !== startVersions.get(elementId);
}

/** The text if it was edited since the editor was created, with a BOM it had; null if not (or no editor). */
export function getEditedText(elementId) {
  const editor = editors.get(elementId);
  return editor && isEdited(elementId, editor) ? editor.getModel().getValue(undefined, true) : null;
}

/** Diagnostics: [{ line, column, endLine, endColumn, severity: 'error'|'warning', message }] (1-based). */
export function setMarkers(elementId, markers) {
  const editor = editors.get(elementId);
  if (!editor || !window.monaco) return;
  const severity = window.monaco.MarkerSeverity;
  window.monaco.editor.setModelMarkers(editor.getModel(), 'ferretsharp', (markers ?? []).map(m => ({
    startLineNumber: m.line, startColumn: m.column, endLineNumber: m.endLine, endColumn: Math.max(m.endColumn, m.column + 1),
    severity: m.severity === 'error' ? severity.Error : severity.Warning, message: m.message,
  })));
}

/** Puts the cursor at a position and focuses the editor (click on a diagnostic). */
export function reveal(elementId, line, column) {
  const editor = editors.get(elementId);
  if (!editor) return;
  editor.layout(); // the view may just have become visible (PL/SQL tab switched to this part)
  editor.setPosition({ lineNumber: line, column });
  editor.revealLineInCenterIfOutsideViewport(line);
  editor.focus();
}

/** Long lines wrap at the edge of the editor or scroll sideways. */
export function setWordWrap(elementId, on) {
  editors.get(elementId)?.updateOptions({ wordWrap: on ? 'on' : 'off' });
}

/** Other colouring for the same text (LOB editor: text, JSON, XML). */
export function setLanguage(elementId, language) {
  const editor = editors.get(elementId);
  if (!editor || !window.monaco) return;
  registerLanguage(window.monaco, language);
  window.monaco.editor.setModelLanguage(editor.getModel(), language);
}

/** Ctrl+F is a global shortcut (column search); in the console it opens the editor's find widget. */
export function find(elementId) {
  const editor = editors.get(elementId);
  if (!editor) return;
  editor.focus();
  editor.getAction('actions.find')?.run();
}

export function destroy(elementId) {
  registered.get(elementId)?.forEach(d => d.dispose());
  registered.delete(elementId);
  pendingTexts.get(elementId)?.();
  pendingTexts.delete(elementId);
  typing.delete(elementId);
  startVersions.delete(elementId);
  formatProviders.get(elementId)?.forEach(d => d.dispose());
  formatProviders.delete(elementId);
  hintProviders.get(elementId)?.disposable.dispose();
  hintProviders.get(elementId)?.changed.dispose();
  hintProviders.delete(elementId);
  fixProviders.get(elementId)?.dispose();
  fixProviders.delete(elementId);
  fixes.delete(elementId);
  const editor = editors.get(elementId);
  if (editor) {
    const model = editor.getModel();
    if (model) {
      completions.delete(model.uri.toString());
      hovers.delete(model.uri.toString());
    }
    model?.dispose();
    editor.dispose();
    editors.delete(elementId);
  }
}
