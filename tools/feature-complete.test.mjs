import test from 'node:test'
import assert from 'node:assert/strict'
import { project, requirePassingRun, onceAfterChecks, usableSource } from './feature-complete.mjs'

const sha = 'f'.repeat(40)
const base = { id: 22, path: '.github/workflows/windows.yml', event: 'workflow_dispatch',
  head_sha: sha, head_branch: 'develop', head_repository: { full_name: project },
  status: 'completed', conclusion: 'success', run_number: 2, run_attempt: 1 }
const requireBuild = (...runs) => requirePassingRun(runs,'windows.yml','workflow_dispatch',sha)
test('only evidence from the specific approved workflow, repo, ref, event and revision counts', () => {
  assert.equal(requireBuild(base),22)
  assert.equal(requireBuild({...base,path:base.path + '@refs/heads/develop'}),22)
  for (const mismatch of [{head_sha:'wrong'}, {head_branch:'main'}, {head_repository:{full_name:'fork/repo'}},
    {path:'.github/workflows/other.yml'}, {event:'pull_request'}, {conclusion:'failure'}, {status:'in_progress'}]) {
    assert.throws(() => requireBuild({...base,...mismatch}))
  }
  assert.throws(() => requireBuild(base,{...base,run_number:3, status:'queued', conclusion:null}))
})
test('after both validations graph refreshes once; failed validation/graph never records completion', () => {
  let count=0, marked=false
  const hook={verify:()=>true, already:()=>marked, refresh:()=>count++, record:()=>{marked=true}}
  assert.throws(() => onceAfterChecks({...hook,verify:()=>{throw Error('CI pending')}}))
  assert.equal(count,0)
  assert.throws(() => onceAfterChecks({...hook,refresh:()=>{throw Error('graph failed')}}))
  assert.equal(marked,false)
  assert.equal(onceAfterChecks(hook),'completed')
  assert.equal(onceAfterChecks(hook),'already complete')
  assert.equal(count,1)
})
test('only regular, whitelisted committed source paths can be included', () => {
  assert.equal(usableSource('100644','src/Desktop/Window.xaml'),true)
  for (const n of ['src/host/test.pfx','src/x/.env','src/../leak.cs','src/obj/Secret.cs','docs/record.json','src/x/appsettings.json'])
    assert.equal(usableSource('100644',n),false)
  assert.equal(usableSource('120000','src/test.cs'),false)
})
