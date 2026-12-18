'use strict';
window.createLauncherDesktop = ({send, toast}) => {
  const $ = id => document.getElementById(id);
  const menu = $('launch-menu'), toggle = $('launch-menu-toggle'), options = $('render-options');
  const video = $('background-video'), sound = $('sound-toggle'), playback = $('video-toggle'), slider = $('volume-slider');
  const volumeControl = sound.closest('.volume-control');
  let volumePointer = null;
  let available = false, started = false, failed = false, suspended = false, busy = false;
  let userPaused = matchMedia('(prefers-reduced-motion: reduce)').matches;
  let volume = 50, muted = true, lastVolume = 50, sourceUrl = '', builtin = false;
  function closeMenu(focus = false) {
    menu.hidden = true; options.hidden = true;
    toggle.setAttribute('aria-expanded', 'false'); $('render-options-toggle').setAttribute('aria-expanded', 'false');
    if (focus) toggle.focus();
  }
  function openOptions(focus = false) {
    if (busy) return;
    options.hidden = false; $('render-options-toggle').setAttribute('aria-expanded', 'true');
    if (focus) options.querySelector('[aria-checked=true]').focus();
  }
  toggle.addEventListener('click', () => {
    const open = menu.hidden; closeMenu();
    if (open) {
      menu.hidden = false; toggle.setAttribute('aria-expanded', 'true');
    }
  });
  $('render-options-toggle').addEventListener('click', () => openOptions(true));
  $('render-options-toggle').addEventListener('pointerenter', () => openOptions());
  menu.addEventListener('click', e => {
    const option = e.target.closest('[data-render-mode]');
    if (!option || busy) return;
    send('render-mode', {value:option.dataset.renderMode});
    closeMenu(true);
  });
  document.addEventListener('pointerdown', e => {
    document.documentElement.dataset.input = 'pointer';
    if (!menu.contains(e.target) && !toggle.contains(e.target)) closeMenu();
  });
  document.addEventListener('launcher-panel-open', () => closeMenu());
  document.addEventListener('keydown', e => {
    if (e.key === 'Tab') document.documentElement.dataset.input = 'keyboard';
    if (menu.hidden) {
      if (document.activeElement === toggle && e.key === 'ArrowDown' && !busy) {
        e.preventDefault(); toggle.click(); $('render-options-toggle').focus();
      }
      return;
    }
    if (e.key === 'Escape') { e.preventDefault(); closeMenu(true); return; }
    if (e.key === 'ArrowLeft' && options.contains(document.activeElement)) {
      e.preventDefault(); options.hidden = true; $('render-options-toggle').setAttribute('aria-expanded','false'); $('render-options-toggle').focus();
    } else if (e.key === 'ArrowRight' && document.activeElement === $('render-options-toggle')) {
      e.preventDefault(); openOptions(true);
    } else if (['ArrowDown','ArrowUp'].includes(e.key) && options.contains(document.activeElement)) {
      e.preventDefault();
      const items = [...options.querySelectorAll('button')], next = (items.indexOf(document.activeElement) + (e.key === 'ArrowDown' ? 1 : -1) + items.length) % items.length;
      items[next].focus();
    }
  });
  document.addEventListener('focusin', e => {
    if (!menu.hidden && !menu.contains(e.target) && e.target !== toggle) closeMenu();
  });
  function drawMedia() {
    const active = available && !failed, level = muted ? 0 : volume;
    if (!active) endVolumeDrag();
    sound.disabled = playback.disabled = slider.disabled = !active;
    sound.setAttribute('aria-pressed', String(muted || volume === 0));
    sound.title = sound.ariaLabel = active ? (muted || volume === 0 ? '开启声音' : '静音') : '当前使用静态背景';
    slider.value = level; slider.style.setProperty('--volume', level + '%');
    $('volume-value').value = level + '%';
    playback.setAttribute('aria-pressed', String(userPaused));
    playback.title = playback.ariaLabel = active ? (userPaused ? '播放背景视频' : '暂停背景视频') : '当前使用静态背景';
  }
  function syncPlayback() {
    if (!started || failed) return;
    if (userPaused || suspended || document.hidden) video.pause();
    else if (video.paused) {
      const requestedSource = sourceUrl;
      video.play().catch(error => {
      if (requestedSource !== sourceUrl || error.name === 'AbortError') return;
      // 系统解码/自动播放失败时保留封面和可重试的播放按钮。
      if (!userPaused && !suspended && !document.hidden && !failed) { userPaused = true; drawMedia(); }
      });
    }
  }
  sound.addEventListener('click', () => {
    muted = !(muted || volume === 0);
    if (!muted && volume === 0) volume = lastVolume || 50;
    video.volume = volume / 100; video.muted = muted; drawMedia(); syncPlayback();
  });
  slider.addEventListener('input', () => {
    volume = Number(slider.value); muted = volume === 0;
    if (volume > 0) lastVolume = volume;
    video.volume = volume / 100; video.muted = muted; drawMedia(); syncPlayback();
  });
  function setPointerVolume(e) {
    const rect = slider.getBoundingClientRect();
    if (rect.width <= 0) return;
    slider.value = Math.round(Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width)) * 100);
    slider.dispatchEvent(new Event('input', {bubbles: true}));
  }
  function endVolumeDrag() {
    const pointer = volumePointer;
    volumePointer = null;
    volumeControl.classList.remove('dragging');
    if (pointer !== null && slider.hasPointerCapture(pointer)) slider.releasePointerCapture(pointer);
  }
  slider.addEventListener('pointerdown', e => {
    if (e.button !== 0 || slider.disabled) return;
    // 扩大的命中区域与指针捕获保证偏离细轨道后仍能连续拖动，禁用浏览器的文本拖放。
    e.preventDefault();
    slider.focus({preventScroll: true});
    volumePointer = e.pointerId;
    slider.setPointerCapture(e.pointerId);
    volumeControl.classList.add('dragging');
    setPointerVolume(e);
  });
  slider.addEventListener('pointermove', e => { if (volumePointer === e.pointerId) setPointerVolume(e); });
  slider.addEventListener('pointerup', e => {
    if (volumePointer !== e.pointerId) return;
    setPointerVolume(e); endVolumeDrag();
    slider.dispatchEvent(new Event('change', {bubbles: true}));
  });
  slider.addEventListener('pointercancel', endVolumeDrag);
  slider.addEventListener('lostpointercapture', endVolumeDrag);
  volumeControl.addEventListener('dragstart', e => e.preventDefault());
  window.addEventListener('blur', endVolumeDrag);
  playback.addEventListener('click', () => { userPaused = !userPaused; drawMedia(); syncPlayback(); });
  video.addEventListener('loadeddata', () => { video.classList.add('ready'); $('stage').classList.toggle('has-builtin-video', builtin); syncPlayback(); });
  video.addEventListener('error', () => {
    if (!video.error || !sourceUrl) return;
    failed = true; video.classList.remove('ready'); $('stage').classList.remove('has-builtin-video'); drawMedia();
    toast('背景视频暂时无法播放，已使用静态背景。');
  });
  document.addEventListener('visibilitychange', syncPlayback);
  function receive(state) {
    busy = !!state.busy;
    toggle.disabled = $('render-options-toggle').disabled = busy;
    options.querySelectorAll('button').forEach(b => {
      b.disabled = busy; b.setAttribute('aria-checked', String(b.dataset.renderMode === (state.renderMode || 'd3d11')));
    });
    $('render-mode').textContent = state.renderMode === 'd3d9' ? 'DX9' : 'DX11';
    $('launch-menu-version').textContent = '版本 ' + (state.version || '本地版');
    if (busy) closeMenu();
    const nextSource = typeof state.videoSource === 'string' ? state.videoSource : '';
    available = nextSource.length > 0;
    suspended = !!state.mediaSuspended || !!state.game;
    if (sourceUrl !== nextSource) {
      sourceUrl = nextSource; started = available; failed = false; builtin = !!state.videoBuiltin;
      video.pause(); video.classList.remove('ready'); $('stage').classList.remove('has-builtin-video');
      video.removeAttribute('poster'); video.removeAttribute('src');
      video.muted = muted; video.volume = volume / 100;
      if (state.videoPoster) video.poster = state.videoPoster;
      if (sourceUrl) video.src = sourceUrl;
      video.load();
    }
    drawMedia(); syncPlayback();
  }
  drawMedia();
  return Object.freeze({receive, closeMenu});
};
