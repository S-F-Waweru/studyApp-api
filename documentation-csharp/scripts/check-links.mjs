// Verifies that every internal link (relative or base-absolute) in the built site points at a
// page that exists, and that #fragments point at an existing heading id. Run after `astro build`.
import { readdirSync, readFileSync, statSync, existsSync } from 'node:fs';
import { join, resolve, dirname, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const dist = fileURLToPath(new URL('../dist/', import.meta.url));
const base = (process.env.DOCS_BASE ?? '/').replace(/\/?$/, '/');
const studyappDist = fileURLToPath(new URL('../../documentation/dist/', import.meta.url));

const pages = [];
(function walk(dir) {
	for (const name of readdirSync(dir)) {
		const path = join(dir, name);
		if (statSync(path).isDirectory()) walk(path);
		else if (name.endsWith('.html')) pages.push(path);
	}
})(dist);

const idsCache = new Map();
const idsOf = (file) => {
	if (!idsCache.has(file)) {
		const html = readFileSync(file, 'utf8');
		idsCache.set(file, new Set([...html.matchAll(/\sid="([^"]+)"/g)].map((m) => m[1])));
	}
	return idsCache.get(file);
};

let broken = 0;
for (const page of pages) {
	const html = readFileSync(page, 'utf8');
	// only links inside the article body
	const body = html.split('<main')[1] ?? '';
	for (const [, href] of body.matchAll(/<a[^>]+href="([^"]+)"/g)) {
		if (/^(https?:|mailto:|#|data:)/.test(href)) continue;
		const [path, fragment] = href.split('#');
		let target;
		if (path.startsWith('/doc/studyapp/latest/')) {
			// cross-site link into the StudyApp docs: verify against that site's build
			if (!existsSync(studyappDist)) continue;
			target = join(studyappDist, path.slice('/doc/studyapp/latest/'.length));
		} else if (path.startsWith('/')) {
			if (!path.startsWith(base)) { console.log(`OUTSIDE BASE  ${relative(dist, page)} → ${href}`); broken++; continue; }
			target = join(dist, path.slice(base.length));
		} else {
			target = resolve(dirname(page), path);
		}
		const file = target.endsWith('.html') ? target : join(target, 'index.html');
		if (!existsSync(file)) { console.log(`MISSING  ${relative(dist, page)} → ${href}`); broken++; continue; }
		if (fragment && !idsOf(file).has(decodeURIComponent(fragment))) {
			console.log(`ANCHOR   ${relative(dist, page)} → ${href}`);
			broken++;
		}
	}
}
console.log(`${pages.length} pages checked, ${broken} broken link(s)`);
process.exit(broken ? 1 : 0);
