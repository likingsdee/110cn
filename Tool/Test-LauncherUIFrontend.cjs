'use strict';
// Pure DOM contract probe. No browser, WebView, desktop or game is launched.
const fs = require('node:fs'), path = require('node:path'), vm = require('node:vm'), assert = require('node:assert/strict');
const root = path.resolve(__dirname, '../ClientTools/LauncherUI/wwwroot');
const html = fs.readFileSync(path.join(root, 'index.html'), 'utf8');
class Element {
  constructor(tag = 'div', attrs = {}) {
    this.tagName = tag; this.attrs = attrs; this.id = attrs.id; this.hidden = 'hidden' in attrs;
    this.children = []; this.value = ''; this.textContent = ''; this.dataset = {};
    for (const [key, value] of Object.entries(attrs)) if (key.startsWith('data-'))
      this.dataset[key.slice(5).replace(/-([a-z])/g, (_, c) => c.toUpperCase())] = value;
    this.classList = {toggle() {}};
  }
  setAttribute(name, value) { this.attrs[name] = value; }
  removeAttribute(name) { delete this.attrs[name]; }
  querySelector() { return new Element(); }
  addEventListener(name, handler) { (this.listeners ??= {})[name] = handler; }
  focus() {}
  show() { this.open = true; }
  close() { this.open = false; }
  replaceChildren(...nodes) { this.children = nodes; }
  append(...nodes) { this.children.push(...nodes); }
  get options() { return this.children; }
}
const elements = [...html.matchAll(/<([a-z][\w-]*)\b([^>]*)>/gi)].map(([, tag, attributes]) => {
  const attrs = {};
  for (const [, name, value] of attributes.matchAll(/([\w-]+)(?:="([^"]*)")?/g)) attrs[name] = value ?? '';
  return new Element(tag, attrs);
});
const ids = new Map();
for (const element of elements) if (element.id) {
  assert(!ids.has(element.id), 'Duplicate HTML id: ' + element.id);
  ids.set(element.id, element);
}
for (const file of ['launcher.js', 'desktop.js', 'panels.js', 'origin.js', 'startup-progress.js']) {
  const code = fs.readFileSync(path.join(root, file), 'utf8');
  for (const [, id] of code.matchAll(/\$\(['"]([^'"]+)['"]\)/g))
    assert(ids.has(id), file + ' references missing #' + id);
}
assert(!html.includes('希望之光') && html.includes('黎明之光'),'Launcher brand');
assert.equal(ids.get('server-start').dataset.action,'server-start');
assert.equal(ids.get('server-stop').dataset.action,'server-stop');
assert(!ids.get('server-status-text').textContent.includes('已就绪'),'Initial status must not assert readiness');
const style=fs.readFileSync(path.join(root,'redesign.css'),'utf8');
assert.match(style,/#navigation-rail \.rail-status-text\{font-size:14px/);
assert(!ids.has('toolbox-panel') && !ids.has('toolbox-toggle'), 'Empty toolbox returned');
function queryAll(selector) {
  return elements.filter(element => selector.split(',').some(part => {
    const match = part.trim().match(/^\[([\w-]+)(?:=["']?([^"'\]]+)["']?)?\]$/);
    return match && match[1] in element.attrs && (match[2] === undefined || element.attrs[match[1]] === match[2]);
  }));
}
const document = {
  createTextNode:text=>Object.assign(new Element('#text'),{textContent:text}),
  getElementById: id => ids.get(id) ?? null,
  querySelectorAll: queryAll,
  querySelector: selector => queryAll(selector)[0] ?? null,
  createElement: tag => new Element(tag),
  createDocumentFragment: () => new Element(),
  dispatchEvent() {}, addEventListener() {}, activeElement: null
};
const messages = [];
const context = {document, window:{createLauncherAssist:()=>({closeEditor(){},receive(){},reply(){}})},
  Event:class{}, CustomEvent:class{}, setTimeout, clearTimeout};
vm.createContext(context);
vm.runInContext(fs.readFileSync(path.join(root,'origin.js'),'utf8'),context);
vm.runInContext(fs.readFileSync(path.join(root,'panels.js'),'utf8'),context);
const panels=context.window.createLauncherPanels({send:(action, payload)=>messages.push({action,...payload})});
const state = {page:'gm', client:'E:/客户端 path', busy:false, sourceMode:true,
  settings:{multiClient:false}, gm:{ready:false,characters:[]}, origin:{canSync:false}};
panels.open('gm'); panels.receive(state);
assert.equal(messages.at(-1).page,'gm');
assert.equal(ids.get('gm-client-path').textContent,state.client);
assert(queryAll('[data-panel-command="gm-mail"]')[0].disabled);
panels.receive({...state,gm:{ready:false,loading:true,status:'后台索引加载',characters:[]}});
assert.equal(ids.get('gm-ready-badge').textContent,'后台加载中');
assert(queryAll('[data-panel-command="gm-mail"]')[0].disabled);
// Exercise the production homepage render with an active GM background scan.
// Only unrelated media/news helpers are stubbed; launch/server gating is real.
const launcherCode=fs.readFileSync(path.join(root,'launcher.js'),'utf8');
const renderCode=launcherCode.slice(launcherCode.indexOf('  function render() {'),launcherCode.indexOf('  function receive(message)'));
const renderContext=vm.createContext({document,window:{renderStartupProgress(){}},$:id=>ids.get(id),
  state:{...state,gm:{loading:true},canControlServer:true},desktop:{receive(){}},mods:{receive(){}},page(){},renderNews(){},resizeCursor(){}});
vm.runInContext(renderCode+'\nrender();',renderContext);
assert.equal(ids.get('launch').disabled,false);
assert.equal(ids.get('server-start').disabled,false);
renderContext.state.busy=true;vm.runInContext('render();',renderContext);
assert.equal(ids.get('launch').disabled,true);
assert.equal(ids.get('server-start').disabled,true);
renderContext.state.updateAvailable=true;renderContext.state.updateRunning=false;
vm.runInContext('render();',renderContext);
assert.equal(ids.get('launch-text').textContent,'操作进行中');
renderContext.state.busy=false;renderContext.state.game=true;
vm.runInContext('render();',renderContext);
assert.equal(ids.get('launch-text').textContent,'游戏运行中');
assert.equal(ids.get('launch').disabled,true);
panels.receive({...state,gm:{ready:true,databaseStatus:'ready',databaseId:'11111111-1111-1111-1111-111111111111',characters:[{id:2,name:'Fixture Hero'}]}});
assert.equal(ids.get('gm-character').options[0].textContent,'Fixture Hero · ID 2');
assert.equal(queryAll('[data-panel-command="gm-mail"]')[0].disabled,false);
panels.receive(state);
assert.equal(ids.get('gm-character').options[0].value,'');
assert(queryAll('[data-panel-command="gm-wallet"]')[0].disabled);
panels.gmResults({count:240,items:[{id:88,name:'圣耀救赎太刀',group:'装备',path:'equipment/example.equ'}]});
assert.match(ids.get('gm-result-count').textContent,/240.*200/);
const resultRow=ids.get('gm-results').children[0].children[0];
assert.match(resultRow.children[0].textContent,/圣耀救赎太刀.*88/);
const layer=ids.get('panel-layer');
layer.listeners.click({target:{closest:selector=>selector==='button'?resultRow:null}});
assert.equal(ids.get('gm-template').value,'88');
assert.equal(ids.get('gm-selected-name').textContent,'圣耀救赎太刀');
panels.receive({...state,gm:{ready:true,databaseStatus:'ready',databaseId:'11111111-1111-1111-1111-111111111111',characters:[{id:2,name:'Fixture Hero'}]}});
ids.get('gm-character').value='2'; ids.get('gm-count').value='3';
layer.listeners.click({target:{closest:selector=>selector==='button'?queryAll('[data-panel-command="gm-mail"]')[0]:null}});
assert.equal(messages.at(-1).template,'88'); assert.equal(messages.at(-1).count,'3'); assert.equal(messages.at(-1).character,'2');
panels.gmResults({count:0,items:[]}); assert.equal(ids.get('gm-template').value,'');
panels.open('about');
const update={supported:true,status:'sync fixture',notes:'',canCheck:false,canDownload:false,canInstall:false};
panels.receive({...state,page:'about',update});
assert.equal(ids.get('origin-sync-actions').hidden,false);
assert.equal(ids.get('package-update-actions').hidden,true);
assert.equal(queryAll('[data-panel-command="origin-sync"]')[0].disabled,true);
const commit={hash:'a'.repeat(40),short:'aaaaaaaa',subject:'中文标题',author:'Fixture author',date:'2026-11-04T12:00:00+08:00',message:'完整正文\n<script>not HTML</script>'};
const reviewed={checked:true,canSync:true,current:commit,incoming:[commit,commit],outgoing:[commit],stage:'检查完成'};
panels.receive({...state,page:'about',update,origin:reviewed});
assert.equal(ids.get('origin-head').children[0].children[0].textContent,'aaaaaaaa  中文标题');
assert.equal(ids.get('origin-incoming-list').children.length,2);
assert(ids.get('origin-incoming-list').children[0].children[1].textContent.includes(commit.message));
assert.equal(queryAll('[data-panel-command="origin-sync"]')[0].disabled,false);
assert.equal(ids.get('origin-outgoing').hidden,false);
panels.receive({...state,page:'about',update,busy:true,originBusy:true,originChecking:true,originElapsedSeconds:12,origin:{...reviewed,stage:'获取远端提交',detail:'Receiving objects: 45%'}});
assert(ids.get('origin-stage').textContent.includes('12 秒'));
assert.equal(ids.get('origin-detail').textContent,'Receiving objects: 45%');
assert.equal(ids.get('origin-progress').hidden,false);
panels.receive({...state,page:'about',update,origin:{...reviewed,codeUpdated:true,canSync:false,stage:'更新与启动完成'}});
assert.equal(ids.get('origin-incoming-title').textContent,'本次更新 · 2 个提交');
assert.equal(ids.get('origin-progress').hidden,true);
panels.receive({...state,page:'about',update,origin:{current:commit,stage:'检查失败',errorSummary:'请检查 Git 代理',canSync:false}});
assert.equal(ids.get('origin-error').hidden,false);
assert.equal(queryAll('[data-panel-command="origin-sync"]')[0].disabled,true);
panels.receive({...state,page:'about',update,busy:true});
assert.equal(queryAll('[data-panel-command="origin-sync"]')[0].disabled,true);
panels.receive({...state,page:'about',update,sourceMode:false});
assert.equal(ids.get('origin-sync-actions').hidden,true);
assert.equal(ids.get('package-update-actions').hidden,false);
panels.receive({...state,page:'about',sourceMode:false,update:{supported:false,status:'已停用发布包在线更新',canCheck:false,canDownload:false,canInstall:false}});
assert.equal(ids.get('package-update-actions').hidden,true);
assert.equal(ids.get('update-status').textContent,'已停用发布包在线更新');
for(const command of ['update-check','update-download','update-install'])
  assert.equal(queryAll(`[data-panel-command="${command}"]`)[0].disabled,true);
console.log('PASS HTML IDs, production GM path/character refresh, source/Release sync controls; no UI launched');

vm.runInContext(fs.readFileSync(path.join(root,'startup-progress.js'),'utf8'),context);
context.window.renderStartupProgress(null); assert(ids.get('startup-progress').hidden);
context.window.renderStartupProgress({percent:45,stage:'编译服务端',detail:'首次编译需要几分钟',state:'Running',active:true,seconds:71});
assert.equal(ids.get('startup-percent').textContent,'45%'); assert.equal(ids.get('startup-bar').value,45);
assert.equal(ids.get('startup-stage').textContent,'编译服务端'); assert.equal(ids.get('startup-elapsed').textContent,'已用 1 分 11 秒');
context.window.renderStartupProgress({percent:85,stage:'等待就绪',detail:'连接超时',state:'Failed',active:false,seconds:600});
assert.equal(ids.get('startup-progress').dataset.state,'failed'); assert.equal(ids.get('startup-detail').textContent,'连接超时'); assert(!ids.get('startup-progress').hidden);
context.window.renderStartupProgress({percent:100,stage:'服务端已就绪',detail:'',state:'Complete',active:false,seconds:25});
assert.equal(ids.get('startup-bar').value,100); assert.equal(ids.get('startup-progress').dataset.state,'complete');
console.log('PASS startup progress stage, percentage, elapsed time, failure retention and completion');

// Exercise the standalone window's real script against its own HTML and host bridge.
const mainElements = [...elements], mainIds = new Map(ids);
const syncHtml = fs.readFileSync(path.join(root, 'sync.html'), 'utf8');
elements.length = 0; ids.clear();
for (const [, tag, attributes] of syncHtml.matchAll(/<([a-z][\w-]*)\b([^>]*)>/gi)) {
  const attrs = {};
  for (const [, name, value] of attributes.matchAll(/([\w-]+)(?:="([^"]*)")?/g)) attrs[name] = value ?? '';
  const element = new Element(tag, attrs); elements.push(element);
  if (element.id) { assert(!ids.has(element.id), 'Duplicate sync ID'); ids.set(element.id, element); }
}
for (const file of ['origin.js','sync.js']) {
  for (const [, id] of fs.readFileSync(path.join(root,file),'utf8').matchAll(/\$\(['"]([^'"]+)['"]\)/g))
    assert(ids.has(id), file + ' references missing standalone #' + id);
}
let syncReceive;
context.window.chrome = {webview:{postMessage:message=>messages.push(message),addEventListener:(name,handler)=>syncReceive=handler}};
vm.runInContext(fs.readFileSync(path.join(root,'sync.js'),'utf8'),context);
assert.equal(messages.at(-1).action,'sync-ready');
const syncState={type:'sync-state',sourceMode:true,root:'E:/fixture',client:'E:/客户端',version:'0.3.1',serverUp:true,
  originReportPath:'E:/fixture/Work/OriginSync/test/sync.json',origin:{...reviewed,localBranch:'local-play',branch:'refs/heads/main',
    targetCommit:commit,files:[{status:'D',path:'旧 中文.txt'}],localChangesRead:true,localChanges:[{status:'MM',path:'<script>.txt'}]}};
syncReceive({data:syncState});
assert.equal(ids.get('sync-root').textContent,'E:/fixture');
assert.equal(ids.get('sync-branch').textContent,'local-play');
assert.equal(ids.get('sync-tracking').textContent,'origin/main');
assert(ids.get('sync-target').textContent.includes(commit.message));
assert.equal(ids.get('origin-head').children[0].open,true);
assert.equal(ids.get('sync-files').children[0].children[0].textContent,'删除');
assert.equal(ids.get('sync-files').children[0].children[1].textContent,'旧 中文.txt');
assert.equal(ids.get('sync-local').children[0].children[1].textContent,'<script>.txt');
assert.equal(ids.get('sync-apply').disabled,false);
ids.get('sync-refresh').listeners.click(); assert.equal(messages.at(-1).action,'sync-check');
ids.get('sync-apply').listeners.click(); assert.equal(messages.at(-1).action,'sync-apply');
syncReceive({data:{...syncState,busy:true,originChecking:true,originBusy:true}});
assert(ids.get('sync-apply').disabled && ids.get('sync-refresh').disabled && !ids.get('origin-cancel').hidden);
ids.get('origin-cancel').listeners.click(); assert.equal(messages.at(-1).action,'sync-cancel');
syncReceive({data:{...syncState,origin:{...syncState.origin,codeUpdated:true,canSync:false,backupRef:'refs/backup/head',worktreeRef:'refs/backup/worktree'}}});
assert.equal(ids.get('sync-backup').textContent,'refs/backup/head');
assert.equal(ids.get('sync-worktree').textContent,'refs/backup/worktree');
assert.match(ids.get('sync-local-title').textContent,/已备份/);
syncReceive({data:{...syncState,origin:{error:'full failure',errorSummary:'failure',canSync:false}}});
assert.equal(ids.get('sync-error').textContent,'full failure');
assert.equal(ids.get('sync-error-details').hidden,false);
assert.equal(ids.get('sync-local').children[0].textContent,'尚未读取本地改动。');
syncReceive({data:{type:'toast',message:'请先选择客户端目录'}});
assert.equal(ids.get('sync-message').textContent,'请先选择客户端目录');
syncReceive({data:{...syncState,sourceMode:false}});
assert(!ids.get('sync-unavailable').hidden && ids.get('sync-apply').disabled && ids.get('sync-refresh').disabled);
console.log('PASS independent sync window metadata, file lists, bridge commands, busy/release gating and recovery/failure details');
elements.splice(0, elements.length, ...mainElements); ids.clear();
for (const [id, element] of mainIds) ids.set(id, element);

context.window.renderStartupProgress({percent:100,stage:'已就绪',detail:'',state:'Complete',active:false,seconds:70,buildSeconds:46.41,startupSeconds:5.8});
assert.equal(ids.get('startup-timings').textContent,'编译部署：46.4 秒 · 服务启动：5.8 秒');
context.window.renderStartupProgress({percent:100,stage:'已就绪',detail:'',state:'Complete',active:false,seconds:8,buildReused:true,startupSeconds:5.8});
assert.equal(ids.get('startup-timings').textContent,'编译：已复用 · 服务启动：5.8 秒');
console.log('PASS separate build/start timing and cached-build display');

context.window.renderStartupProgress({percent:100,stage:'已就绪',state:'Complete',active:false,seconds:8,buildReused:true,serverReused:true,startupSeconds:0});
assert.equal(ids.get('startup-timings').textContent,'编译：已复用 · 服务端：已复用');
console.log('PASS live-server reuse display');
panels.open('saves');
const saveState={...state,page:'saves',saves:{summary:'MySQL snapshot',path:'D:/private backups',target:'127.0.0.1:8847 / s9a1_test_fixture',problem:'',rows:[{id:'snapshot-1',name:'source snapshot',time:'2026-11-20',size:'1 MiB',selected:true}],canBackup:true,canRestore:true}};
panels.receive(saveState);
assert.match(ids.get('saves-target').textContent,/8847.*s9a1_test/);
assert.equal(queryAll('[data-panel-command="backup"]')[0].disabled,false);
assert.equal(queryAll('[data-panel-command="restore"]')[0].disabled,false);
assert.equal(ids.get('backup-rows').children[0].children[0].children[0].type,'radio');
layer.listeners.click({target:{closest:selector=>selector==='button'?queryAll('[data-panel-command="restore"]')[0]:null}});
assert.equal(messages.at(-1).command,'restore');
panels.receive({...saveState,busy:true,saves:{...saveState.saves,canBackup:false,canRestore:false}});
assert.equal(queryAll('[data-panel-command="backup"]')[0].disabled,true);
assert.equal(queryAll('[data-panel-command="restore"]')[0].disabled,true);
assert.equal(queryAll('[data-panel-command="configure-saves"]')[0].disabled,true);
assert.match(queryAll('[data-panel-command="restore"]')[0].attrs['data-panel-command'],/restore/);
assert.match(html,/隔离恢复演练/);
assert(!html.includes('data-panel-command="delete-backups"'));
console.log('PASS local save snapshot selection, explicit isolated target, bridge command and maintenance busy gating');
