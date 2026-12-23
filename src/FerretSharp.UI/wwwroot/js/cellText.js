// Text of a grid cell, as rules without the DOM (tests/js/cellText.test.mjs).

/** The blanks at both ends of a value and what is between: 'AB' and ' AB' looked the same (deep review 3.83.0 read path, A15). */
export function blankEdges(text) {
  let start = 0;
  let end = text.length;
  while (start < end && text[start] === ' ') start++;
  while (end > start && text[end - 1] === ' ') end--;
  return { lead: text.slice(0, start), core: text.slice(start, end), trail: text.slice(end) };
}
