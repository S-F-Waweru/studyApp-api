// @ts-check
import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';
import mermaid from 'astro-mermaid';

// Docat serves every version under /doc/<project>/<version>/; publish-docs.sh sets DOCS_BASE.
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
		mermaid({ theme: 'default', autoTheme: true }),
		starlight({
			title: 'C# & .NET Foundations',
			description:
				'A beginner-friendly path from your first C# program to ASP.NET Core and EF Core — everything you need before reading the StudyApp AI integration docs.',
			tableOfContents: { minHeadingLevel: 2, maxHeadingLevel: 3 },
			customCss: ['./src/styles/custom.css'],
			sidebar: [
				{ label: 'Start here', items: [{ autogenerate: { directory: 'start' } }] },
				section('1 · The basics', 'basics'),
				section('2 · Objects & types', 'oop'),
				section('3 · Modern C#', 'modern'),
				section('4 · Collections, lambdas & LINQ', 'collections-linq'),
				section('5 · Errors & resources', 'errors'),
				section('6 · Async programming', 'async'),
				section('7 · The .NET toolbox', 'dotnet'),
				section('8 · ASP.NET Core', 'aspnet'),
				section('9 · EF Core & databases', 'efcore'),
				section('10 · Next: the StudyApp docs', 'next'),
			],
		}),
	],
});
