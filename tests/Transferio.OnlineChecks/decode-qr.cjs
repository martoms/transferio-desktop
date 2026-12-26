const fs = require('node:fs')
const path = require('node:path')
const { createRequire } = require('node:module')
const fixtureRequire = createRequire(path.resolve('.online-web-fixture/package.json'))
const { PNG } = fixtureRequire('pngjs')
const { readQR } = fixtureRequire('./src/ui/read-qr.ts')
const png = PNG.sync.read(fs.readFileSync(process.argv[2]))
let code = readQR(new Uint8ClampedArray(png.data), png.width, png.height)
if (!code && process.argv[3]) {
  // Focus the camera simulation on the exact rendered QR rectangle; no resampling.
  const b = JSON.parse(process.argv[3])
  const sx = png.width / b.viewportWidth
  const sy = png.height / b.viewportHeight
  const x0 = Math.max(0, Math.floor(b.left * sx))
  const y0 = Math.max(0, Math.floor(b.top * sy))
  const x1 = Math.min(png.width, Math.ceil((b.left + b.width) * sx))
  const y1 = Math.min(png.height, Math.ceil((b.top + b.height) * sy))
  const w = x1 - x0, h = y1 - y0
  if (Number.isFinite(w) && Number.isFinite(h) && w > 0 && h > 0 && w <= png.width && h <= png.height) {
    const focused = new Uint8ClampedArray(w * h * 4)
    for (let y=0; y<h; y++) {
      const offset = ((y0+y)*png.width+x0)*4
      focused.set(png.data.subarray(offset,offset+w*4),y*w*4)
    }
    code = readQR(focused,w,h)
    process.stderr.write('Focused QR pixels: ' + w + 'x' + h + '; decoded=' + Boolean(code) + '\n')
  }
}
process.stderr.write('Capture: ' + png.width + 'x' + png.height + '; decoded=' + Boolean(code) + '\n')
if (!code) process.exit(1)
process.stdout.write(code)
