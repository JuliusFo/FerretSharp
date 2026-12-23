import test from 'node:test';
import assert from 'node:assert/strict';
import { blankEdges } from '../../src/FerretSharp.UI/wwwroot/js/cellText.js';

test('blanks at the ends are told apart from the value', () => {
  assert.deepEqual(blankEdges('AB  12'), { lead: '', core: 'AB  12', trail: '' });
  assert.deepEqual(blankEdges(' AB  '), { lead: ' ', core: 'AB', trail: '  ' });
  assert.deepEqual(blankEdges('   '), { lead: '   ', core: '', trail: '' });
  assert.deepEqual(blankEdges(''), { lead: '', core: '', trail: '' });
  assert.deepEqual(blankEdges('\u00a0'), { lead: '', core: '\u00a0', trail: '' }); // no blank: not marked as one
  assert.deepEqual(blankEdges(' A A '), { lead: ' ', core: 'A A', trail: ' ' });
});
