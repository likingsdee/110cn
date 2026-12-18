"use strict";
window.createLauncherAssist = ({send}) => {
  const $ = id => document.getElementById(id), editor = $('account-editor');
  let rapid = {enabled:false,hotkey:119,modifiers:2,keys:[{key:88,intervalMs:10,roleIds:[]}]}, rapidSignature = '', accountSignature = '', focusBefore = null;
  let professions = [], picker = null, pendingRapid = null, pendingDps = null, dpsSignature = '', dps = {enabled:false,colorMode:'byProfession'};
  function switchValue(button, enabled) { button.setAttribute('aria-checked', String(enabled)); button.querySelector('span').textContent = enabled ? 'ON' : 'OFF'; }
  function closeEditor() {
    if (editor.hidden) return;
    editor.hidden = true; $('assist-dialog').querySelector('.settings-layout').inert = false;
    $('alt-password').value = ''; $('account-error').textContent = ''; if (focusBefore?.isConnected) focusBefore.focus();
  }
  function openEditor(account = null) {
    $('toast').hidden = true; focusBefore = document.activeElement; editor.hidden = false; $('assist-dialog').querySelector('.settings-layout').inert = true;
    $('account-editor-title').textContent = account ? '编辑小号' : '添加小号';
    $('alt-account').value = account?.account || ''; $('alt-account').readOnly = !!account;
    $('alt-password').value = ''; $('alt-name').value = account?.name || ''; $('account-error').textContent = '';
    (account ? $('alt-password') : $('alt-account')).focus();
  }
  $('account-cancel').onclick = $('account-cancel-x').onclick = closeEditor;
  $('account-form').addEventListener('submit', e => {
    e.preventDefault(); $('account-error').textContent = '';
    send('panel-command', {command:'save-account',account:$('alt-account').value.trim(),password:$('alt-password').value,name:$('alt-name').value.trim()});
  });
  document.addEventListener('keydown', e => {
    if (editor.hidden) return;
    if (e.key === 'Escape') { e.preventDefault(); e.stopImmediatePropagation(); closeEditor(); }
    if (e.key === 'Tab') {
      e.stopImmediatePropagation();
      const items = [...editor.querySelectorAll('button,input')].filter(x => !x.disabled), first=items[0], last=items.at(-1);
      if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); }
      else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
    }
  });
  function keyName(key) { return key === 32 ? '空格' : key>=112 && key<=123 ? 'F'+(key-111) : key>=96 && key<=105 ? 'Num '+(key-96) : key>=106&&key<=111 ? ['Num *','Num +','Num ,','Num -','Num .','Num /'][key-106] : String.fromCharCode(key); }
  function allowed(key) { return key===32 || key>=48&&key<=57 || key>=65&&key<=90 || key>=96&&key<=123; }
  function capture(input, callback, combination) {
    input.addEventListener('keydown', e => {
      if (e.key === 'Tab') return;
      e.preventDefault(); e.stopPropagation();
      if (combination && e.key === 'Escape') { e.stopImmediatePropagation(); callback(0,0); return; }
      if (!allowed(e.keyCode) || e.metaKey || (!combination&&(e.ctrlKey||e.altKey||e.shiftKey))) return;
      callback(e.keyCode, (e.altKey?1:0)|(e.ctrlKey?2:0)|(e.shiftKey?4:0));
    });
  }
  function hotkeyLabel() { $('rapid-hotkey').value=rapid.hotkey ? (rapid.modifiers&2?'Ctrl + ':'')+(rapid.modifiers&1?'Alt + ':'')+(rapid.modifiers&4?'Shift + ':'')+keyName(rapid.hotkey) : ''; }
  function closePicker() {
    if(!picker)return;
    const {node,trigger}=picker;picker=null;trigger.setAttribute('aria-expanded','false');
    node.inert=true;node.hidden=true;
    // Keep the detached picker instance only for its exit transition; reopening owns a new node.
    setTimeout(()=>node.remove(),160);
  }
  function roleLabel(key) { return !key.roleIds?.length ? '全部' : key.roleIds.length===1 ? professions.find(p=>p.id===key.roleIds[0])?.name || '职业' : '已选 '+key.roleIds.length+' 职业'; }
  function chooseRoles(key,trigger) {
    if(picker?.trigger===trigger){closePicker();return;} closePicker();
    const node=document.createElement('div');node.className='profession-picker';node.setAttribute('role','group');node.setAttribute('aria-label','适用职业多选');
    picker={node,trigger};trigger.setAttribute('aria-expanded','true');
    function drawChoices(){
      node.replaceChildren(...[{id:-1,name:'全部'},...professions].map(prof=>{
        const label=document.createElement('label'),check=document.createElement('input');check.type='checkbox';check.dataset.role=prof.id;check.checked=!key.roleIds.length||key.roleIds.includes(prof.id);check.setAttribute('aria-label',prof.name);
        if(prof.id===-1)check.indeterminate=key.roleIds.length>0;
        check.onchange=()=>{
          let ids=key.roleIds.length?[...key.roleIds]:professions.map(p=>p.id);
          if(prof.id===-1)ids=[];else if(check.checked)ids.push(prof.id);else ids=ids.filter(id=>id!==prof.id);
          if(prof.id!==-1&&!ids.length){$('rapid-error').textContent='请至少选择一个职业，或选择全部。';drawChoices();return;}
          key.roleIds=ids.length===professions.length?[]:[...new Set(ids)].sort((a,b)=>a-b);trigger.querySelector('span').textContent=roleLabel(key);drawChoices();saveRapid();
        };
        label.append(check,document.createTextNode(prof.name));return label;
      }));
    }
    drawChoices();$('assist-dialog').append(node);
    const dialog=$('assist-dialog'),rect=dialog.getBoundingClientRect(),button=trigger.getBoundingClientRect(),scale=rect.width/dialog.offsetWidth;
    const width=Math.min(710,dialog.clientWidth-24);node.style.width=width+'px';
    node.style.left=Math.max(12,Math.min((button.right-rect.left)/scale-width,dialog.clientWidth-width-12))+'px';
    const below=(button.bottom-rect.top)/scale+8;
    node.style.top=(below+node.offsetHeight<dialog.clientHeight-12?below:Math.max(90,(button.top-rect.top)/scale-node.offsetHeight-8))+'px';
  }
  document.addEventListener('pointerdown',e=>{if(picker&&!picker.node.contains(e.target)&&!picker.trigger.contains(e.target))closePicker();});
  document.addEventListener('keydown',e=>{if(picker&&e.key==='Escape'){const trigger=picker.trigger;closePicker();trigger.focus();e.preventDefault();e.stopImmediatePropagation();}},true);
  document.addEventListener('launcher-panel-open',closePicker);
  window.addEventListener('resize',closePicker);
  capture($('rapid-hotkey'), (key,mods) => { rapid.hotkey=key;rapid.modifiers=mods;hotkeyLabel();saveRapid(); }, true);
  function drawRapid() {
    closePicker();switchValue($('rapid-toggle'),rapid.enabled);hotkeyLabel();
    $('rapid-rows').replaceChildren(...rapid.keys.map((key,index)=>{
      key.roleIds??=[];
      const row=document.createElement('div');row.className='rapid-row';
      const input=document.createElement('input');input.className='assist-input key-capture';input.readOnly=true;input.value=keyName(key.key);input.setAttribute('aria-label','连发按键 '+(index+1));
      capture(input,k=>{key.key=k;input.value=keyName(k);saveRapid();},false);
      const interval=document.createElement('input');interval.type='number';interval.min=10;interval.max=999;interval.className='assist-input';interval.value=key.intervalMs;interval.setAttribute('aria-label','连发间隔 '+(index+1));
      interval.oninput=()=>{key.intervalMs=interval.value===''?NaN:Number(interval.value);saveRapid();};
      const roles=document.createElement('button');roles.className='profession-trigger';roles.setAttribute('aria-label','适用职业 '+(index+1));roles.setAttribute('aria-expanded','false');
      const name=document.createElement('span'),arrow=document.createElement('i');name.textContent=roleLabel(key);arrow.textContent='⌄';roles.append(name,arrow);roles.onclick=()=>chooseRoles(key,roles);
      const remove=document.createElement('button');remove.className='rapid-remove';remove.textContent='×';remove.setAttribute('aria-label','移除连发键 '+(index+1));remove.onclick=()=>{rapid.keys.splice(index,1);drawRapid();saveRapid();};
      row.append(input,interval,roles,remove);return row;
    }));
    $('rapid-add').disabled=rapid.keys.length>=12;
  }
  function saveRapid() {
    let error=rapid.keys.some(k=>!Number.isInteger(k.intervalMs)||k.intervalMs<10||k.intervalMs>999)?'连发间隔为 10–999 毫秒。':new Set(rapid.keys.map(k=>k.key)).size!==rapid.keys.length?'连发按键不能重复。':rapid.hotkey&&rapid.modifiers===0&&rapid.keys.some(k=>k.key===rapid.hotkey)?'开启热键不能与连发键相同。':'';
    $('rapid-error').textContent=error;if(error)return;
    rapidSignature=pendingRapid=JSON.stringify(rapid);
    send('panel-command',{command:'save-rapid',value:structuredClone(rapid)});
  }
  $('rapid-toggle').onclick=()=>{rapid.enabled=!rapid.enabled;switchValue($('rapid-toggle'),rapid.enabled);saveRapid();};
  $('rapid-clear').onclick=()=>{rapid.keys=[];drawRapid();saveRapid();};
  $('rapid-add').onclick=()=>{if(rapid.keys.length>=12)return;const key=[88,67,90,65,83,68,70,71,72,81,87,69].find(k=>!rapid.keys.some(x=>x.key===k));if(key){rapid.keys.push({key,intervalMs:10,roleIds:[]});drawRapid();saveRapid();}};
  function drawDps(){switchValue($('dps-toggle'),dps.enabled);document.querySelectorAll('[name=dps-color]').forEach(input=>input.checked=input.value===dps.colorMode);}
  function saveDps(){ $('dps-error').textContent='';dpsSignature=pendingDps=JSON.stringify(dps);drawDps();send('panel-command',{command:'save-dps',value:structuredClone(dps)}); }
  $('dps-toggle').onclick=()=>{dps.enabled=!dps.enabled;saveDps();};
  document.querySelectorAll('[name=dps-color]').forEach(input=>input.onchange=()=>{if(input.checked){dps.colorMode=input.value;saveDps();}});
  function receive(next) {
    const assist=next.assist;if(!assist)return;
    professions=assist.professions||[];
    const sig=JSON.stringify([assist.accounts,assist.canLaunchAlt,next.busy]);
    if (next.page==='accounts' && sig!==accountSignature) {
      accountSignature=sig;
      const rows=assist.accounts.map(account=>{
        const slot=document.createElement('div');slot.className='alt-account';
        const button=document.createElement('button');button.className='alt-avatar';button.setAttribute('aria-label','启动小号 '+account.account);button.disabled=!assist.canLaunchAlt||account.running||!account.available;
        const img=document.createElement('img');img.src='assets/icon-default-user-avatar-BsxKX3e3.png';img.alt='';
        const hover=document.createElement('span');hover.className='avatar-hover';hover.textContent=account.running?'游戏中':'进入游戏';button.append(img,hover);button.onclick=()=>send('panel-command',{command:'launch-account',account:account.account});
        const name=document.createElement('div');name.className='alt-name';name.textContent=account.name||account.account;name.title=account.name||account.account;
        const id=document.createElement('div');id.className='alt-id';id.textContent=account.available?(account.name?account.account:account.current?'当前账号':'本地账号'):'请重新保存密码';
        const actions=document.createElement('div');actions.className='alt-actions';
        const edit=document.createElement('button');edit.textContent='编辑';edit.disabled=next.busy;edit.onclick=()=>openEditor(account);
        const remove=document.createElement('button');remove.textContent='移除';remove.disabled=next.busy;remove.onclick=()=>{if(remove.dataset.confirm==='yes')send('panel-command',{command:'remove-account',account:account.account});else{remove.dataset.confirm='yes';remove.textContent='确认移除';}};
        actions.append(edit,remove);slot.append(button,name,id,actions);if(account.running){const tag=document.createElement('span');tag.className='alt-running';tag.textContent='游戏中';slot.append(tag);}return slot;
      });
      for(let i=rows.length;i<10;i++){const slot=document.createElement('div');slot.className='alt-account';const add=document.createElement('button');add.className='alt-avatar alt-add';add.textContent='+';add.setAttribute('aria-label','添加小号 '+(i+1));add.disabled=next.busy;add.onclick=()=>openEditor();slot.append(add);rows.push(slot);}
      $('alt-account-grid').replaceChildren(...rows);
    }
    if(next.page==='rapid'){
      const sig=JSON.stringify(assist.rapid);
      if(!pendingRapid||sig===pendingRapid){pendingRapid=null;if(sig!==rapidSignature){rapidSignature=sig;rapid=structuredClone(assist.rapid);drawRapid();}}
      $('rapid-status').textContent=assist.rapidStatus;
      for(const b of document.querySelectorAll('[data-assist-page=rapid] button,[data-assist-page=rapid] input'))b.disabled=next.busy;
      $('rapid-add').disabled=next.busy||rapid.keys.length>=12;
    }
  }
  function receiveDps(next){
    const assist=next.assist;if(!assist||next.page!=='dps')return;
    const sig=JSON.stringify(assist.dps);
    if(!pendingDps||sig===pendingDps){pendingDps=null;if(sig!==dpsSignature){dpsSignature=sig;dps=structuredClone(assist.dps);drawDps();}}
    $('dps-status').textContent=assist.dpsStatus;
    for(const input of document.querySelectorAll('[data-assist-page=dps] button,[data-assist-page=dps] input'))input.disabled=next.busy;
  }
  function reply(message) {
    if(message.type==='account-saved'){closeEditor();$('assist-error').textContent='';}
    else { pendingRapid=pendingDps=null;const field=!editor.hidden?'account-error':!document.querySelector('[data-assist-page=rapid]').hidden?'rapid-error':!document.querySelector('[data-assist-page=dps]').hidden?'dps-error':'assist-error';$(field).textContent=message.message; }
  }
  return {receive:next=>{receive(next);receiveDps(next);},reply,closeEditor:()=>{closePicker();closeEditor();}};
};
