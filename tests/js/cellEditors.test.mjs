// Round trip of the grid's cell editors (backlog R24): opened and left without a change, a cell keeps its value – whatever
// a text box, a list or check boxes make of it. Runs the real grid.js on a fake page (fakePage.mjs). What .NET does with a
// text that comes back as it was: TableGridStateTests.A_cell_left_as_it_was_loaded_stays_as_it_is.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { EditedCell, installPage, settle } from './fakePage.mjs';

installPage();
const grid = await import('../../src/FerretSharp.UI/wwwroot/js/grid.js');

const accepts = { ValidateEdit: () => null, OnCellEdit: () => ({ row: {}, error: null }) };
const members = [{ value: '1', label: 'Neu (1)' }, { value: '2', label: 'Aktiv (2)' }];
const flag = (value, checked) => ({ value: String(value), label: `F${value} (${value})`, name: `F${value}`, checked });

const textCell = (text, meta = {}, node = {}) => new EditedCell(grid, { ...accepts, GetEditText: () => text }, { id: 'c0', nullable: true, ...meta }, node);
const listCell = (text, meta = {}) => textCell(text, { options: members, ...meta });
const flagsCell = (edit, more = {}) => new EditedCell(grid, { ...accepts, GetFlagsEdit: () => edit, ...more }, { id: 'c0', options: members, flags: true });

const lineBreaks = { data: { c0: 'as shown', __ml: ['c0'] } };
const cells = {
  'a text': () => textCell('Meier'),
  'NULL': () => textCell(''),
  'blanks at the ends': () => textCell('  Meier '),
  'Windows line breaks': () => textCell('a\r\nb\r\n', {}, lineBreaks),
  'line breaks in a long column': () => textCell('a\nb', { multiline: true }),
  // Without __ml from .NET the box of one line drops the breaks – unchanged it still writes nothing.
  'a line break nobody announced': () => textCell('a\r\nb'),
  'a member': () => listCell('2'),
  'a value without a member': () => listCell('99'),
  'NULL in a list': () => listCell(''),
  'NULL in a list without NULL': () => listCell('', { nullable: false }),
  'flags': () => flagsCell({ text: '3', null: null, boxes: [flag(1, true), flag(2, true), flag(4, false)], raw: null }),
  'flags with bits of no member': () => flagsCell({ text: '17', null: null, boxes: [flag(1, true), { ...flag(16, true), unknown: true }], raw: null }),
  'NULL flags': () => flagsCell({ text: '', null: { value: '', label: 'NULL', name: 'NULL', checked: true }, boxes: [flag(1, false)], raw: null }),
  'no flags value': () => flagsCell({ text: '1,5', null: null, boxes: [flag(1, false)], raw: '1,5' }),
};

for (const [what, cell] of Object.entries(cells)) {
  test(`left as it was loaded, a cell keeps its value: ${what}`, async () => {
    for (const leave of [c => c.leave(), async c => { await c.box().key('Enter'); await settle(); }]) {
      const edited = cell();
      await edited.open();
      assert.equal(edited.isOpen, true);
      const loaded = edited.calls.some(c => c[0] === 'GetFlagsEdit') ? edited.editor.original : edited.editor.params.state.over.text;
      await leave(edited);

      assert.equal(edited.isOpen, false);
      // A text box says nothing; a list and flags may give back the very text they got, which .NET takes for no change.
      for (const [text] of edited.edits) assert.equal(text, loaded);
      if (edited.gui.querySelector('select') === null && !edited.gui.className.includes('fs-flags')) assert.deepEqual(edited.edits, []);
    }
  });
}

test('left before its value arrived, or on a row that is gone or cannot be read, no editor writes anything', async () => {
  const kinds = [['GetEditText', {}], ['GetEditText', { options: members }], ['GetFlagsEdit', { options: members, flags: true }]];
  for (const [method, meta] of kinds) {
    for (const [answer, stays] of [[() => new Promise(() => { }), true], [() => null, false], [() => { throw new Error('gone'); }, false]]) {
      const edited = new EditedCell(grid, { ...accepts, [method]: answer }, { id: 'c0', nullable: true, ...meta });
      await edited.open();
      assert.equal(edited.isOpen, stays); // nothing to edit: it closes by itself
      await edited.leave();

      assert.equal(edited.isOpen, false);
      assert.deepEqual(edited.edits, [], `${method} ${JSON.stringify(meta)} ${answer}`); // an empty box would be written as NULL
    }
  }
});

test('a changed value goes to .NET once, with the text it was typed over', async () => {
  const text = textCell('a\r\nb', {}, lineBreaks);
  await text.open();
  text.box().value += 'c';
  await text.leave();
  assert.deepEqual(text.edits, [['a\nbc', 'a\r\nb']]); // .NET puts the line breaks back (LineBreaks.Keep)

  const list = listCell('1');
  await list.open();
  await list.box().key('2');
  await list.box().key('Enter');
  await settle();
  assert.deepEqual(list.edits, [['2', '1']]);

  const flags = flagsCell({ text: '17', null: null, boxes: [flag(1, true), flag(2, false), { ...flag(16, true), unknown: true }], raw: null });
  await flags.open();
  flags.box(1).checked = true;
  await flags.box(1).fire('change');
  await flags.leave();
  assert.deepEqual(flags.edits.map(e => e[0]), ['19']); // the bits of no member stay
});

test('the key that opened a text box replaces the value, over nothing the user saw', async () => {
  for (const [key, value] of [['x', 'x'], ['Delete', ''], ['Backspace', '']]) {
    const edited = textCell('Meier');
    await edited.open(key);
    await edited.leave();
    assert.deepEqual(edited.edits, [[value, null]]);
  }
});

test('Enter keeps the editor open with the reason while .NET refuses the text', async () => {
  let refusal = 'too long';
  const edited = new EditedCell(grid, { ...accepts, GetEditText: () => 'Meier', ValidateEdit: () => refusal }, { id: 'c0' });
  await edited.open();
  edited.box().value = 'Meierhofer';
  await edited.box().key('Enter');
  assert.equal(edited.isOpen, true);
  assert.equal(edited.gui.querySelector('.fs-editor-error').textContent, 'too long');
  assert.deepEqual(edited.edits, []);

  refusal = null;
  await edited.box().key('Enter');
  await settle();
  assert.equal(edited.isOpen, false);
  assert.deepEqual(edited.edits, [['Meierhofer', 'Meier']]);
});

test('Ctrl+Enter sets the value in the selected rows, and the editor writes none of its own', async () => {
  const answers = [{ rows: null, error: 'no number' }, { rows: null, error: '' }, { rows: [], error: null }];
  const edited = new EditedCell(grid, { ...accepts, GetEditText: () => '12', OnFillValue: () => answers.shift() }, { id: 'c0' });
  edited.selectedRows = [0, 3];
  await edited.open();
  edited.box().value = '13';

  await edited.box().key('Enter', { ctrlKey: true });
  assert.equal(edited.isOpen, true); // refused: it stays open with the reason
  assert.equal(edited.gui.querySelector('.fs-editor-error').textContent, 'no number');
  await edited.box().key('Enter', { ctrlKey: true });
  assert.equal(edited.isOpen, true); // a read failed and has said why elsewhere
  await edited.box().key('Enter', { ctrlKey: true });
  await settle();

  assert.equal(edited.isOpen, false);
  assert.deepEqual(edited.calls.filter(c => c[0] === 'OnFillValue').at(-1).slice(4), ['13', null, [0, 3]]);
  assert.deepEqual(edited.edits, []); // else there were two steps to undo
});

test('a text refused after the cell was left opens the editor again with the text and the reason', async () => {
  const answers = [{ row: null, error: 'no number' }, { row: {}, error: null }];
  const edited = new EditedCell(grid, { ...accepts, GetEditText: () => '12', OnCellEdit: () => answers.shift() }, { id: 'c0' });
  await edited.open();
  edited.box().value = '12x';
  await edited.leave();
  await settle();

  assert.equal(edited.isOpen, true);
  assert.equal(edited.box().value, '12x');
  assert.equal(edited.gui.querySelector('.fs-editor-error').textContent, 'no number');
  edited.box().value = '13';
  await edited.leave();
  assert.deepEqual(edited.edits, [['12x', '12'], ['13', '12']]); // still over the value the user saw
});
