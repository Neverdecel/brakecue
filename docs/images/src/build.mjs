// Renders the images in docs/images from the HTML here. See README.md.
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = fileURLToPath(new URL('.', import.meta.url));
const read = p => readFileSync(join(here, p), 'utf8');
const src = '../../../src/';

// Defaults and timings come from the C# sources, so they cannot drift from the plugin.
const defaults = Object.fromEntries([...read(src + 'BrakeCue.Core/BrakeCueSettings.cs')
  .matchAll(/public \w+ (\w+) \{ get; set; \} = ([^;]+);/g)].map(m => [m[1], m[2]]));
const pattern = Object.fromEntries([...read(src + 'BrakeCue.Core/HapticPattern.cs')
  .matchAll(/const double (\w+) = ([\d.]+);/g)].map(m => [m[1], m[2]]));
const data = JSON.stringify({ defaults, pattern, stop: JSON.parse(read('stop.json')) });

// Every fixed label on the settings page must exist, word for word, in the plugin.
const plugin = ['SettingsControl.xaml', 'SettingsControl.xaml.cs', 'SetupCheck.cs', 'BrakeCue.cs']
  .map(f => read(src + 'BrakeCue.Plugin/' + f)).join('\n');
for (const [, label] of read('settings-page.html').matchAll(/data-t>([^<]+)</g))
  if (!plugin.includes(`"${label}"`)) throw new Error('Not in the plugin any more: ' + label);

const tmp = mkdtempSync(join(tmpdir(), 'brakecue-images-'));
try {
  for (const [name, width, height, scale] of [['settings-page', 800, 625, 2], ['signals', 1000, 632, 2], ['social-preview', 1280, 640, 1]]) {
    const page = join(tmp, name + '.html');
    writeFileSync(page, read(name + '.html').replace('/*WAVE*/', () => read('wave.js')).replace('/*DATA*/null', () => data));
    execFileSync(process.env.CHROMIUM || 'chromium', ['--headless', '--disable-gpu', '--hide-scrollbars', `--user-data-dir=${tmp}/profile`,
      `--force-device-scale-factor=${scale}`, `--window-size=${width},${height}`, `--screenshot=${join(here, '..', name + '.png')}`, 'file://' + page], { stdio: 'pipe' });
    console.log(`${name}.png  ${width * scale}x${height * scale}`);
  }
} finally {
  rmSync(tmp, { recursive: true, force: true });
}
