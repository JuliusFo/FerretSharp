// Formats statements with the app's bridge to sql-formatter for SqlFormatCorpusTests (UI.Tests, WP-111): reads
// { statements, options } as JSON from stdin, writes the results (text or null) as JSON to stdout. No test of its own –
// the .NET test checks the results against the editor's tokenizer.
import { formatStatements } from '../../src/FerretSharp.UI/wwwroot/js/sqlFormat.js';

let input = '';
process.stdin.setEncoding('utf8');
for await (const chunk of process.stdin) input += chunk;
const { statements, options } = JSON.parse(input);
process.stdout.write(JSON.stringify(formatStatements(statements, options)));
