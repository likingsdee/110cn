'use strict';
(() => {
  if (window.chrome?.webview) return;
  const listeners = new Set();
  const state = { preview:true, authenticated:false, account:'', remember:true, hasSavedPassword:false, savedAccount:'', client:'D:/DNF115CN/Client', version:'1.0.9 · 浏览器预览', serverUp:true, busy:false, game:false, updateRunning:false, updatePercent:null, serverUpdateAvailable:false, multiClient:false, renderMode:'d3d11', maximized:false, stage:'准备好开始新的冒险', updateAvailable:false, releases:[], creditVersion:'1.0.9-preview', updateAvailable:false };
  const panel = { page:'', preview:true, busy:false, client:state.client, version:state.version, settings:{multiClient:false,remember:true,canRemember:true},update:{supported:true,status:'当前已是最新版本（浏览器预览）',notes:'预览桥不会下载或替换文件。桌面宿主接入后可执行在线更新。',percent:null,canCheck:true,canDownload:false,canInstall:false,canCancel:false}, assist:{accounts:[],canLaunchAlt:true,rapid:{enabled:false,hotkey:119,modifiers:2,keys:[{key:88,intervalMs:10,roleIds:[]}]},professions:[],dps:{enabled:false,colorMode:'byProfession'},rapidStatus:'预览模式 · 不发送按键',dpsStatus:'预览模式',}, wallpaper:{mode:'image',customPath:'',fileName:'',builtinAvailable:false,problem:''}, saves:{summary:'本机存档已保存 · 2 份备份（示例）',path:'D:/DNF115CN/Server/data/dnf115cn.db',rows:[{id:'preview-01',time:'2026-10-10 16:30:00',size:'12,480 KB',name:'dnf115cn-20261010-163000.db',selected:false},{id:'preview-02',time:'2026-10-09 21:18:36',size:'12,256 KB',name:'dnf115cn-20261009-211836.db',selected:false}],canBackup:true,canRestore:true,canDelete:false}, patches:[], logs:{text:'[16:30:00] INFO  浏览器预览桥接已就绪（示例）',details:false,server:'本地服务 · 预览状态',up:false,canToggle:true}, cache:{status:'未建立（示例）',percent:null,stage:'',canBuild:true,canCancel:false} };
  function emit(data){ for(const fn of listeners) fn({data}); }
  function stateMessage(){ emit({type:'state',...state,mods:{},videoSource:'',videoPoster:'',videoBuiltin:false,mediaSuspended:false}); }
  function panelMessage(){ emit({type:'panel-state',...panel,settings:{...panel.settings,multiClient:state.multiClient,remember:state.remember},update:panel.update}); }
  function toast(message){ emit({type:'toast',message}); }
  function handle(message){
    const a=message?.action||'';
    if(a==='ready'){ stateMessage(); return; }
    if(a==='login'){ state.authenticated=true; state.account=String(message.account||'123456'); state.hasSavedPassword=!!message.remember; state.savedAccount=state.account; state.stage='账号已登录，点击开始游戏'; emit({type:'account-ready'}); stateMessage(); return; }
    if(a==='logout'){ state.authenticated=false; state.account=''; state.hasSavedPassword=false; state.stage='准备好开始新的冒险'; stateMessage(); return; }
    if(a==='setting'){ if(message.key==='multiClient') state.multiClient=!!message.enabled; if(message.key==='remember') state.remember=!!message.enabled; stateMessage(); panel.settings={...panel.settings,multiClient:state.multiClient,remember:state.remember}; panelMessage(); return; }
    if(a==='render-mode'){ state.renderMode=message.value==='d3d9'?'d3d9':'d3d11'; stateMessage(); return; }
    if(a==='maximize'){ state.maximized=!state.maximized; stateMessage(); return; }
    if(a==='minimize'||a==='close'||a==='drag'||a==='resize'){ toast('浏览器预览：窗口控制由桌面宿主执行。'); return; }
    if(a==='launch'){ state.game=true; state.stage='游戏运行中（预览）'; stateMessage(); toast('浏览器预览：已模拟启动游戏。'); return; }
    if(a==='cancel'){ state.busy=false; state.stage='操作已取消'; stateMessage(); return; }
    if(a==='panel'){ panel.page=String(message.page||''); if(panel.page==='accounts') panel.assist.accounts=panel.assist.accounts||[]; panelMessage(); return; }
    if(a==='panel-command'){
      const c=message.command;
      if(c==='update-check'){ panel.update={...panel.update,status:'已检查更新：当前为 1.0.9-preview',notes:'浏览器预览不会访问更新服务器。',percent:null,canCheck:true,canDownload:false,canInstall:false,canCancel:false}; panelMessage(); return; }
      if(c==='update-download'){ panel.update={...panel.update,status:'预览模式不下载更新',canDownload:false}; panelMessage(); return; }
      if(c==='update-install'){ panel.update={...panel.update,status:'预览模式不安装更新',canInstall:false}; panelMessage(); return; }
      if(c==='wallpaper-mode'){ panel.wallpaper.mode=message.value||'image'; }
      else if(c==='select-backup'){ const row=panel.saves.rows.find(x=>x.id===message.id); if(row) row.selected=!row.selected; panel.saves.canDelete=panel.saves.rows.some(x=>x.selected); }
      else if(c==='select-all'){ const all=panel.saves.rows.every(x=>x.selected); panel.saves.rows.forEach(x=>x.selected=!all); panel.saves.canDelete=!all; }
      else if(c==='log-details'){ panel.logs.details=!!message.enabled; }
      else if(c==='clear-logs'){ panel.logs.text=''; }
      else if(c==='save-account'){ const account=String(message.account||'').trim(); if(account){ const found=panel.assist.accounts.find(x=>x.account===account); const row={account,name:String(message.name||account),current:account===state.account,available:true,running:false}; if(found) Object.assign(found,row); else panel.assist.accounts.push(row); emit({type:'account-saved',message:'小号已保存。'}); } }
      else if(c==='remove-account'){ panel.assist.accounts=panel.assist.accounts.filter(x=>x.account!==message.account); }
      else if(c==='launch-account'){ toast('浏览器预览：正式宿主会启动所选小号。'); }
      else if(c==='save-rapid'||c==='save-dps'){ toast('浏览器预览：设置已暂存。'); }
      else if(c==='backup'||c==='restore'||c==='delete-backups'||c==='cache'||c==='toggle-server'||c==='open-saves'||c==='open-logs'||c==='export-logs'||c==='choose-video'||c==='preview-account-restore'||c==='restore-account'||c==='restore-whole'||c==='refresh-saves'||c==='patch-defaults'||c==='cancel-account-restore'){ toast('浏览器预览：'+c+' 已触发。'); }
      panelMessage(); return;
    }
    if(a==='mod-command'){ toast('浏览器预览：MOD 操作已触发。'); return; }
    if(a==='news'||a==='guide'){ return; }
    toast('浏览器预览：'+a+' 已触发。');
  }
  window.chrome = window.chrome || {}; window.chrome.webview = { postMessage: handle, addEventListener: (name,fn) => { if(name==='message') listeners.add(fn); }, removeEventListener: (name,fn) => listeners.delete(fn) };
})();
