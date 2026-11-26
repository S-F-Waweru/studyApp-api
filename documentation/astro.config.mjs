// @ts-check
import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';
import mermaid from 'astro-mermaid';

// Docat serves every version under /doc/<project>/<version>/, so the base path is
// injected at build time by publish-docs.sh (DOCS_BASE). Local `npm run dev` uses "/".
const base = process.env.DOCS_BASE ?? '/';

const section = (label, directory, collapsed = false) => ({
	label,
	collapsed,
	items: [{ autogenerate: { directory } }],
});

export default defineConfig({
	base,
	trailingSlash: 'always',
	integrations: [
		// must come before starlight so ```mermaid fences are transformed first
		mermaid({ theme: 'default', autoTheme: true }),
		starlight({
			title: 'StudyApp — AI Integration Journey',
			description:
				'Theory and code, step by step: how StudyApp turns notes, drawings and documents into a cited RAG chat with .NET 10, Postgres + pgvector and Angular.',
			tableOfContents: { minHeadingLevel: 2, maxHeadingLevel: 3 },
			customCss: ['./src/styles/custom.css'],
			sidebar: [
				{ label: 'Start here', items: [{ autogenerate: { directory: 'start' } }] },
				section('1 · AI fundamentals (theory)', 'ai-fundamentals'),
				section('2 · Stack & architecture', 'architecture'),
				section('3 · AI providers', 'ai-providers'),
				section('4 · Indexing pipeline', 'indexing'),
				section('5 · Retrieval', 'retrieval'),
				section('6 · RAG chat', 'chat'),
				section('7 · Data & ownership', 'data', true),
				section('8 · Auth & security', 'auth', true),
				section('9 · API surface', 'api', true),
				section('10 · Angular integration', 'angular', true),
				section('11 · Run, test & operate', 'operations', true),
			],
		}),
	],
});
