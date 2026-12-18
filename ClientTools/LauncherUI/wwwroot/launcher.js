'use strict';
(() => {
  const $ = id => document.getElementById(id);
  const stage = $('stage');
  const railToggle = $('rail-toggle');
  const VERSION_THEMES = Object.freeze({
    'hope-light': Object.freeze({
      accent: '#e1b96e', accentBright: '#f7dfad', accentAlt: '#a8bff0',
      deep: '#080f22', deepSoft: '#142044', panel: 'rgba(10, 17, 38, .78)',
      railStart: 'rgba(5, 9, 24, .95)', railEnd: 'rgba(13, 23, 53, .82)',
      image: 'url("assets/s9a1-hope-light-bg.png")',
      overlay: 'linear-gradient(90deg, rgba(8, 7, 18, .8) 0%, rgba(9, 10, 22, .2) 34%, rgba(8, 7, 18, .03) 74%), linear-gradient(0deg, rgba(8, 8, 17, .84), transparent 34%, rgba(11, 10, 24, .1))',
      brandStart: '#75bfff', brandMid: '#9e9ce6', brandEnd: '#d39bc4'
    })
  });
  function applyVersionTheme(key = 'hope-light') {
    const theme = VERSION_THEMES[key] || VERSION_THEMES['hope-light'];
    stage.dataset.theme = VERSION_THEMES[key] ? key : 'hope-light';
    for (const [name, value] of Object.entries(theme)) stage.style.setProperty('--theme-' + name, value);
  }
  applyVersionTheme(stage.dataset.theme);
  const host = window.chrome?.webview;
  let state = { preview: !host, account: '', busy: false, accountReady: false, hasSavedPassword: false };
  let loginKind = 'password', newsKind = 'all', slide = 0, toastTimer;
  let autofilledAccount = '', loginEdited = false;
  const savedRailState = localStorage.getItem('s9a1-rail-collapsed') === '1';
  if (savedRailState) stage.classList.add('rail-collapsed');
  function updateRailToggle() {
    const collapsed = stage.classList.contains('rail-collapsed');
    railToggle?.setAttribute('aria-expanded', String(!collapsed));
    railToggle?.setAttribute('aria-label', collapsed ? '展开版本导航' : '收起版本导航');
    railToggle && (railToggle.title = collapsed ? '展开版本导航' : '收起版本导航');
  }
  const panels = window.createLauncherPanels({send, toast, getState: () => state});
  const mods = window.createLauncherMods({send});
  const desktop = window.createLauncherDesktop({send, toast});
  const news = window.createLauncherNews({send});
  document.addEventListener("launcher-news-open",()=>{panels.close();desktop.closeMenu();});
  document.addEventListener("launcher-panel-open",()=>news.close());
  const slides = [
    ['本地冒险<br>现在开始', 'S7 单机环境已准备就绪', '47% 42%'],
    ['资源按需准备<br>启动更轻量', 'PVF 索引自动复用，减少重复等待', '83% 30%'],
    ['存档留在本机<br>更新由你掌控', '同步服务端最新代码，查看每次版本变化', '15% 35%']
  ];
  const defaults = [
    { kind: 'release', tag: '更新', title: 'S7 本地服务端更新', date: '本地', tool: 'releases', version: 'local' },
    { kind: 'guide', tag: '指南', title: '选择客户端目录并检查文件', date: '本地', guide: 'getting-started' },
    { kind: 'guide', tag: '指南', title: '存档备份与恢复', date: '本地', guide: 'saves' }
  ];
  const pinnedNotices = [
    { kind: 'release', tag: '置顶', title: '免责声明', date: '置顶', tool: 'releases', version: 'disclaimer' },
    { kind: 'release', tag: '置顶', title: '本软件完全免费，谨防被骗', date: '置顶', tool: 'releases', version: 'free-notice' }
  ];
  function fit() {
    const s = Math.min(innerWidth / 1600, innerHeight / 910);
    if (s <= 0) return;
    // 控件等比缩放，画布随窗口扩展；固定画布居中会在自由拖拽时留下黑边。
    stage.style.width = `${innerWidth / s}px`;
    stage.style.height = `${innerHeight / s}px`;
    stage.style.transform = `scale(${s})`;
    document.documentElement.style.setProperty("--reader-scale",s);
    stage.style.left = '0';
    stage.style.top = '0';
  }
  function resizeEdge(e) {
    if (state.maximized || e.pointerType !== 'mouse') return 0;
    const left = e.clientX < 6, right = e.clientX >= innerWidth - 6;
    const top = e.clientY < 6, bottom = e.clientY >= innerHeight - 6;
    return top ? (left ? 13 : right ? 14 : 12) : bottom ? (left ? 16 : right ? 17 : 15) : left ? 10 : right ? 11 : 0;
  }
  function resizeCursor(edge) {
    const root = document.documentElement;
    if (!edge) { delete root.dataset.resizeEdge; return; }
    root.dataset.resizeEdge = String(edge);
    root.style.setProperty('--resize-cursor', ({10:'ew-resize',11:'ew-resize',12:'ns-resize',13:'nwse-resize',14:'nesw-resize',15:'ns-resize',16:'nesw-resize',17:'nwse-resize'})[edge]);
  }
  function toast(message) {
    $('toast').textContent = message; $('toast').hidden = false;
    clearTimeout(toastTimer); toastTimer = setTimeout(() => $('toast').hidden = true, 4200);
  }
  function page(value) {
    value = 'home';
    if (stage.dataset.page !== value) { panels.close(); news.close(); desktop.closeMenu(); $('login-error').textContent = ''; }
    stage.dataset.page = value;
  }
  function send(action, extra = {}) {
    if (host) host.postMessage({ action, ...extra });
    else if (action === 'login') { state.accountReady = true; state.account = $('account').value || '123456'; render(); }
    else if (action === 'render-mode') { state.renderMode = extra.value; render(); }
    else if (action === 'logout') { state.accountReady = false; render(); }
    else toast('样式预览：此操作在桌面登录器中使用现有 115CN 功能。');
  }
  function renderNews() {
    const entries = state.releases?.length ? [
      ...state.releases.slice(0, 2).map(x => ({ kind: 'release', tag: '更新', title: x.title, date: x.date, tool: 'releases', version:x.version })), defaults[1]
    ] : defaults;
    $('news-list').replaceChildren();
    const filtered = newsKind === 'guide' ? defaults.filter(x => x.kind === 'guide') : entries.filter(x => newsKind === 'all' || x.kind === newsKind);
    // Pin before trimming the visible rows, independently of release dates and new versions.
    if (newsKind !== 'guide') filtered.unshift(...pinnedNotices);
    filtered.slice(0, 3).forEach(item => {
      const button = document.createElement('button'); button.className = 'news-row';
      const tag = document.createElement('em'), text = document.createElement('span'), date = document.createElement('time');
      tag.textContent = `[${item.tag}]`; text.textContent = item.title; date.textContent = item.date;
      button.append(tag, text, date); button.title = item.title;
      if (item.guide) button.dataset.guide = item.guide;
      else if (item.tool) button.dataset.tool = item.tool;
      if (item.version) button.dataset.version=item.version;
      $('news-list').append(button);
    });
  }
  function showSlide(index) {
    slide = (index + slides.length) % slides.length;
    $('banner-title').innerHTML = slides[slide][0];
    $('banner-subtitle').textContent = slides[slide][1];
    document.querySelector('.banner-art').style.backgroundPosition = slides[slide][2];
    document.querySelectorAll('[data-slide]').forEach(b => { b.classList.toggle('selected', Number(b.dataset.slide) === slide); b.setAttribute('aria-pressed', String(Number(b.dataset.slide) === slide)); });
  }
  function render() {
    $('profile-account').textContent = 'S7 · 黎明之光';
    const clientMenuPath = $('client-menu-path');
    if (clientMenuPath) clientMenuPath.textContent = state.client || '未选择目录';
    $('saved-account').textContent = state.hasSavedPassword ? state.savedAccount : '暂无保存的账号';
    $('saved-hint').textContent = state.hasSavedPassword ? '使用此设备上保存的登录凭据' : '登录时勾选记住密码，下次即可快捷登录';
    $('server-status-text').textContent = state.serverChanging ? '服务端操作中…' : state.serverUp ? '本地服务端已就绪' : '本地服务端未启动';
    $('server-status-dot').classList.toggle('ready', !!state.serverUp);
    $('server-start').disabled = !!state.busy || !!state.serverUp || !state.canControlServer;
    $('server-stop').disabled = !!state.busy || !state.serverUp || !state.canControlServer;
    $('operation-status').textContent = state.stage || '准备好开始新的冒险';
    $('operation-status').title = state.stage || '';
    window.renderStartupProgress(state.runProgress);
    $('operation-status').hidden = !state.busy || !!state.runProgress;
    $('maximize-toggle').setAttribute('aria-pressed', String(!!state.maximized));
    $('maximize-toggle').setAttribute('aria-label', state.maximized ? '还原窗口' : '最大化');
    $('maximize-toggle').title = state.maximized ? '还原窗口' : '最大化';
    if (state.maximized) resizeCursor(0);
    desktop.receive(state);
    mods.receive(state.mods);
    $('launch-text').textContent = state.busy ? (state.updateRunning ? (state.updatePercent == null ? '正在准备更新' : '正在更新 ' + state.updatePercent + '%') : state.cachePreparing ? '准备缓存 ' + (state.cachePercent || 0) + '%' : '操作进行中') : state.game ? '游戏运行中' : state.serverUpdateAvailable ? '更新游戏' : state.updateAvailable ? '更新登录器' : '启动游戏';
    document.querySelectorAll('[data-author-version]').forEach(node => node.textContent = state.creditVersion ? ' · ' + state.creditVersion : '');
    document.querySelectorAll('[data-live-version]').forEach(node => node.textContent = state.creditVersion || 'v0.4.2');
    $('launch').disabled = !!state.busy || !!state.game;
    $('login-submit').disabled = !!state.busy;
    $('login-submit').textContent = state.busy ? '正在登录…' : '登 录';
    $('operation-progress').hidden = !state.busy || !!state.runProgress;
    for (const id of ['account', 'password', 'remember']) $(id).disabled = !!state.busy;
    document.querySelectorAll('[data-action=gm-open]').forEach(b => b.disabled = !!state.busy);
    document.querySelectorAll('[data-action=browse],[data-action=check]').forEach(b => b.disabled = !!state.busy || !!state.game);
    state.accountReady = true;
    page('home');
    renderNews();
  }
  function receive(message) {
    if (message.type === 'robot-diagnostics') { mods.diagnostics(JSON.parse(message.message)); return; }
    if (message.type === 'saved-login') {
      if (!state.accountReady && !loginEdited && state.remember && state.hasSavedPassword
          && $('account').value.trim() === message.account && !$('password').value) {
        $('password').type = 'password';
        $('password').value = message.password;
        $('show-password').setAttribute('aria-label', '显示密码');
        autofilledAccount = message.account;
      }
      return;
    }
    if (message.type === 'announcement') { news.receive(message); return; }
    if (message.type === 'account-saved' || message.type === 'assist-error') { panels.assistReply(message); return; }
    if (message.type === 'account-restored') { panels.open('accounts'); toast(message.message); return; }
    if (message.type === 'panel-state') { panels.receive(message); return; }
    if (message.type === 'gm-results') { panels.gmResults(message); return; }
    if (message.type === 'state') { const initial = !state.initialized; state = { ...state, ...message, initialized: true }; if (initial) { $('account').value = state.account || ''; $('remember').checked = !!state.remember; } render(); }
    else if (message.type === 'error') { $('login-error').textContent = message.message; toast(message.message); }
    else if (message.type === 'toast') toast(message.message);
    else if (message.type === 'account-ready') { $('password').value = ''; autofilledAccount = ''; state.accountReady = true; page('home'); }
  }
  host?.addEventListener('message', e => receive(e.data));
  document.addEventListener('click', e => {
    const button = e.target.closest('button'); if (!button || button.disabled) return;
    if (button.dataset.railAction === 'home') {
      document.querySelectorAll('[data-rail-action]').forEach(item => item.classList.toggle('selected', item === button));
      applyVersionTheme(button.dataset.theme);
      page('home');
      return;
    }
    if (button.dataset.guide) { news.openGuide(button.dataset.guide); return; }
    if (button.dataset.tool) {
      const tool = button.dataset.tool;
      if (tool === 'settings') panels.open('general');
      else if (tool === 'mods') panels.open('mods');
      else if (tool === 'gm') panels.open('gm');
      else if (tool === 'assist' || ['accounts','rapid','dps','saves','patches','logs','cache'].includes(tool)) panels.open(tool === 'assist' ? 'accounts' : tool);
      else if (tool === 'releases') news.open(button.dataset.version || '');
      return;
    }
    if (button.dataset.news) { newsKind = button.dataset.news; document.querySelectorAll('[data-news]').forEach(b => { b.classList.toggle('selected', b === button); b.setAttribute('aria-selected', String(b === button)); }); renderNews(); return; }
    if (button.dataset.slide) { showSlide(Number(button.dataset.slide)); return; }
    if (button.dataset.login) { loginKind = button.dataset.login; $('password-fields').hidden = loginKind === 'saved'; $('saved-fields').hidden = loginKind !== 'saved'; $('login-error').textContent = ''; document.querySelectorAll('[data-login]').forEach(b => { b.classList.toggle('selected', b === button); b.setAttribute('aria-selected', String(b === button)); }); return; }
    const action = button.dataset.action;
    if (action === 'help') { news.openGuide(); return; }
    if (action === 'sync-open') { desktop.closeMenu(); panels.close(); send('sync-open'); return; }
    if (action === 'server-start' || action === 'server-stop') { send(action); return; }
    if (action === 'gm-open') { desktop.closeMenu(); panels.open('gm'); return; }
    if (action === 'previous' || action === 'next') { showSlide(slide + (action === 'next' ? 1 : -1)); return; }
    if (action === 'logout') { state.accountReady = true; page('home'); }
    if (action) send(action);
  });
  $('login-form').addEventListener('submit', e => {
    e.preventDefault(); if (state.busy) return;
    if (state.preview) { send('login'); if (!host) page('home'); return; }
    let error = '';
    if (loginKind === 'saved') { if (!state.hasSavedPassword) error = '还没有保存的密码，请使用账号登录。'; }
    else if (!/^[1-9][0-9]{2,9}$/.test($('account').value.trim()) || Number($('account').value) > 4294967295) error = '账号需为 3–10 位数字，不能以 0 开头。';
    else if ($('password').value.length < 4) error = '请输入 4–64 位密码。';
    $('login-error').textContent = error; if (error) return;
    send('login', { account: $('account').value.trim(), password: $('password').value, remember: $('remember').checked, useSaved: loginKind === 'saved' });
  });
  $('show-password').addEventListener('click', () => { const visible = $('password').type === 'password'; $('password').type = visible ? 'text' : 'password'; $('show-password').setAttribute('aria-label', visible ? '隐藏密码' : '显示密码'); });
  $('account').addEventListener('input', () => {
    loginEdited = true;
    if (autofilledAccount && $('account').value.trim() !== autofilledAccount) {
      $('password').value = '';
      autofilledAccount = '';
    }
  });
  $('password').addEventListener('input', () => { loginEdited = true; autofilledAccount = ''; });
  railToggle?.addEventListener('click', () => {
    const collapsed = stage.classList.toggle('rail-collapsed');
    localStorage.setItem('s9a1-rail-collapsed', collapsed ? '1' : '0');
    updateRailToggle();
  });
  updateRailToggle();
  $('news-toggle').addEventListener('click', () => {
    const hidden = !$('news-panel').hidden;
    $('news-panel').hidden = hidden;
    $('news-toggle').setAttribute('aria-expanded', String(!hidden));
    const label = hidden ? '显示' : '隐藏';
    $('news-toggle').setAttribute('aria-label', `${label}公告`);
    $('news-toggle').title = `${label}公告`;
  });
  $('drag-region').addEventListener('pointerdown', e => { if (e.button === 0) send('drag'); });
  // WebView 子窗口会先收到边缘鼠标事件；捕获阶段接管，公告模态窗打开时也能缩放。
  document.addEventListener('pointermove', e => resizeCursor(resizeEdge(e)), true);
  document.addEventListener('pointerleave', () => resizeCursor(0));
  document.addEventListener('pointerdown', e => {
    const edge = resizeEdge(e);
    if (e.button !== 0 || !edge) return;
    e.preventDefault(); e.stopPropagation(); send('resize', {edge});
  }, true);
  addEventListener('resize', fit); fit(); renderNews(); showSlide(0); render();
  window.launcherPreview = Object.freeze({ receive, fit, panels, desktop, news, mods });
  Promise.all([document.fonts.ready, ...[...document.images].map(i => i.decode().catch(() => {}))]).then(() => { document.documentElement.dataset.ready = 'true'; send('ready'); });
})();
