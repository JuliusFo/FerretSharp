// What the browser under the page would do by itself and FerretSharp must not (deep review 3.84.0 app-host).

// Keys of the browser, not of the app: loading the page anew threw away what was typed, without a question (AH2) – also F5 once
// "Refresh" is on another key –; print and "find on page" open windows of the browser. The zoom keys stay.
const browserKeys = new Set([
  'f5', 'ctrl+f5', 'shift+f5', 'ctrl+shift+f5', 'ctrl+r', 'ctrl+shift+r',
  'browserrefresh', 'ctrl+p', 'ctrl+shift+p', 'ctrl+s', 'ctrl+f', 'f3', 'shift+f3', 'ctrl+g', 'ctrl+shift+g',
]);

export function isBrowserKey(combo) {
  return browserKeys.has(combo);
}

const noText = ['checkbox', 'radio', 'button', 'submit', 'range', 'color', 'file'];
const isField = target => {
  const field = target instanceof Element ? target.closest('input, textarea, .monaco-editor, [contenteditable="true"]') : null;
  const input = field?.classList?.contains('monaco-editor') ? field.querySelector('textarea, [contenteditable="true"]') : field;
  return !!input && !input.readOnly && !input.disabled && input.getAttribute?.('aria-readonly') !== 'true' && !noText.includes(input.type);
};

// A dragged link goes the same way as a file, whatever program it names; a field takes its text.
function leavesThePage(e) {
  const types = Array.from(e.dataTransfer?.types ?? []);
  return types.includes('Files') || (types.includes('text/uri-list') && !isField(e.target));
}

function refuse(e) {
  if (!leavesThePage(e)) return; // dragged text and tabs go on
  e.preventDefault();
  e.stopPropagation();
  e.dataTransfer.dropEffect = 'none';
}

// A file dragged onto the window would be opened by Windows – a program started (AH1): the browser asks for a new window, and
// the BlazorWebView opens that with the default program, past the filter for links in HostPage.
export function refuseFiles(target) {
  for (const type of ['dragenter', 'dragover', 'drop']) target.addEventListener(type, refuse, true);
}
