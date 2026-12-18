// End-of-feature hook: explicitly invoked only after a reviewed feature lands.
import { execFileSync } from 'node:child_process'
import fs from 'node:fs'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

export const project = 'martoms/transferio-desktop'
export const graphVersion = '0.9.95'
const required = [['windows.yml', 'workflow_dispatch'], ['spec.yml', 'push']]
const run = (exe, args, cwd, env = process.env) => execFileSync(exe, args, {
  cwd, env, encoding: 'utf8', maxBuffer: 16 * 1024 * 1024, windowsHide: true,
  stdio: ['ignore', 'pipe', 'pipe'], timeout: 180000,
}).trimEnd()

export function requirePassingRun(runs, workflow, event, sha) {
  // A prior success cannot mask a newer failed or in-progress attempt.
  const latest = runs.filter(r => r.head_sha === sha && r.head_branch === 'develop' &&
    r.event === event && r.head_repository?.full_name === project &&
    r.path?.split('@', 1)[0] === '.github/workflows/' + workflow)
    .sort((a,b) => b.run_number - a.run_number || b.run_attempt - a.run_attempt)[0]
  if (latest?.status !== 'completed' || latest?.conclusion !== 'success') {
    throw Error('No current successful ' + workflow + ' (' + event + ') for this develop commit.')
  }
  return latest.id
}

export function onceAfterChecks({ verify, already, refresh, record }) {
  const evidence = verify()
  if (already()) return 'already complete'
  refresh()
  record(evidence)
  return 'completed'
}

export function usableSource(mode, name) {
  return /^(100644|100755)$/.test(mode) &&
    /^(src|tests|tools)\//.test(name) && /\.(cs|csproj|xaml|html|css|js|mjs|ts|ps1)$/i.test(name) &&
    name.split('/').every(p => /^[a-zA-Z0-9_.-]+$/.test(p) && !p.startsWith('.') && !/^(bin|obj|node_modules|graphify-out)$/i.test(p))
}

function finish(feature) {
  if (!/^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(feature ?? '')) throw Error('Usage: node tools/feature-complete.mjs <feature-id>')
  const root = run('git', ['rev-parse','--show-toplevel'], process.cwd())
  const git = (...args) => run('git', args, root)
  if (git('branch','--show-current') !== 'develop' || git('status','--porcelain') !== '') throw Error('Sync a clean develop checkout before completing a feature.')
  const sha = git('rev-parse','HEAD')
  if (!/^[a-f0-9]{40}$/.test(sha)) throw Error('Unexpected commit identifier.')
  const change = path.join(root,'openspec','changes',feature)
  const spec = path.join(root,'openspec','specs',feature,'spec.md')
  if (fs.existsSync(change)) {
    const checklist = fs.readFileSync(path.join(change,'tasks.md'),'utf8')
    if (!/^\s*-\s+\[[xX]\]/m.test(checklist) || /^\s*-\s+\[ \]/m.test(checklist)) throw Error('OpenSpec has unfinished feature tasks.')
  } else if (!fs.existsSync(spec)) throw Error('No matching OpenSpec change or capability found.')

  const state = path.join(git('rev-parse','--absolute-git-dir'),'transferio-feature-completion')
  const snapshot = path.join(state,'snapshots',sha)
  const graphFile = path.join(snapshot,'graphify-out','graph.json')
  fs.mkdirSync(state, { recursive:true })
  const lock = path.join(state,'running.lock')
  try { fs.mkdirSync(lock) } catch (e) {
    if (e.code === 'EEXIST') throw Error('Another completion is running. If a prior process crashed, confirm it has stopped before clearing the lock.')
    throw e
  }
  try {
    const marker = path.join(state,feature + '.' + sha + '.json')
    const api = endpoint => JSON.parse(run('gh',['api','repos/' + project + '/' + endpoint],root))
    const result = onceAfterChecks({
      verify() {
        if (api('git/ref/heads/develop').object.sha !== sha) throw Error('Local HEAD is not the current published develop commit.')
        return Object.fromEntries(required.map(([workflow,event]) => {
          // The repository endpoint also works when spec.yml exists only on develop.
          const data = api('actions/runs?branch=develop&event=' + event + '&head_sha=' + sha + '&per_page=100')
          return [workflow,requirePassingRun(data.workflow_runs,workflow,event,sha)]
        }))
      },
      already: () => fs.existsSync(marker) && fs.existsSync(graphFile),
      refresh() {
        // Graphify 0.9.95's update mode uses local source extraction and hub-based labels.
        // Keep provider credentials, user Graphify overrides and skill/plugin refresh out of it.
        const graphEnv = Object.fromEntries(Object.entries(process.env).filter(([key]) =>
          /^(path|systemroot|windir|systemdrive|pathext|os|home|userprofile|localappdata|temp|tmp|tmpdir|lang|lc_all)$/i.test(key)))
        Object.assign(graphEnv, {
          GRAPHIFY_NO_AUTO_REFRESH: '1', GRAPHIFY_NO_TIPS: '1', PYTHONHASHSEED: '0',
          GRAPHIFY_OUT: 'graphify-out', GRAPHIFY_REPO_ROOT: snapshot, DO_NOT_TRACK: '1',
        })
        if (run('graphify',['--version'],root,graphEnv) !== 'graphify ' + graphVersion) throw Error('Use Graphify ' + graphVersion + '; no automatic install.')
        fs.mkdirSync(snapshot, { recursive:true })
        // Extract only reviewed source blobs. Never feed ignored/untracked files or a
        // developer's local certificates, fixtures, configs, patches or graph to Graphify.
        const entries = git('ls-tree','-rz','HEAD','--','src','tests','tools')
        for (const entry of entries.split('\0').filter(Boolean)) {
          const m = /^(\d+) blob ([0-9a-f]{40})\t(.+)$/.exec(entry)
          if (!m || !usableSource(m[1],m[3])) continue
          const file = path.join(snapshot,...m[3].split('/'))
          fs.mkdirSync(path.dirname(file),{ recursive:true })
          fs.writeFileSync(file,execFileSync('git',['cat-file','blob',m[2]],{ cwd:root, maxBuffer:16*1024*1024 }))
        }
        run('graphify',['update','.'],snapshot,graphEnv)
        const graph = JSON.parse(fs.readFileSync(graphFile, 'utf8'))
        if (!Array.isArray(graph.nodes) || graph.nodes.length === 0) throw Error('Graphify did not produce a nonempty graph.')
      },
      record(evidence) {
        const tmp = marker + '.tmp'
        fs.writeFileSync(tmp,JSON.stringify({feature,sha,evidence,graphVersion}) + '\n')
        fs.renameSync(tmp,marker)
      },
    })
    console.log(feature + ': ' + result + '. Private graph: ' + graphFile)
  } finally { fs.rmdirSync(lock) }
}
if (process.argv[1] && import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href) {
  try { finish(process.argv[2]) } catch (e) {
    console.error('Feature not marked complete:', e.message.split('\n')[0])
    process.exitCode = 1
  }
}
