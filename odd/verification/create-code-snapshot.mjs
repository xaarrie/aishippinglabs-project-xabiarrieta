// Parent-owned, code-only preparation. Does not run probes or copy original Git history.
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, lstatSync, mkdirSync, mkdtempSync, readFileSync, realpathSync, writeFileSync } from 'node:fs';
import { dirname, join, relative, resolve, sep } from 'node:path';
const root = realpathSync(resolve(process.argv[2]));
const env = Object.fromEntries(Object.entries(process.env).filter(([k]) => !k.toUpperCase().startsWith('GIT_')));
Object.assign(env, { GIT_CONFIG_NOSYSTEM: '1', GIT_OPTIONAL_LOCKS: '0', GIT_TERMINAL_PROMPT: '0', GIT_NO_LAZY_FETCH: '1', GIT_NO_REPLACE_OBJECTS: '1' });
const git = (cwd, args, input, encoding = 'utf8') => execFileSync('git', ['-c','core.hooksPath=','-c','core.fsmonitor=false','-c','core.autocrlf=false',...args], { cwd, env, input, encoding, timeout: 30000, maxBuffer: 32 * 1024 * 1024 });
const sha = b => createHash('sha256').update(b).digest('hex');
const split = s => s.split('\0').filter(Boolean);
const publicPath = p => !/(^|\/)(bin|obj|\.git|\.vs|node_modules)\//i.test(p) && ((/^dotnet\/(src|tests)\//.test(p) && /\.(cs|csproj)$/.test(p)) || p === 'dotnet/Directory.Build.props' || p === 'evals/examples/evaluation-comparison.jsonl' || /^dotnet\/src\/ProjectTimeline.EvaluationLabeler\/wwwroot\/labeler\.(js|css)$/.test(p) || p.startsWith('dotnet/src/ProjectTimeline.EvaluationWeb/Assets/') || p === 'dotnet/src/ProjectTimeline.SearchFactsJudge/Prompts/SearchResponseJudge.md');
const head = git(root, ['rev-parse','HEAD']).trim();
const indexPath = join(root,'.git','index'), indexHash = sha(readFileSync(indexPath));
const status = git(root,['status','--porcelain=v1','-z','--','dotnet/src','dotnet/tests']);
const currentPaths = [...new Set(split(git(root,['ls-files','-z','--cached','--others','--exclude-standard'])))].filter(publicPath).sort();
const current = currentPaths.map(path => {
  const full = join(root,path), resolved = realpathSync(full), rel = relative(root,resolved);
  if (rel.startsWith('..'+sep) || rel === '..' || resolved !== full || !lstatSync(full).isFile()) throw Error('Non-regular or linked source: '+path);
  const bytes = readFileSync(full);
  return { path, bytes, hash: sha(bytes) };
});
if (!current.length) throw Error('Empty source manifest');
const baselinePaths = split(git(root,['ls-tree','-r','--name-only','-z',head])).filter(publicPath).sort();
const baseline = baselinePaths.map(path => ({path, bytes:git(root,['show',`${head}:${path}`],undefined,null)}));
const area = join(root,'odd','verification'); mkdirSync(area,{recursive:true});
const snapshot = mkdtempSync(join(area,'code-only-'));
// Real isolated repository: its commits describe the explicitly selected source projection,
// not the original repository identity. No original .git objects or config are copied.
git(snapshot,['-c','init.templateDir=','init','--initial-branch=verification']);
const put = ({path,bytes}) => {const out=join(snapshot,path);mkdirSync(dirname(out),{recursive:true});writeFileSync(out,bytes,{flag:'wx'});};
for (const f of baseline) put(f);
git(snapshot,['add','--','.']);
git(snapshot,['-c','commit.gpgsign=false','commit','-m',`chore: capture public baseline from ${head}`]);
const baselineCommit = git(snapshot,['rev-parse','HEAD']).trim();
// No source deletions were observed in the approved unit; never remove a file implicitly.
const currentSet = new Set(currentPaths);
for (const f of baseline) if (!currentSet.has(f.path)) throw Error('Public baseline deletion requires explicit handling: '+f.path);
for (const f of current) {
  const out=join(snapshot,f.path);mkdirSync(dirname(out),{recursive:true});
  writeFileSync(out,f.bytes,{flag:existsSync(out)?'w':'wx'});
}
git(snapshot,['add','--','.']);
git(snapshot,['-c','commit.gpgsign=false','commit','--allow-empty','-m','chore: capture current public reconciliation candidate']);
const candidateCommit = git(snapshot,['rev-parse','HEAD']).trim();
for (const f of current) {
  if (sha(readFileSync(join(root,f.path))) !== f.hash || sha(git(snapshot,['show',`${candidateCommit}:${f.path}`],undefined,null)) !== f.hash) throw Error('Source/candidate drift: '+f.path);
}
if (sha(readFileSync(indexPath)) !== indexHash || git(root,['rev-parse','HEAD']).trim() !== head || git(root,['status','--porcelain=v1','-z','--','dotnet/src','dotnet/tests']) !== status) throw Error('Original source/index changed during preparation');
if (git(snapshot,['status','--porcelain=v1']).trim()) throw Error('Snapshot worktree is not clean');
const receipt = {status:'code-snapshot-only',snapshot,originalHead:head,originalIndexHash:indexHash,baselineCommit,candidateCommit,files:current.length,bytes:current.reduce((n,f)=>n+f.bytes.length,0),originalHistoryCopied:false,privateCurrentFilesCopied:false,probesRun:0,dependenciesPrepared:false,manifest:current.map(({path,hash})=>({path,sha256:hash}))};
const receiptPath = snapshot+'.json';writeFileSync(receiptPath,JSON.stringify(receipt,null,2)+'\n',{flag:'wx'});
console.log(JSON.stringify({...receipt,manifest:undefined,receiptPath},null,2));
