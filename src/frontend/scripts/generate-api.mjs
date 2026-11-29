import { mkdtemp, readFile, readdir, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createClient } from '@hey-api/openapi-ts';

const args = process.argv.slice(2);
const [input, ...extra] = args.filter(arg => arg !== '--check');
if (extra.length || input?.startsWith('-')) {
  throw new Error('Usage: node scripts/generate-api.mjs [--check] [local-openapi-file]');
}

const source = input
  ? resolve(input)
  : fileURLToPath(new URL('../openapi/auth-bootstrap.json', import.meta.url));
const target = fileURLToPath(new URL('../src/app/api/generated', import.meta.url));
const checking = args.includes('--check');
const temp = checking ? await mkdtemp(join(resolve(tmpdir()), 'bbasket-openapi-')) : undefined;
const output = temp ? join(temp, 'generated') : target;

try {
  await createClient({
    input: source,
    output,
    plugins: ['@hey-api/typescript', '@hey-api/client-fetch', '@hey-api/sdk'],
  });

  if (checking) {
    const files = async path => (await readdir(path, { recursive: true })).sort();
    const expected = await files(output);
    const current = await files(target);
    const sameNames = expected.join('\n') === current.join('\n');
    const comparisons = sameNames ? await Promise.all(expected.filter(name => name.endsWith('.ts')).map(async name => {
      const read = async base => (await readFile(join(base, name), 'utf8')).replaceAll('\r\n', '\n');
      return (await read(output)) === (await read(target));
    })) : [];
    if (!sameNames || comparisons.includes(false)) {
      console.error('OpenAPI client is stale. Run npm run api:generate with the same document.');
      process.exitCode = 1;
    }
  }
} finally {
  if (temp && relative(resolve(tmpdir()), temp).startsWith('bbasket-openapi-')) {
    await rm(temp, { recursive: true, force: true });
  }
}
