'use strict';
window.createLauncherPanels = ({send}) => {
  const $ = id => document.getElementById(id), layer = $('panel-layer');
  const assistPages = ['accounts', 'rapid', 'dps', 'saves', 'gm', 'patches', 'logs', 'cache', 'resource-mods', 'script-mods'];
  const assist = window.createLauncherAssist({send});
  const originView = window.createOriginView();
  const systemPages = ['general', 'client', 'wallpaper', 'about'];
  let active = '', dialog = null, previousFocus = null;
  let gmDatabaseId = '';
  let restoreState = null, restoreSession = '', restoreRequest = 0, restoreTimer = 0, restoreBusy = false, restoreTargetEdited = false;
  const inertBefore = new Map(), signatures = new Map();
  function setSwitch(button, value) {
    button.setAttribute('aria-checked', String(!!value));
    button.querySelector('span').textContent = value ? 'ON' : 'OFF';
  }
  function close() {
    if (!dialog) return;
    if (!$('save-account-restore').hidden) { send('panel-command', {command:'cancel-account-restore'}); return; }
    document.dispatchEvent(new Event('launcher-panel-close'));
    assist.closeEditor(); dialog.close(); dialog = null; active = ''; layer.hidden = true;
    for (const [node, value] of inertBefore) node.inert = value;
    inertBefore.clear(); send('panel', {page: ''});
    if (previousFocus?.isConnected && !previousFocus.closest('[hidden]')) previousFocus.focus();
  }
  function open(page = 'accounts') {
    if (page === 'mods') page = 'resource-mods';
    if (!assistPages.includes(page) && !systemPages.includes(page)) return;
    document.dispatchEvent(new CustomEvent('launcher-panel-open',{detail:{page}}));
    const group = assistPages.includes(page) ? 'assist' : 'system';
    const next = $(group + '-dialog');
    if (!dialog) {
      previousFocus = document.activeElement;
      for (const node of $('stage').children) if (node !== layer && node.id !== 'toast') { inertBefore.set(node, node.inert); node.inert = true; }
    } else if (dialog !== next) dialog.close();
    assist.closeEditor(); active = page; dialog = next; layer.hidden = false; $('toast').hidden = true;
    if (!dialog.open) dialog.show();
    document.querySelectorAll(`[data-${group}-tab]`).forEach(b => {
      const selected = b.dataset[group + 'Tab'] === page;
      b.classList.toggle('selected', selected); if (selected) b.setAttribute('aria-current', 'page'); else b.removeAttribute('aria-current');
    });
    document.querySelectorAll(`[data-${group}-page]`).forEach(s => s.hidden = !s.dataset[group + 'Page'].split(' ').includes(page));
    dialog.querySelector('.settings-content').scrollTop = 0;
    dialog.focus({preventScroll:true});
    send('panel', {page});
  }
  function changed(key, value, draw) {
    const signature = JSON.stringify(value); if (signatures.get(key) === signature) return;
    signatures.set(key, signature); draw();
  }
  function restoreFields() {
    return {session:restoreSession, request:restoreRequest, id:$('restore-account-select').value,
      name:$('restore-account-name').value.trim()};
  }
  function restorePasswordError() {
    const password = $('restore-account-password').value;
    return password.length < 4 || password.length > 64 || new TextEncoder().encode(password).length > 128 || /[\x00-\x1f\x7f-\x9f]/.test(password) ? '请设置 4~64 位新密码，不能包含控制字符。' : '';
  }
  function refreshRestoreControls() {
    if (!restoreState) return;
    const fields = restoreFields(), matches = (restoreState.request || 0) === fields.request &&
      String(restoreState.selected) === fields.id && restoreState.name === fields.name;
    const checking = !matches || restoreState.checking;
    const preview = !checking && !restoreState.error ? restoreState.preview : null;
    const replace = !!preview?.replacedAccountId, needsPassword = !!preview && !replace;
    if (replace) $('restore-account-password').value = '';
    $('restore-account-password-row').hidden = !needsPassword;
    const passwordError = needsPassword ? restorePasswordError() : '';
    $('save-account-restore').querySelectorAll('button,input,select').forEach(control => control.disabled = restoreBusy);
    const apply = $('save-account-restore').querySelector('[data-panel-command="restore-account"]');
    apply.disabled = restoreBusy || checking || !preview || !restoreState.canApply || !!passwordError;
    apply.textContent = replace ? '覆盖这个账号' : preview ? '恢复并加入双开' : '恢复选中账号';
    $('restore-account-error').textContent = checking ? '正在检查账号…' : restoreState.error || ($('restore-account-password').value ? passwordError : '');
    $('restore-character-list').textContent = !checking && restoreState.preview ? restoreState.preview.characters.map(c => c.name === c.importedName ? c.name : c.name + ' → ' + c.importedName + '（重名）').join('、') || '该账号暂无角色' : '';
    const source = restoreState.accounts.find(a => String(a.id) === fields.id);
    const transfer = preview ? '将来源账号 ' + source.name + ' 的 ' + preview.characters.length + ' 个角色恢复到目标账号 ' + fields.name + '。' : '';
    $('restore-account-hint').textContent = !preview ? '选择备份中的来源账号，再填写要恢复到的本地目标账号。' : transfer + (replace
      ? '目标现有 ' + preview.replacedCharacters + ' 个角色，覆盖后为 ' + preview.characters.length + ' 个角色，当前密码保持不变。覆盖前自动备份，其他账号保持不变。'
      : '本地没有这个账号，填写新密码后新建并加入“双开 / 小号”。其他账号保持不变。');
    if (preview?.skippedAdventures) $('restore-account-hint').textContent += '来源有 ' + preview.skippedAdventures + ' 个未结束的副本，仅恢复已保存进度，不恢复现场或补发奖励。';
  }
  function previewRestore(immediate = false) {
    if (!restoreState || restoreBusy) return;
    clearTimeout(restoreTimer); restoreRequest++; refreshRestoreControls();
    const publish = () => send('panel-command', {command:'preview-account-restore', ...restoreFields()});
    if (immediate) publish(); else restoreTimer = setTimeout(publish, 180);
  }
  function receive(next) {
    if (next.page !== active || !dialog) return;
    assist.receive(next);
    setSwitch($('setting-multi'), next.settings.multiClient);
    $('setting-multi').disabled = next.busy;
    $('settings-client-path').textContent = next.client || '尚未选择客户端';
    $('settings-version').textContent = '版本 ' + next.version;
    if (active === 'about' && next.update) {
      const update = next.update;
      $('origin-sync-actions').hidden = !next.sourceMode;
      $('package-update-actions').hidden = !!next.sourceMode || !update.supported;
      $('origin-view').hidden = !next.sourceMode;
      $('about-brand').hidden = $('package-update-info').hidden = !!next.sourceMode;
      if (next.sourceMode) originView.receive(next);
      $('update-status').textContent = update.status;
      $('update-notes').textContent = update.notes; $('update-notes').hidden = !update.notes;
      $('update-progress').hidden = update.percent == null; $('update-progress').value = update.percent || 0;
      $('update-cancel').hidden = !update.canCancel;
      for (const [command, enabled] of [['update-check',update.canCheck],['update-download',update.canDownload],['update-install',update.canInstall]])
        document.querySelector(`[data-panel-command="${command}"]`).disabled = !enabled;
    }
    if (active === 'wallpaper') {
      const wallpaper = next.wallpaper;
      document.querySelectorAll('[data-wallpaper]').forEach(b => {
        b.setAttribute('aria-pressed', String(b.dataset.wallpaper === wallpaper.mode));
        b.disabled = next.busy || (b.dataset.wallpaper === 'builtin' && !wallpaper.builtinAvailable);
      });
      $('wallpaper-file-name').textContent = wallpaper.fileName || '尚未选择视频';
      $('wallpaper-file-path').textContent = wallpaper.customPath || '选择本机视频文件作为背景';
      $('wallpaper-status').textContent = wallpaper.mode === 'custom' ? '当前使用' : '';
      $('wallpaper-error').textContent = wallpaper.problem;
      $('wallpaper-error').hidden = !wallpaper.problem;
      document.querySelector('[data-panel-command="choose-video"]').disabled = next.busy;
    }
    if (active === 'saves') {
      const saves = next.saves;
      const restore = saves.restore, restoreDialog = $('save-account-restore'), wasHidden = restoreDialog.hidden;
      restoreDialog.hidden = !restore;
      if (restore) {
        $('restore-source').textContent = '来源：' + restore.file;
        changed('restore-accounts', restore.accounts, () => {
          $('restore-account-select').replaceChildren(...restore.accounts.map(account => {
            const option = document.createElement('option'); option.value = String(account.id);
            option.textContent = account.name + ' · ' + account.characters + ' 个角色'; return option;
          }));
        });
        if (restoreSession !== (restore.session || 'preview')) {
          clearTimeout(restoreTimer); restoreSession = restore.session || 'preview'; restoreRequest = restore.request || 0;
          restoreTargetEdited = false;
          $('restore-account-select').value = String(restore.selected); $('restore-account-name').value = restore.name;
          $('restore-account-password').value = '';
        }
        if ((restore.request || 0) >= restoreRequest) restoreState = restore;
        restoreBusy = next.busy; $('restore-scope').textContent = restore.scope; refreshRestoreControls();
        if (wasHidden) $('restore-account-select').focus();
      } else {
        clearTimeout(restoreTimer); restoreState = null; restoreSession = ''; $('restore-account-password').value = '';
        if (!wasHidden) document.querySelector('[data-panel-command="restore"]').focus();
      }
      $('saves-summary').textContent = saves.summary; $('saves-path').textContent = saves.path;
      $('saves-target').textContent = saves.target || '尚未配置隔离演练目标';
      $('saves-problem').textContent = saves.problem || '';
      document.querySelector('[data-panel-command="configure-saves"]').disabled = next.busy;
      changed('saves', saves.rows, () => {
        const rows = saves.rows.map(row => {
          const label = document.createElement('label'); label.className = 'backup-row' + (row.selected ? ' checked' : '');
          const first = document.createElement('span'), check = document.createElement('input'); check.type = 'radio'; check.name = 'save-backup'; check.dataset.backup = row.id; check.checked = row.selected; check.setAttribute('aria-label', '选择备份 ' + row.name);
          first.append(check, document.createTextNode(row.time));
          const size = document.createElement('span'), name = document.createElement('span'); size.textContent = row.size; name.textContent = row.name; name.title = row.name;
          label.append(first, size, name); return label;
        });
        $('backup-rows').replaceChildren(...rows); $('backup-empty').hidden = rows.length !== 0;
      });
      $('backup-all').checked = saves.rows.length > 0 && saves.rows.every(r => r.selected);
      $('backup-all').disabled = next.busy || !saves.rows.length;
      document.querySelectorAll('[data-backup]').forEach(c => c.disabled = next.busy);
      for (const [command, enabled] of [['backup', saves.canBackup], ['restore', saves.canRestore]]) document.querySelector(`[data-panel-command="${command}"]`).disabled = !enabled;
    }
    if (active === 'patches') changed('patches', [next.patches, next.busy], () => {
      $('patch-rows').replaceChildren(...next.patches.map(patch => {
        const row = document.createElement('div'); row.className = 'setting-row';
        const text = document.createElement('div'), title = document.createElement('strong'), description = document.createElement('small'), status = document.createElement('span');
        title.textContent = patch.title; description.textContent = patch.description; status.textContent = patch.status; status.className = 'patch-status'; text.append(title, description, status);
        let control;
        if (patch.optional) {
          control = document.createElement('button'); control.className = 'red-switch'; control.setAttribute('role', 'switch'); control.setAttribute('aria-label', patch.title); control.dataset.patch = patch.id; control.append(document.createElement('span'), document.createElement('i')); setSwitch(control, patch.enabled); control.disabled = next.busy;
        } else { control = document.createElement('span'); control.className = 'setting-badge'; control.textContent = patch.rule; }
        row.append(text, control); return row;
      }));
    });
    if (active === 'logs') {
      const log = $('panel-log'), atEnd = log.scrollHeight - log.scrollTop - log.clientHeight < 30;
      if (log.textContent !== next.logs.text) { log.textContent = next.logs.text || '暂无运行记录'; if (atEnd) log.scrollTop = log.scrollHeight; }
      $('logs-details').checked = next.logs.details; $('logs-server-state').textContent = next.logs.server;
      $('logs-server-toggle').textContent = next.logs.up ? '停止服务' : '启动服务'; $('logs-server-toggle').disabled=!next.logs.canToggle;
    }
    if (active === 'cache') {
      $('cache-state').textContent = next.cache.status; $('cache-client').textContent = next.client || '尚未选择客户端';
      document.querySelector('[data-panel-command="cache"]').disabled = !next.cache.canBuild;
      $('cache-progress').hidden = next.cache.percent === null;
      $('cache-progress').querySelector('i').style.width = Math.max(0, Math.min(100, next.cache.percent || 0)) + '%';
      $('cache-progress').querySelector('p').textContent = next.cache.stage;
      $('cache-cancel').hidden = !next.cache.canCancel;
    }
    if (active === 'gm') {
      const gm = next.gm || {};
      $('gm-client-path').textContent = next.client || '尚未选择客户端，请选择包含 DNF.exe 的目录';
      $('gm-client-path').title = next.client || '';
      document.querySelectorAll('.gm-client-card button').forEach(b => b.disabled = !!next.busy);
      $('gm-ready-badge').textContent = gm.ready ? '资源已就绪' : gm.loading ? '后台加载中' : '等待客户端解析';
      $('gm-scan-status').textContent = gm.status || '选择客户端后自动解析 PVF、IM2 并查询 MySQL 角色名单';
      const directoryReady = gm.databaseStatus === 'ready';
      gmDatabaseId = directoryReady ? gm.databaseId || '' : '';
      const characters = directoryReady && Array.isArray(gm.characters) ? gm.characters : [];
      const directoryLabel = directoryReady
        ? (characters.length ? '角色名单 ' + characters.length + ' 个' : '暂无本地角色')
        : ({
            notConfigured: '未配置 MySQL 角色库',
            notActivated: 'MySQL 角色库尚未激活',
            identityMismatch: 'MySQL 逻辑库身份不匹配',
            localEntryDisabled: '未启用本地角色模块',
            unavailable: 'MySQL 角色库不可用'
          })[gm.databaseStatus] || '角色名单待加载';
      const detail = $('gm-scan-detail');
      detail.textContent = gm.ready
        ? '装备 ' + (gm.equipmentCount || 0) + ' · 道具 ' + (gm.stackableCount || 0) + ' · IM2/NPK ' + (gm.imagePackCount || 0) + ' · ' + directoryLabel
        : '后台加载资源索引和角色名单，可以同时启动游戏';
      detail.title = gm.ready && gm.databaseId ? (directoryReady ? '逻辑库 ' : '已配置逻辑库 ') + gm.databaseId : '';
      const characterSelect = $('gm-character'), currentCharacter = characterSelect.value;
      characterSelect.disabled = characters.length === 0;
      if (characters.length) {
        characterSelect.replaceChildren(...characters.map(character => {
          const option = document.createElement('option'); option.value = String(character.id);
          option.textContent = (character.name || '未命名角色') + ' · ID ' + character.id; return option;
        }));
        if ([...characterSelect.options].some(option => option.value === currentCharacter)) characterSelect.value = currentCharacter;
      }
      else characterSelect.replaceChildren(Object.assign(document.createElement('option'), {value:'', textContent:directoryLabel}));
      $('gm-scan-dot').classList.toggle('ready', !!gm.ready);
      document.querySelectorAll('[data-panel-command="gm-mail"],[data-panel-command="gm-wallet"]').forEach(b => b.disabled = next.busy || !gm.ready || !gmDatabaseId || characters.length === 0);
    }
    document.querySelectorAll('[data-panel-command="export-logs"],[data-panel-command="patch-defaults"],[data-panel-command="refresh-saves"]').forEach(b => b.disabled = next.busy);
  }
  function gmResults(next) {
    if (active !== 'gm' || !dialog) return;
    const target = $('gm-results');
    $('gm-result-count').textContent = `匹配 ${next.count || 0} 项${next.count > 200 ? '，显示前 200 项，请增加关键词' : ''}`;
    $('gm-template').value = '';
    $('gm-selected-name').textContent = '未选择物品';
    if (!next.items?.length) {
      target.replaceChildren(Object.assign(document.createElement('p'), {className:'gm-results-empty', textContent:'没有找到匹配的 PVF 资源。'}));
      return;
    }
    const fragment = document.createDocumentFragment();
    for (const item of next.items) {
      const row = document.createElement('button'); row.type = 'button'; row.className = 'gm-result-row'; row.dataset.gmTemplate = String(item.id); row.dataset.gmName = item.name || '未命名物品';
      const title = document.createElement('strong'); title.textContent = `${item.name || '未命名物品'} · ${item.id} · ${item.group || 'PVF 资源'}`;
      const path = document.createElement('small'); path.textContent = item.path || '未读取资源路径';
      const arrow = document.createElement('b'); arrow.textContent = '›'; row.append(title, path, arrow); fragment.append(row);
    }
    target.replaceChildren(fragment);
  }
  layer.addEventListener('click', e => {
    if (e.target === layer || e.target.closest('[data-panel-close]')) { close(); return; }
    const b = e.target.closest('button'); if (!b || b.disabled) return;
    if (b.dataset.systemTab || b.dataset.assistTab) { open(b.dataset.systemTab || b.dataset.assistTab); return; }
    if (b.dataset.wallpaper) send('panel-command', {command:'wallpaper-mode', value:b.dataset.wallpaper});
    else if (b.dataset.setting) send('setting', {key: b.dataset.setting, enabled: b.getAttribute('aria-checked') !== 'true'});
    else if (b.dataset.patch) send('panel-command', {command: 'patch-toggle', id: b.dataset.patch, enabled: b.getAttribute('aria-checked') !== 'true'});
    else if (b.dataset.panelCommand === 'restore-account') {
      const fields = restoreFields();
      if (!restoreState?.preview?.replacedAccountId) fields.password = $('restore-account-password').value;
      restoreBusy = true; refreshRestoreControls();
      send('panel-command', {command:'restore-account', ...fields});
    } else if (b.dataset.panelCommand === 'gm-mail') send('panel-command', {command:'gm-mail', databaseId:gmDatabaseId, character:$('gm-character').value, template:$('gm-template').value, count:$('gm-count').value, reason:$('gm-reason').value});
    else if (b.dataset.panelCommand === 'gm-wallet') send('panel-command', {command:'gm-wallet', databaseId:gmDatabaseId, character:$('gm-character').value, cera:$('gm-cera').value, gold:$('gm-gold').value, reason:$('gm-reason').value});
    else if (b.dataset.panelCommand === 'gm-search') send('panel-command', {command:'gm-search', query:$('gm-search').value, category:$('gm-category').value});
    else if (b.dataset.gmTemplate) { $('gm-template').value = b.dataset.gmTemplate; $('gm-selected-name').textContent = b.dataset.gmName; document.querySelectorAll('.gm-result-row').forEach(row => row.classList.toggle('selected', row === b)); }
    else if (b.dataset.panelCommand) send('panel-command', {command: b.dataset.panelCommand});
  });
  layer.addEventListener('keydown', e => {
    if (e.key === 'Enter' && e.target.id === 'gm-search') {
      e.preventDefault(); send('panel-command', {command:'gm-search', query:e.target.value, category:$('gm-category').value});
    }
  });
  layer.addEventListener('change', e => {
    const input = e.target;
    if (input.dataset.backup) send('panel-command', {command:'select-backup', id:input.dataset.backup});
    else if (input.id === 'backup-all') send('panel-command', {command:'select-all'});
    else if (input.id === 'logs-details') send('panel-command', {command:'log-details', enabled:input.checked});
    else if (input.id === 'restore-account-select') {
      if (!restoreTargetEdited) $('restore-account-name').value = restoreState.accounts.find(a => String(a.id) === input.value)?.name || '';
      $('restore-account-password').value = ''; previewRestore(true);
    }
  });
  layer.addEventListener('input', e => {
    if (e.target.id === 'restore-account-name') { restoreTargetEdited = true; previewRestore(); }
    else if (e.target.id === 'restore-account-password') refreshRestoreControls();
  });
  document.addEventListener('keydown', e => {
    if (!dialog) return;
    if (e.key === 'Escape') { e.preventDefault(); close(); }
    if (e.key !== 'Tab') return;
    const focusRoot = $('save-account-restore').hidden ? dialog : $('save-account-restore');
    const focusable = [...focusRoot.querySelectorAll('button,input,select,summary,[tabindex="0"]')].filter(n => !n.disabled && n.getClientRects().length);
    const first = focusable[0], last = focusable[focusable.length-1];
    if (e.shiftKey && (document.activeElement === first || !focusRoot.contains(document.activeElement))) { e.preventDefault(); last?.focus(); }
    else if (!e.shiftKey && (document.activeElement === last || !focusRoot.contains(document.activeElement))) { e.preventDefault(); first?.focus(); }
  });
  return Object.freeze({open, close, receive, gmResults, assistReply: assist.reply, get active() { return active; }});
};
