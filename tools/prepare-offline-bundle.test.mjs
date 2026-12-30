import assert from 'node:assert/strict'
import { test } from 'node:test'
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import { createHash } from 'node:crypto'
import { mkdirSync,mkdtempSync,truncateSync,writeFileSync,readFileSync,rmSync,existsSync } from 'node:fs'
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

test('bounded reads preserve empty files and reject oversized files before staging', () => {
  const temp=mkdtempSync(join(tmpdir(),'transferio-size-test-'))
  try {
    const dist=join(temp,'dist'),source='2'.repeat(40)
    mkdirSync(dist)
    writeFileSync(join(dist,'index.html'),'')
    const limit=16*1024*1024
    const asset=join(dist,'large.wasm')
    writeFileSync(asset,'')
    truncateSync(asset,limit)
    const ok=createBundle(dist,join(temp,'ok'),source)
    const files=JSON.parse(readFileSync(join(ok.directory,'offline-bundle.json'))).files
    assert.deepEqual(files.map(({path,size})=>[path,size]),[['index.html',0],['large.wasm',limit]])
    truncateSync(asset,limit+1)
    const rejected=join(temp,'rejected')
    assert.throws(()=>createBundle(dist,rejected,source),/exceeds its bounds/)
    assert.equal(existsSync(rejected),false)
  } finally {rmSync(temp,{recursive:true,force:true})}
})

test('the pinned-fixture CLI writes the exact bytes named by its manifest', () => {
  const temp=mkdtempSync(join(tmpdir(),'transferio-cli-test-'))
  try {
    const fixture=join(temp,'web'),dest=join(temp,'offline'),dist=join(fixture,'dist')
    mkdirSync(dist,{recursive:true})
    const git=(...args)=>execFileSync('git',args,{cwd:fixture,encoding:'utf8'}).trim()
    git('init','--quiet')
    git('-c','user.name=Fixture','-c','user.email=fixture@invalid.test','-c','commit.gpgSign=false','commit','--quiet','--allow-empty','-m','fixture')
    const source=git('rev-parse','HEAD')
    writeFileSync(join(dist,'index.html'),'fixture')
    writeFileSync(join(dist,'third-party-licenses.md'),'fixture notice')
    const cli=fileURLToPath(new URL('./prepare-offline-bundle.mjs',import.meta.url))
    const result=JSON.parse(execFileSync(process.execPath,[cli,fixture,source,dest],{encoding:'utf8'}))
    const manifest=readFileSync(join(dest,'offline-bundle.json'))
    assert.equal(result.source,source)
    assert.equal(result.manifestSha256,createHash('sha256').update(manifest).digest('hex'))
    for(const entry of JSON.parse(manifest).files) {
      const bytes=readFileSync(join(dest,entry.path))
      assert.equal(bytes.length,entry.size)
      assert.equal(createHash('sha256').update(bytes).digest('hex'),entry.sha256)
    }
  } finally {rmSync(temp,{recursive:true,force:true})}
})
