import assert from 'node:assert/strict'
import { test } from 'node:test'
import { createHash } from 'node:crypto'
import { mkdirSync,mkdtempSync,writeFileSync,readFileSync,rmSync,existsSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { createBundle } from './prepare-offline-bundle.mjs'

test('copy only built assets, pin exact deterministic manifest', () => {
  const temp=mkdtempSync(join(tmpdir(),'transferio-bundle-test-'))
  try {
    const source='1'.repeat(40)
    const dist=join(temp,'dist')
    mkdirSync(join(dist,'assets'),{recursive:true})
    writeFileSync(join(dist,'index.html'),'<html>test asset</html>')
    writeFileSync(join(dist,'assets','app.js'),'/* fixture only */')
    const out=join(temp,'package')
    const result=createBundle(dist,out,source)
    const manifestBytes=readFileSync(join(out,'offline-bundle.json'))
    assert.equal(result.manifestSha256,createHash('sha256').update(manifestBytes).digest('hex'))
    const manifest=JSON.parse(manifestBytes)
    assert.equal(manifest.source,source)
    assert.deepEqual(manifest.files.map(x=>x.path),['assets/app.js','index.html'])
    assert.equal(readFileSync(join(out,'assets','app.js'),'utf8'),'/* fixture only */')
    assert.equal(createBundle(dist,join(temp,'another'),source).manifestSha256,result.manifestSha256)
    assert.throws(()=>createBundle(dist,out,source),/new staging/)
    assert.throws(()=>createBundle(dist,join(temp,'invalid'),'develop'),/pinned source/)
    writeFileSync(join(dist,'.env'),'not a public asset')
    assert.throws(()=>createBundle(dist,join(temp,'not-created'),source),/hidden/)
    assert.equal(existsSync(join(temp,'not-created')),false)
  } finally {rmSync(temp,{recursive:true,force:true})}
})
