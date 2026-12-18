'use strict';
window.createOriginView = () => {
  const $ = id => document.getElementById(id), signatures = new Map();
  function draw(id, commits, empty) {
    const signature = JSON.stringify([commits, empty]);
    if (signatures.get(id) === signature) return;
    signatures.set(id, signature);
    const rows = commits.map(commit => {
      const row = document.createElement('details'); row.className = 'origin-commit';
      const title = document.createElement('summary');
      title.textContent = (commit.short || commit.hash?.slice(0, 8) || '') + '  ' + (commit.subject || '(无标题)');
      const detail = document.createElement('pre');
      detail.textContent = commit.hash + '\n' + commit.author + ' · ' + commit.date + '\n\n' + (commit.message || commit.subject || '');
      row.append(title, detail); return row;
    });
    if (!rows.length) {
      const p = document.createElement('p'); p.className = 'origin-caption'; p.textContent = empty; rows.push(p);
    }
    $(id).replaceChildren(...rows);
  }
  function receive(next) {
    const report = next.origin || {}, incoming = report.incoming || [], outgoing = report.outgoing || [];
    draw('origin-head', report.current ? [report.current] : [], '尚未读取 HEAD');
    $('origin-transition').hidden = !report.target;
    $('origin-transition').textContent = report.codeUpdated
      ? 'HEAD ' + (report.before || '').slice(0, 8) + ' → ' + (report.target || '').slice(0, 8)
      : '目标 origin/' + (report.branch || '').replace(/^refs\/heads\//, '') + ' · ' + (report.target || '').slice(0, 8);
    $('origin-stage').textContent = (report.stage || '读取当前 HEAD') + (next.originBusy ? ' · ' + (next.originElapsedSeconds || 0) + ' 秒' : '');
    $('origin-detail').textContent = report.detail || '';
    $('origin-progress').hidden = !next.originBusy;
    $('origin-cancel').hidden = !next.originChecking;
    // No fabricated overall percentage: Git's own progress is shown as detail.
    $('origin-progress').removeAttribute('value');
    $('origin-error').textContent = report.errorSummary || '';
    $('origin-error').hidden = !report.errorSummary;
    $('origin-incoming-title').textContent = (report.codeUpdated ? '本次更新' : '待更新') + ' · ' + incoming.length + ' 个提交';
    draw('origin-incoming-list', incoming, report.checked || report.codeUpdated ? '没有新增提交。' : '检查更新后显示完整提交列表。');
    $('origin-outgoing').hidden = !outgoing.length;
    $('origin-outgoing-title').textContent = '本地独有 · ' + outgoing.length + ' 个提交（' + (report.codeUpdated ? '已备份' : '同步前备份') + '）';
    draw('origin-outgoing-list', outgoing, '');
    document.querySelector('[data-panel-command="origin-check"]').disabled = !!next.busy;
    document.querySelector('[data-panel-command="origin-sync"]').disabled = !!next.busy || !report.canSync;
  }
  return Object.freeze({receive});
};
