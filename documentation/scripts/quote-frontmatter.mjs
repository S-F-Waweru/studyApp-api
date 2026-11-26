// Quotes unquoted `title:` / `description:` / `tagline:` values in page frontmatter so
// that colons and other YAML-significant characters in prose never break the build.
import { readdirSync, readFileSync, writeFileSync, statSync } from 'node:fs';
import { join } from 'node:path';

import { fileURLToPath } from 'node:url';
const root = fileURLToPath(new URL('../src/content/docs/', import.meta.url));
const keys = /^(\s*)(title|description|tagline):\s+(?!["'|>])(.+)$/;

function walk(dir) {
	for (const name of readdirSync(dir)) {
		const path = join(dir, name);
		if (statSync(path).isDirectory()) walk(path);
		else if (/\.mdx?$/.test(name)) fix(path);
	}
}

function fix(path) {
	const text = readFileSync(path, 'utf8');
	const match = text.match(/^---\r?\n([\s\S]*?)\r?\n---/);
	if (!match) return;
	const fixed = match[1]
		.split(/\r?\n/)
		.map((line) => line.replace(keys, (_, indent, key, value) => `${indent}${key}: ${JSON.stringify(value.trim())}`))
		.join('\n');
	if (fixed !== match[1]) {
		writeFileSync(path, text.replace(match[1], fixed));
		console.log('quoted frontmatter in', path);
	}
}

walk(root);
