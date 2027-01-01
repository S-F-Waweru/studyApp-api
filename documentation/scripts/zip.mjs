// npm run zip: builds studyapp-docs.zip, ready to upload to Docat under any name and version.
import { execFileSync } from 'node:child_process';
import { readdirSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../', import.meta.url));
const node = (args, env = {}) => execFileSync(process.execPath, args, { cwd: root, stdio: 'inherit', env: { ...process.env, ...env } });

node(['scripts/quote-frontmatter.mjs']);
node(['node_modules/astro/bin/astro.mjs', 'build'], { DOCS_BASE: '/__docs__/' });
node(['scripts/make-portable.mjs']);
node(['scripts/check-links.mjs']);

const zip = join(root, 'studyapp-docs.zip');
rmSync(zip, { force: true });
const files = readdirSync(join(root, 'dist'));
// not Compress-Archive: it writes backslashes, which Linux servers do not read as folders
if (process.platform === 'win32') execFileSync(join(process.env.SystemRoot, 'System32', 'tar.exe'), ['-a', '-c', '-f', zip, '-C', 'dist', ...files], { cwd: root });
else execFileSync('zip', ['-qr', zip, ...files], { cwd: join(root, 'dist') });
console.log(`Ready: ${zip}`);
