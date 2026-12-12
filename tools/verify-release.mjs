// Verify the exact files downloaded from a release draft, without publishing it.
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { createReadStream, readFileSync, statSync } from 'node:fs';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const [tag, directory] = process.argv.slice(2);
if (!directory || !/^v\d+\.\d+\.\d+$/.test(tag)) {
  throw new Error('Usage: node tools/verify-release.mjs vX.Y.Z <downloaded-draft-dir>');
}
const file = name => resolve(directory, name);
const site = name => fileURLToPath(new URL('../site/' + name, import.meta.url));
const verify = fileURLToPath(new URL('./sign-update.mjs', import.meta.url));
execFileSync(process.execPath, [verify, '--verify', '--in', file('update.json'),
  '--sig', file('update.json.sig')], { stdio: 'inherit' });
for (const name of ['update.json', 'update.json.sig']) {
  if (!readFileSync(file(name)).equals(readFileSync(site(name)))) {
    throw new Error(name + ' differs from the site copy');
  }
}
const manifest = JSON.parse(readFileSync(file('update.json'), 'utf8'));
if (manifest.tag !== tag || manifest.version !== tag.slice(1) ||
    !manifest.urls?.includes('https://github.com/Miruku-H/Shima/releases/download/' + tag + '/Shima.exe')) {
  throw new Error('Manifest release target mismatch');
}
const binary = file('Shima.exe');
if (statSync(binary).size !== manifest.exeSize) throw new Error('Release file size mismatch');
const hash = createHash('sha256');
for await (const chunk of createReadStream(binary)) hash.update(chunk);
const digest = hash.digest('hex');
const sums = readFileSync(file('SHA256SUMS.txt'), 'utf8').split(/\r?\n/);
if (digest !== manifest.exeSha256 || !sums.some(line => line.trim() === digest + '  Shima.exe')) {
  throw new Error('Release file hash mismatch');
}
console.log('Verified signed release assets for ' + tag);
