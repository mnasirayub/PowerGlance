// Rebuilds the PNG and ICO files from the SVG sources:  npm i --no-save @resvg/resvg-js && node assets/render.mjs
import { readFileSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { join } from 'node:path';

const here = import.meta.dirname;
const { Resvg } = createRequire(join(process.cwd(), 'x.js'))('@resvg/resvg-js');
// Small sizes use a simpler drawing with thicker shapes, so they stay sharp.
const png = size => new Resvg(readFileSync(join(here, size <= 32 ? 'powerglance-small.svg' : 'powerglance.svg'), 'utf8'),
  { fitTo: { mode: 'width', value: size } }).render().asPng();

const sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256], images = sizes.map(png);
const head = Buffer.alloc(6 + 16 * sizes.length);
head.writeUInt16LE(1, 2); head.writeUInt16LE(sizes.length, 4);
let offset = head.length;
images.forEach((image, i) => {
  const at = 6 + 16 * i;
  head[at] = head[at + 1] = sizes[i] % 256;
  head.writeUInt16LE(1, at + 4); head.writeUInt16LE(32, at + 6);
  head.writeUInt32LE(image.length, at + 8); head.writeUInt32LE(offset, at + 12);
  offset += image.length;
});
writeFileSync(join(here, 'powerglance.ico'), Buffer.concat([head, ...images]));
writeFileSync(join(here, 'powerglance.png'), png(256));
