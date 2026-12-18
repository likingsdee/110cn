'use strict';
(() => {
  const $ = id => document.getElementById(id), host = window.chrome?.webview;
  const origin = window.createOriginView(), signatures = new Map();
  function send(action) { host?.postMessage({action}); }
  function files(id, rows, empty, local) {
    const signature = JSON.stringify([rows, empty]);
    if (signatures.get(id) === signature) return;
    signatures.set(id, signature);
    const labels = {A:'新增',M:'修改',D:'删除',T:'类型变化',U:'冲突','??':'未跟踪'};
    const elements = rows.map(file => {
      const row = document.createElement('div'); row.className = 'file-row';
      const status = document.createElement('span'); status.className = 'file-status';
      status.textContent = local ? (file.status === '??' ? '未跟踪' : '[' + file.status + ']') : labels[file.status] || file.status;
      const path = document.createElement('span'); path.className = 'file-path'; path.textContent = file.path;
      row.append(status, path); return row;
    });
    if (!elements.length) { const p = document.createElement('p'); p.className = 'muted'; p.textContent = empty; elements.push(p); }
    $(id).replaceChildren(...elements);
  }
  function receive(next) {
    if (next.type === 'toast' || next.type === 'error') { $('sync-message').textContent = next.message; $('sync-message').hidden = false; return; }
    if (next.type !== 'sync-state') return;
    origin.receive(next);
    const report = next.origin || {}, supported = !!next.sourceMode;
    $('sync-mode').textContent = supported ? '源码模式 · origin' : '发布包模式';
    $('sync-unavailable').hidden = supported;
    $('sync-root').textContent = next.root || '—';
    $('sync-client').textContent = next.client || '尚未选择，请在登录器中选择客户端目录';
    $('sync-branch').textContent = report.localBranch || '尚未读取';
    $('sync-tracking').textContent = report.branch ? 'origin/' + report.branch.replace(/^refs\/heads\//, '') : '尚未读取';
    $('sync-version').textContent = next.version || '—';
    $('sync-server').textContent = next.serverUp ? '服务端已就绪' : '服务端未就绪';
    $('sync-checked').textContent = report.startedUtc ? new Date(report.startedUtc).toLocaleString('zh-CN') : '尚未检查';
    const target = report.targetCommit;
    $('sync-target').textContent = target ? target.hash + '\n' + target.author + ' · ' + target.date + '\n\n' + target.message : '点击“检查更新”获取最新版本。';
    // Current metadata is visible without expanding a row; commit lists retain expansion state.
    const head = $('origin-head').children[0]; if (head?.tagName.toLowerCase() === 'details') head.open = true;
    const changed = report.files || [], local = report.localChanges || [];
    $('sync-files-title').textContent = (report.codeUpdated ? '本次同步文件' : '待同步文件') + ' · ' + changed.length;
    $('sync-local-title').textContent = (report.worktreeRef ? '同步前本地改动（已备份）' : '本地未提交改动快照') + ' · ' + local.length;
    files('sync-files', changed, report.checked || report.codeUpdated ? '两个版本没有文件差异。' : '检查更新后显示文件差异。', false);
    files('sync-local', local, report.localChangesRead ? '读取时没有未提交改动。' : '尚未读取本地改动。', true);
    $('sync-receipt').textContent = next.originReportPath || '尚未生成';
    $('sync-backup').textContent = report.backupRef || '尚未备份';
    $('sync-worktree').textContent = report.worktreeRef || (report.codeUpdated ? '没有需要备份的未提交文件' : '尚未备份');
    $('sync-error-details').hidden = !report.error; $('sync-error').textContent = report.error || '';
    $('sync-refresh').disabled = !supported || !!next.busy;
    $('sync-apply').disabled = !supported || !!next.busy || !report.canSync;
    $('sync-hint').textContent = next.originBusy ? '任务进行中；关闭此窗口后任务仍会继续，可从登录器重新打开查看。' : next.busy ? '登录器正在执行其他任务，完成后可检查或同步。' : '先检查并确认目标版本，再同步。访问 origin 可能需要为 Git 配置代理。';
  }
  $('sync-refresh').addEventListener('click', () => { $('sync-message').hidden = true; send('sync-check'); });
  $('sync-apply').addEventListener('click', () => { $('sync-message').hidden = true; send('sync-apply'); });
  $('origin-cancel').addEventListener('click', () => send('sync-cancel'));
  host?.addEventListener('message', e => receive(e.data));
  send('sync-ready');
})();
