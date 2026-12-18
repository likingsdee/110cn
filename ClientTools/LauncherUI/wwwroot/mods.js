'use strict';
window.createLauncherMods = ({send}) => {
  const $=id=>document.getElementById(id), list=$('mod-packages'), editor=$('mod-config');
  let kind='resource', states={}, state={}, signature='', editing=null, draft=new Set(), permissions=new Set(), enabling=false, focusBefore=null, drag=null, frame=0, aiKey='', aiKeyClear=false, aiCustom=false, aiBaseUrl='', aiModel='', aiLabel=null, aiKeyText=null, aiKeyInput=null;
  // Common OpenAI-compatible endpoints for the custom AI service; the player types the model name the service offers.
  const aiPresets=[['DeepSeek','https://api.deepseek.com'],['通义千问','https://dashscope.aliyuncs.com/compatible-mode/v1'],['Kimi','https://api.moonshot.cn/v1'],['智谱','https://open.bigmodel.cn/api/paas/v4'],['豆包（火山方舟）','https://ark.cn-beijing.volces.com/api/v3'],['硅基流动','https://api.siliconflow.cn/v1'],['OpenRouter','https://openrouter.ai/api/v1'],['OpenAI','https://api.openai.com/v1'],['本机 Ollama','http://127.0.0.1:11434/v1'],['本机 LM Studio','http://127.0.0.1:1234/v1']];
  const command=(command,values={})=>send('mod-command',{command,kind,...values});
  const packs=()=>state.packages||[];
  function switchButton(label, selected) {
    const b=document.createElement('button');b.className='red-switch';b.setAttribute('role','switch');b.setAttribute('aria-label',label);
    b.append(document.createElement('span'),document.createElement('i')); toggle(b,selected);return b;
  }
  function toggle(b,value){b.setAttribute('aria-checked',String(!!value));b.querySelector('span').textContent=value?'ON':'OFF';}
  function closeEditor(){
    if(editor.hidden)return;
    editor.hidden=true;editing=null;
    $('assist-dialog').querySelector('.settings-layout').inert=false;
    $('assist-dialog').querySelector(':scope > .settings-header').inert=false;
    if(focusBefore?.isConnected)focusBefore.focus();
  }
  function aiService(){
    // The service the dialog currently selects; origin (scheme://host[:port]) is what a saved key is bound to.
    const ai=editing.ai;
    if(!aiCustom)return {host:ai.declared.host,model:ai.declared.model,local:ai.declared.local,origin:ai.declared.origin};
    let url=null;try{url=new URL(aiBaseUrl.trim());}catch{}
    const host=url?url.hostname:'';
    return {host:url?url.host:'',model:aiModel.trim(),local:host==='localhost'||host==='[::1]'||host.startsWith('127.'),origin:url?url.origin:''};
  }
  function refreshAi(){
    if(!editing?.ai)return;
    const s=aiService(),fits=!!editing.ai.keyHost&&editing.ai.keyHost===s.origin;
    let other='';try{other=editing.ai.keyHost?new URL(editing.ai.keyHost).host:'';}catch{}
    if(aiLabel)aiLabel.textContent='允许联网 AI：把玩家与假人的聊天内容发送到 '+(s.host?s.host+(s.model?'（'+s.model+'）':''):'你填写的服务')+'；不开启时脚本照常运行，只是不能联网'+(state.aiGateway===false?'。注意：本机已在 Server/config/ai-gateway.json 关闭了所有 MOD 的联网 AI':'');
    if(aiKeyText)aiKeyText.textContent=s.local?'API Key：本机模型服务通常不需要，可留空':'API Key：每位使用者填写自己的 Key，只加密保存在本机，不随 MOD 分享';
    if(aiKeyInput)aiKeyInput.placeholder=fits?'已保存（留空则不修改）':other?'已保存的 Key 属于 '+other+'，请填写这个服务的 Key':s.local?'可留空':'粘贴你的 API Key';
  }
  function drawConfiguration(){
    $('mod-config-rows').replaceChildren(...editing.components.map(c=>{
      const row=document.createElement('div');row.className='mod-choice';const text=document.createElement('div'),title=document.createElement('strong'),hint=document.createElement('small');
      title.textContent=c.title;hint.textContent=c.description;text.append(title,hint);
      const sw=switchButton(c.title,draft.has(c.id));sw.dataset.modComponent=c.id;
      sw.onclick=()=>{if(draft.has(c.id))draft.delete(c.id);else draft.add(c.id);toggle(sw,draft.has(c.id));};
      row.append(text,sw);return row;
    }));
    aiLabel=aiKeyText=aiKeyInput=null;
    for(const permission of editing.permissions||[]){
      const row=document.createElement('label');row.className='mod-choice mod-permission';
      const check=document.createElement('input');check.type='checkbox';check.checked=permissions.has(permission);
      check.onchange=()=>check.checked?permissions.add(permission):permissions.delete(permission);
      const text=document.createElement('span');text.textContent={trade:'允许交易：可收取玩家物品和金币，并交付声明库存',stall:'允许摆摊：假人可开设副职业摊位，向玩家收取摊位费并为其分解物品',gift:'允许赠送：可通过邮件发放声明库存',presence:'读取在线玩家位置并前往：假人可查看全服在线玩家坐标，跨区域拜访或跟随玩家',shop:'允许开店：假人可出售声明库存换取金币',announce:'向玩家发送系统提示：可在区域、城镇或全服发送提示文字'}[permission]||permission;
      if(permission==='ai')aiLabel=text;
      row.append(check,text);$('mod-config-rows').append(row);
    }
    if(editing.ai){
      // API6 model service: the MOD's own or this player's OpenAI-compatible one; a saved key only fits the host it was typed for.
      const block=document.createElement('div');block.className='mod-ai-service';
      const heading=document.createElement('strong');heading.textContent='模型服务';block.append(heading);
      const choice=(label,selected,custom)=>{
        const row=document.createElement('label');row.className='mod-choice mod-permission';
        const radio=document.createElement('input');radio.type='radio';radio.name='mod-ai-service';radio.checked=selected;
        radio.onchange=()=>{if(radio.checked){aiCustom=custom;drawConfiguration();}};
        const text=document.createElement('span');text.textContent=label;row.append(radio,text);return row;
      };
      const field=(label,placeholder,value,maximum,update)=>{
        const row=document.createElement('label');row.className='mod-choice mod-ai-key';
        const text=document.createElement('span');text.textContent=label;
        const input=document.createElement('input');input.className='assist-input';input.autocomplete='off';input.spellcheck=false;input.maxLength=maximum;
        input.placeholder=placeholder;input.value=value;input.oninput=()=>{update(input.value);refreshAi();};
        row.append(text,input);return {row,input};
      };
      block.append(choice('使用 MOD 自带的服务：'+editing.ai.declared.host+'（'+editing.ai.declared.model+'）',!aiCustom,false),
        choice('自定义：任何兼容 OpenAI 接口的服务',aiCustom,true));
      if(aiCustom){
        const url=field('服务地址（填到 /chat/completions 之前的部分）','https://…/v1',aiBaseUrl,512,v=>{aiBaseUrl=v;});
        const presets=document.createElement('div');presets.className='mod-ai-presets';
        for(const [name,value] of aiPresets){
          const b=document.createElement('button');b.type='button';b.textContent=name;b.title=value;
          b.onclick=()=>{aiBaseUrl=url.input.value=value;refreshAi();};presets.append(b);
        }
        const model=field('模型','填写该服务提供的模型名',aiModel,128,v=>{aiModel=v;});
        block.append(url.row,presets,model.row);
      }
      $('mod-config-rows').append(block);
      const row=document.createElement('label');row.className='mod-choice mod-ai-key';
      aiKeyText=document.createElement('span');
      aiKeyInput=document.createElement('input');aiKeyInput.type='password';aiKeyInput.className='assist-input';aiKeyInput.autocomplete='off';aiKeyInput.spellcheck=false;aiKeyInput.maxLength=4096;
      aiKeyInput.value=aiKey;aiKeyInput.oninput=()=>{aiKey=aiKeyInput.value;};
      row.append(aiKeyText,aiKeyInput);$('mod-config-rows').append(row);
      if(editing.ai.keyStored){
        const clear=document.createElement('label');clear.className='mod-choice mod-permission';
        const check=document.createElement('input');check.type='checkbox';check.checked=aiKeyClear;check.onchange=()=>{aiKeyClear=check.checked;};
        const hint=document.createElement('span');hint.textContent='清除已保存的 API Key';clear.append(check,hint);$('mod-config-rows').append(clear);
      }
    }
    refreshAi();
    if((editing.events||[]).length){const names={'player.login':'登录','player.logout':'下线','player.level':'升级','player.growth':'转职/觉醒','player.expertJob':'获得副职业','quest.completed':'任务完成','dungeon.cleared':'副本通关','equipment.reinforce':'强化','equipment.amplify':'增幅','equipment.forge':'锻造','equipment.enchant':'附魔','equipment.upgrade':'装备升级','card.upgrade':'卡片升级','emblem.upgrade':'徽章升级','item.loot':'副本拾取','player.area':'换区','player.dungeonEnter':'进入副本','player.dungeonLeave':'离开副本','player.fame':'名望变化','player.chat':'全服聊天'};const hint=document.createElement('p');hint.textContent='接收玩家事件：'+editing.events.map(e=>names[e]||e).join('、');$('mod-config-rows').append(hint);}
    if((editing.dependencies||[]).length){const hint=document.createElement('p');hint.textContent='依赖：'+editing.dependencies.map(d=>d.id+' '+d.version+(d.optional?'（可选）':'')).join('；');$('mod-config-rows').append(hint);}
    if(editing.library){const hint=document.createElement('p');hint.textContent='使用此资料库的 MOD：'+((editing.usedBy||[]).map(p=>p.name||p.id).join('、')||'暂无');$('mod-config-rows').append(hint);}
    if(editing.homepage){const hint=document.createElement('p');hint.textContent='来源：'+editing.homepage;hint.style.overflowWrap='anywhere';$('mod-config-rows').append(hint);}
  }
  function openConfiguration(pack,enable=false){
    helpMode(false);
    editing=pack;enabling=enable;aiKey='';aiKeyClear=false;aiCustom=!!pack.ai?.custom;aiBaseUrl=pack.ai?.baseUrl||'';aiModel=pack.ai?.customModel||'';permissions=new Set(pack.approvedPermissions||[]);draft=new Set(pack.components.filter(c=>c.selected).map(c=>c.id));focusBefore=document.activeElement;
    $('mod-config-title').textContent=pack.name+' · 配置';$('mod-config-description').textContent=pack.description||'选择要启用的组件。';
    editor.hidden=false;
    $('assist-dialog').querySelector('.settings-layout').inert=true;
    $('assist-dialog').querySelector(':scope > .settings-header').inert=true;
    drawConfiguration();$('mod-config-x').focus();
  }
  function helpMode(show){
    $('mod-help-content').hidden=!show;
    $('mod-config-rows').parentElement.hidden=show;
    $('mod-config-save').parentElement.hidden=show;
    $('mod-help-actions').hidden=!show;
    editor.classList.toggle('show-help',show);
    $('mod-config-x').setAttribute('aria-label',show?'关闭 MOD 操作说明':'关闭 MOD 配置');
  }
  function helpPage(page){
    editor.querySelectorAll('[data-mod-help-tab]').forEach(b=>b.setAttribute('aria-selected',String(b.dataset.modHelpTab===page)));
    editor.querySelectorAll('[data-mod-help-page]').forEach(p=>p.hidden=p.dataset.modHelpPage!==page);
    $('mod-help-content').scrollTop=0;
  }
  $('mod-help').onclick=()=>{
    editing=null;focusBefore=document.activeElement;helpMode(true);helpPage('use');
    $('mod-config-title').textContent=(kind==='script'?'脚本 MOD':'资源 MOD')+' 操作说明';editor.hidden=false;
    $('assist-dialog').querySelector('.settings-layout').inert=true;
    $('assist-dialog').querySelector(':scope > .settings-header').inert=true;
    $('mod-config-x').focus();
  };
  editor.querySelectorAll('[data-mod-help-tab]').forEach(b=>b.onclick=()=>helpPage(b.dataset.modHelpTab));
  $('mod-help-close').onclick=closeEditor;
  function ordered(){const all=packs();return [...new Set([...(state.order||[]),...all.map(p=>p.id)])].map(id=>all.find(p=>p.id===id)).filter(Boolean);}
  function saveOrder(){command('reorder',{order:[...list.children].map(r=>r.dataset.package)});}
  function moveRow(y){
    if(!drag)return;
    const others=[...list.children].filter(r=>r!==drag.row), before=others.find(r=>{const b=r.getBoundingClientRect();return y<(b.top+b.bottom)/2;});
    list.insertBefore(drag.row,before||null);
  }
  function scrollDrag(){
    if(!drag)return;
    const box=list.getBoundingClientRect(),step=drag.y<box.top+45?-14:drag.y>box.bottom-45?14:0;
    if(step){list.scrollTop+=step;moveRow(drag.y);}frame=requestAnimationFrame(scrollDrag);
  }
  function finishDrag(cancel=false){
    if(!drag)return;
    drag.row.classList.remove('dragging');drag.handle.setAttribute('aria-grabbed','false');
    const changed=drag.original!==[...list.children].map(r=>r.dataset.package).join('|');drag=null;cancelAnimationFrame(frame);
    if(changed&&!cancel)saveOrder();else if(cancel){signature='';render(state);}
  }
  list.addEventListener('pointermove',e=>{if(drag){e.preventDefault();drag.y=e.clientY;moveRow(e.clientY);}});
  list.addEventListener('pointerup',()=>finishDrag());list.addEventListener('pointercancel',()=>finishDrag(true));
  list.addEventListener('lostpointercapture',()=>finishDrag(true));
  function row(pack,index){
    const row=document.createElement('div');row.className='mod-list-row';row.dataset.package=pack.id;row.setAttribute('role','listitem');
    const handle=document.createElement('button');handle.className='mod-drag';handle.textContent='⠿';handle.title='拖拽排序；也可用上下方向键';handle.setAttribute('aria-label','调整 '+pack.name+' 的优先级');
    handle.onpointerdown=e=>{if(e.button!==0||state.busy)return;e.preventDefault();handle.focus();drag={row,handle,y:e.clientY,original:[...list.children].map(r=>r.dataset.package).join('|')};row.classList.add('dragging');handle.setAttribute('aria-grabbed','true');list.setPointerCapture(e.pointerId);scrollDrag();};
    handle.onkeydown=e=>{if(state.busy||!['ArrowUp','ArrowDown'].includes(e.key))return;e.preventDefault();if(e.key==='ArrowUp'&&row.previousElementSibling)list.insertBefore(row,row.previousElementSibling);else if(e.key==='ArrowDown'&&row.nextElementSibling)list.insertBefore(row.nextElementSibling,row);saveOrder();};
    const number=document.createElement('span');number.className='mod-rank';number.textContent=String(index+1).padStart(2,'0');
    const text=document.createElement('div');text.className='mod-list-text';const title=document.createElement('strong'),meta=document.createElement('small');title.textContent=pack.name;meta.textContent=(pack.version||'')+(pack.author?' · '+pack.author:'')+(pack.pvf?' · PVF 扩展':'')+(pack.robots?' · 假人行为':'')+(pack.rules?' · 服务端事件':'');text.append(title,meta);
    const config=document.createElement('button');config.className='mod-config-button';config.textContent='⚙';config.dataset.modConfig=pack.id;config.title='配置 '+pack.name;config.setAttribute('aria-label',config.title);config.onclick=()=>openConfiguration(pack);
    const sw=switchButton('开启 '+pack.name,pack.enabled);sw.dataset.modPackage=pack.id;
    sw.onclick=()=>{if(!pack.enabled&&((pack.permissions||[]).some(p=>!(pack.approvedPermissions||[]).includes(p))||pack.ai&&!pack.ai.local&&!pack.ai.keySaved))openConfiguration(pack,true);else command('package-toggle',{package:pack.id,enabled:!pack.enabled});};
    if(pack.library)meta.textContent+=' · 预设库';
    if((pack.dependencies||[]).length)meta.textContent+=' · 依赖 '+pack.dependencies.map(d=>d.id).join('、');
    for(const b of [handle,config,sw])b.disabled=state.busy||!state.available;
    row.append(handle,number,text,config,sw);return row;
  }
  function render(next){
    if(!next)return;state={...next,busy:!!next.busy||!!next.scanning};
    const ps=JSON.stringify([packs(),state.order,state.missing,state.scanning,state.busy,state.available]);
    if(!drag&&ps!==signature){signature=ps;const focused=document.activeElement?.closest('[data-package]')?.dataset.package,handleFocus=document.activeElement?.classList.contains('mod-drag');list.replaceChildren(...ordered().map(row));if(handleFocus&&focused)[...list.children].find(r=>r.dataset.package===focused)?.querySelector('.mod-drag').focus();
      $('mod-missing').replaceChildren(...(state.scanning?[]:state.missing||[]).map(id=>{const row=document.createElement('div');row.className='mod-choice mod-library-errors';const text=document.createElement('span');text.textContent='无法读取已开启的 MOD：'+id;const button=document.createElement('button');button.className='panel-button';button.textContent='关闭并恢复';button.disabled=state.busy;button.onclick=()=>command('package-toggle',{package:id,enabled:false});row.append(text,button);return row;}));
    }
    if(editing&&!packs().some(p=>p.id===editing.id))closeEditor();
    for(const id of ['mod-config-save','mod-defaults'])$(id).disabled=!!state.busy;
    $('mod-empty').hidden=!!state.scanning||state.libraryReady===false||(state.packages||[]).length>0;
    $('mod-library-errors').textContent=(state.libraryProblems||[]).join('\n');$('mod-library-errors').hidden=!(state.libraryProblems||[]).length;
    $('mod-folder').disabled=$('mod-refresh').disabled=!!state.busy;
    $('mod-state').textContent=state.scanning?'正在扫描':state.working?'正在应用 MOD':state.recovery?'需要恢复未完成操作':state.pending?'等待生效':state.applied?'已开启':'已关闭';
    $('mod-state').dataset.status=state.problem?'error':state.pending?'pending':state.applied?'on':'off';
    $('mod-progress').textContent=state.libraryProgress||state.progress||(state.pending?(state.game?'退出所有游戏窗口后自动生效':'选择已保存，等待应用'):state.applied?'当前开启 '+state.count+' 个'+(kind==='script'?'脚本':'资源')+' MOD':'开启 MOD 后使用其默认配置');
    $('mod-error').textContent=state.problem||'';$('mod-error').hidden=!state.problem;
    $('mod-retry').hidden=!state.problem&&!state.recovery;$('mod-retry').disabled=state.busy||!state.available;$('mod-working').hidden=!state.working&&!state.libraryProgress;
  }
  $('mod-config-cancel').onclick=$('mod-config-x').onclick=closeEditor;
  $('mod-defaults').onclick=()=>{draft=new Set(editing.components.filter(c=>c.defaultSelected).map(c=>c.id));drawConfiguration();};
  $('mod-config-save').onclick=()=>{const values={package:editing.id,components:[...draft],permissions:[...permissions],fingerprint:editing.fingerprint};if(enabling)values.enabled=true;if(editing.ai){values.aiCustom=aiCustom;if(aiCustom){values.aiBaseUrl=aiBaseUrl.trim();values.aiModel=aiModel.trim();}if(aiKey.trim())values.aiKey=aiKey.trim();if(aiKeyClear)values.aiKeyClear=true;}aiKey='';closeEditor();command('configure',values);};
  $('mod-runtime-refresh').onclick=()=>command('diagnostics');$('mod-runtime-export').onclick=()=>command('export-diagnostics');
  function diagnostics(data){
    const rows=$('mod-runtime-rows');rows.replaceChildren();
    for(const robot of data.robots||[]){
      const details=document.createElement('details'),summary=document.createElement('summary'),text=document.createElement('p'),logs=document.createElement('pre');
      summary.textContent=(robot.name||robot.definition)+' · '+({waiting:'等待出场',town:'城镇活动',party:'跟随队伍',error:'脚本异常',disabled:'已停用'}[robot.status]||robot.status); text.textContent=robot.package+'/'+robot.definition+' · '+(robot.message||'')+' · 区域 '+(robot.town??'—')+'/'+(robot.area??'—');
      logs.textContent=(robot.logs||[]).map(l=>new Date(l.time*1000).toLocaleTimeString()+' '+l.text).join('\n')||'暂无日志';
      const clear=document.createElement('button');clear.textContent='清空收取背包';clear.className='panel-button';clear.disabled=robot.trading;clear.onclick=()=>command('clear-robot-inventory',{id:robot.id});
      details.append(summary,text,logs,clear);rows.append(details);
    }
    for(const robot of data.orphans||[]){const row=document.createElement('p'),button=document.createElement('button');row.textContent='停用数据：'+robot.package+'/'+robot.definition+' ';button.textContent='清理';button.className='panel-button';button.onclick=()=>command('cleanup-robot',{id:robot.id});row.append(button);rows.append(row);}
    if(!rows.children.length)rows.textContent='当前没有假人定义或停用数据。';
  }
  $('mod-retry').onclick=()=>command('retry');
  $('mod-folder').onclick=()=>command('open-folder');$('mod-refresh').onclick=()=>command('refresh');
  document.addEventListener('launcher-panel-open',e=>{
    finishDrag(true);closeEditor();
    if(!['resource-mods','script-mods'].includes(e.detail?.page))return;
    kind=e.detail.page==='script-mods'?'script':'resource';signature='';
    const script=kind==='script',title=script?'脚本 MOD':'资源 MOD';
    $('mod-runtime').hidden=!script;
    $('mod-heading').textContent=title;$('mod-folder').textContent=script?'脚本文件夹':'资源文件夹';
    $('mod-intro').textContent=script?'假人行为、聊天与组队响应、服务端事件。将包放入 Mods/Scripts，复制完成后点击刷新。':'PVF、图片、声音与视频。将包放入 Mods/Resources，复制完成后点击刷新。';
    $('mod-empty').textContent='尚未添加'+title+'。支持包目录、.zip 和 .dnfmod；点击上方文件夹按钮添加。';
    $('mod-packages').setAttribute('aria-label',title+' 优先级列表');
    $('mod-footer-hint').textContent='点击齿轮配置，拖动手柄排序；越靠上优先级越高。游戏运行时保存选择，退出后生效。'+(script?'下次启动服务加载脚本。':'PVF 变化后，下次启动自动准备缓存。');
    editor.querySelectorAll('[data-mod-help-kind]').forEach(el=>el.hidden=el.dataset.modHelpKind!==kind);
    editor.querySelector('[data-mod-help-tab=config]').textContent=script?'生命周期与事件':'配置与 PVF';
    render(states[script?'scripts':'resources']||{});
  });
  document.addEventListener('launcher-panel-close',()=>{finishDrag(true);closeEditor();});
  document.addEventListener('keydown',e=>{
    if(drag&&e.key==='Escape'){e.preventDefault();e.stopImmediatePropagation();finishDrag(true);return;}
    if(editor.hidden)return;
    if(e.key==='Escape'){e.preventDefault();e.stopImmediatePropagation();closeEditor();}
    if(e.key==='Tab'){e.stopImmediatePropagation();const items=[...editor.querySelectorAll('button,input,a[href]')].filter(b=>!b.disabled&&b.getClientRects().length),first=items[0],last=items.at(-1);if(e.shiftKey&&document.activeElement===first){e.preventDefault();last.focus();}else if(!e.shiftKey&&document.activeElement===last){e.preventDefault();first.focus();}}
  },true);
  function receive(next){
    if(!next)return;
    if(next.resources||next.scripts){states=next;render(states[kind==='script'?'scripts':'resources']);}
    else render(next);
  }
  return {receive,diagnostics};
};
