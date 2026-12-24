// Post-build code protection for the shipped frontend bundle.
// Vite's minified JS is still readable; obfuscation raises the cost of
// copying or patching the app logic from the packaged executable.
const fs = require('node:fs');
const path = require('node:path');
const JavaScriptObfuscator = require('javascript-obfuscator');

const root = path.resolve(__dirname, '..');
const assets = path.join(root, 'dist', 'assets');

if (!fs.existsSync(assets)) {
  console.error('[protect] dist/assets is missing; run vite build first.');
  process.exit(1);
}

const files = fs
  .readdirSync(assets)
  .filter((name) => name.endsWith('.js') && !name.endsWith('.map'));

if (files.length === 0) {
  console.error('[protect] no JS bundle found in dist/assets.');
  process.exit(1);
}

const options = {
  compact: true,
  controlFlowFlattening: true,
  controlFlowFlatteningThreshold: 0.3,
  deadCodeInjection: false,
  disableConsoleOutput: true,
  identifierNamesGenerator: 'hexadecimal',
  log: false,
  numbersToExpressions: true,
  renameGlobals: false,
  selfDefending: true,
  simplify: true,
  splitStrings: true,
  splitStringsChunkLength: 8,
  stringArray: true,
  stringArrayCallsTransform: true,
  stringArrayCallsTransformThreshold: 0.5,
  stringArrayEncoding: ['base64'],
  stringArrayIndexShift: true,
  stringArrayRotate: true,
  stringArrayShuffle: true,
  stringArrayWrappersCount: 2,
  stringArrayWrappersChainedCalls: true,
  stringArrayWrappersParametersMaxCount: 4,
  stringArrayWrappersType: 'variable',
  stringArrayThreshold: 0.75,
  transformObjectKeys: false,
  unicodeEscapeSequence: false,
  target: 'browser',
  sourceMap: false,
};

const started = Date.now();
for (const name of files) {
  const file = path.join(assets, name);
  const source = fs.readFileSync(file, 'utf8');
  const result = JavaScriptObfuscator.obfuscate(source, options).getObfuscatedCode();
  // Obfuscator output can contain U+2028/U+2029 only in strings; it is valid JS.
  fs.writeFileSync(file, result, 'utf8');
  console.log(
    `[protect] ${name}: ${(source.length / 1024).toFixed(0)} KB -> ${(result.length / 1024).toFixed(0)} KB`,
  );
}
console.log(`[protect] bundle protected in ${((Date.now() - started) / 1000).toFixed(1)}s`);
