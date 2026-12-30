import { createHash } from 'node:crypto'
import { execFileSync } from 'node:child_process'
import { constants, openSync, closeSync, fstatSync, readSync, lstatSync, readdirSync, mkdirSync, writeFileSync, existsSync } from 'node:fs'
import { resolve, join, dirname, extname, relative, sep } from 'node:path'
import { pathToFileURL } from 'node:url'

const sha256 = (bytes) => createHash('sha256').update(bytes).digest('hex')
const publicExtensions = new Set([
  '.html','.js','.mjs','.css','.svg','.png','.jpg','.jpeg','.webp','.ico',
  '.woff','.woff2','.ttf','.json','.webmanifest','.txt','.xml','.wasm','.md',
])

const maxAssetBytes = 16 * 1024 * 1024
const maxBundleBytes = 64 * 1024 * 1024

// The listed name can change. Validate the opened file and read only from that handle.
function readAsset(path, remaining) {
  const flags = constants.O_RDONLY | (constants.O_NOFOLLOW ?? 0) | (constants.O_NONBLOCK ?? 0)
  const fd = openSync(path, flags)
  try {
    const stat = fstatSync(fd, {bigint:true})
    // Windows does not expose O_NOFOLLOW. Also ensure this name still identifies the open file.
    const named = lstatSync(path, {bigint:true})
    if (!stat.isFile() || !named.isFile() || stat.dev !== named.dev || stat.ino !== named.ino)
      throw new Error('Unexpected redirected or replaced web asset')
    if (stat.size > BigInt(Math.min(maxAssetBytes, remaining)))
      throw new Error('Offline bundle exceeds its bounds')
    const bytes = Buffer.alloc(Number(stat.size))
    for (let offset = 0; offset < bytes.length;) {
      const n = readSync(fd, bytes, offset, bytes.length - offset, null)
      if (!n) throw new Error('Web asset changed during bundle preparation')
      offset += n
    }
    const after = fstatSync(fd, {bigint:true})
    if (after.size !== stat.size || after.mtimeNs !== stat.mtimeNs || after.ctimeNs !== stat.ctimeNs)
      throw new Error('Web asset changed during bundle preparation')
    return bytes
  } finally {
    closeSync(fd)
  }
}

export function createBundle(dist, output, source) {
  if (!/^[a-f0-9]{40}$/.test(source)) throw new Error('Expected exact pinned source SHA')
  const root = resolve(dist)
  const dest = resolve(output)
  if (existsSync(dest)) throw new Error('Use a new staging directory')
  if (!lstatSync(root).isDirectory() || lstatSync(root).isSymbolicLink())
    throw new Error('Invalid web dist directory')
  const files = []
  let total = 0
  const collect = (folder) => {
    for (const item of readdirSync(folder,{withFileTypes:true}).sort((a,b)=>a.name.localeCompare(b.name))) {
      const full = join(folder,item.name)
      const name = relative(root,full).split(sep).join('/')
      if (item.name.startsWith('.') || item.isSymbolicLink() || name.length > 240)
        throw new Error('Unexpected hidden or redirected web asset')
      if (item.isDirectory()) { collect(full); continue }
      if (!item.isFile() || !publicExtensions.has(extname(item.name).toLowerCase()) || name === 'offline-bundle.json')
        throw new Error('Bundle accepts only public built web assets')
      if (files.length >= 512) throw new Error('Offline bundle exceeds its bounds')
      const bytes = readAsset(full, maxBundleBytes - total)
      total += bytes.length
      files.push({path:name,sha256:sha256(bytes),size:bytes.length,bytes})
    }
  }
  collect(root)
  if (!files.some(({path})=>path === 'index.html')) throw new Error('Missing index.html')
  if (new Set(files.map(({path})=>path.toLowerCase())).size !== files.length)
    throw new Error('Ambiguous asset paths')
  files.sort((a,b)=>a.path.localeCompare(b.path))
  mkdirSync(dest)
  for (const {path,bytes} of files) {
    const file = join(dest,...path.split('/'))
    mkdirSync(dirname(file),{recursive:true})
    writeFileSync(file,bytes,{flag:'wx'})
  }
  const manifest = Buffer.from(JSON.stringify({source,files:files.map(({path,sha256,size})=>({path,sha256,size}))}))
  writeFileSync(join(dest,'offline-bundle.json'),manifest,{flag:'wx'})
  return {directory:dest,source,manifestSha256:sha256(manifest)}
}

export function preparePinnedFixture(fixture,expectedSource,destination) {
  const root = resolve(fixture)
  const actual = execFileSync('git',['rev-parse','HEAD'],{cwd:root,encoding:'utf8'}).trim()
  if (actual !== expectedSource || execFileSync('git',['status','--porcelain','--untracked-files=no'],{cwd:root,encoding:'utf8'}).trim())
    throw new Error('Web source does not match the exact clean pinned commit')
  if (!existsSync(join(root,'dist','third-party-licenses.md'))) throw new Error('Missing bundled web dependency notices')
  return createBundle(join(root,'dist'),destination,actual)
}
if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  const [fixture,source,destination] = process.argv.slice(2)
  if (!fixture || !source || !destination) throw new Error('Usage: prepare-offline-bundle.mjs <web checkout> <pinned sha> <new destination>')
  console.log(JSON.stringify(preparePinnedFixture(fixture,source,destination)))
}
