// Turns the built site's addresses into relative ones, so the zip works under any Docat project
// name and version. Build with DOCS_BASE=/__docs__/ first; `npm run zip` does all of it.
import { readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const dist = fileURLToPath(new URL('../dist/', import.meta.url));
const base = '/__docs__/';
let left = 0;

for (const name of readdirSync(dist, { recursive: true })) {
	if (!/\.(html|css|js|json|xml|svg|txt)$/.test(name)) continue;
	const file = join(dist, name);
	const before = readFileSync(file, 'utf8');
	if (!before.includes('/__docs__')) continue;

	const depth = relative(dist, file).split(sep).length - 1;
	const up = '../'.repeat(depth) || './';
	let after = before;
	if (name.endsWith('.js')) {
		// scripts run from any page, so they work the address out from their own location
		after = after.replace(/(["'`])\/__docs__\/?([^"'`$]*)\1/g, (_, q, rest) => ` (new URL(${JSON.stringify(up + rest)},import.meta.url).href)`);
	} else {
		after = after.replaceAll(base, up);
	}
	writeFileSync(file, after);
	if (after.includes('__docs__')) {
		left++;
		const at = after.indexOf('__docs__');
		console.log(`still absolute: ${name}: …${after.slice(Math.max(0, at - 80), at + 60)}…`);
	}
}
process.exit(left ? 1 : 0);
