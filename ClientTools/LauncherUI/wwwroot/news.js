'use strict';
window.createLauncherNews = ({send}) => {
  const $ = id => document.getElementById(id), dialog = $('news-dialog'), frame = $('news-article');
  let previousFocus = null, entries = [], current = '', size = 18, kind = 'release';
  function show(nextKind, id) {
    const guide = nextKind === 'guide';
    kind = nextKind;
    const title = guide ? '游戏指南' : '更新公告';
    dialog.setAttribute('aria-label', title); $('news-heading').textContent = title;
    $('news-directory-heading').textContent = guide ? '指南目录' : '公告目录';
    $('news-versions').setAttribute('aria-label', guide ? '指南目录' : '公告目录');
    $('news-close').setAttribute('aria-label', guide ? '关闭指南' : '关闭公告');
    frame.title = title + '正文';
    $('news-previous').textContent = guide ? '← 上一篇指南' : '← 上一篇公告';
    $('news-next').textContent = guide ? '下一篇指南 →' : '下一篇公告 →';
    document.dispatchEvent(new Event('launcher-news-open'));
    if (!dialog.open) { previousFocus = document.activeElement; dialog.showModal(); }
    send(guide ? 'guide' : 'news', guide ? {id} : {version:id});
  }
  function open(version = '') { show('release', version); }
  function openGuide(id = 'getting-started') { show('guide', id); }
  function close() { if (!dialog.open) return; dialog.close(); if(previousFocus?.isConnected) previousFocus.focus(); }
  function font() {
    frame.contentDocument?.documentElement.style.setProperty('--reading-size', size+'px');
    document.querySelectorAll('[data-reading-size]').forEach(b=>b.setAttribute('aria-pressed', String(Number(b.dataset.readingSize)===size)));
  }
  frame.addEventListener('load', font);
  $('news-close').onclick=close;
  dialog.addEventListener('cancel',e=>{e.preventDefault();close();});
  document.querySelectorAll('[data-reading-size]').forEach(b=>b.onclick=()=>{size=Number(b.dataset.readingSize);font();});
  $('news-previous').onclick=()=>{const i=entries.findIndex(e=>e.version===current);if(i>0)show(kind,entries[i-1].version);};
  $('news-next').onclick=()=>{const i=entries.findIndex(e=>e.version===current);if(i>=0&&i+1<entries.length)show(kind,entries[i+1].version);};
  function receive(message) {
    if ((message.kind || 'release') !== kind) return;
    entries=message.entries || [];current=message.version;
    $('news-versions').replaceChildren(...entries.map(entry=>{
      const button=document.createElement('button'),version=document.createElement('strong'),date=document.createElement('time');
      button.classList.toggle('selected',entry.version===current);button.setAttribute('aria-current',String(entry.version===current));
      version.textContent=entry.label || '版本 '+entry.version;date.textContent=entry.date;button.title=entry.title;button.append(version,date);button.onclick=()=>show(kind,entry.version);return button;
    }));
    frame.hidden=!message.html; $('news-empty').hidden=!!message.html;$('news-empty').textContent=message.error || '';
    frame.srcdoc=message.html || '';const index=entries.findIndex(e=>e.version===current);
    $('news-previous').disabled=index<=0;$('news-next').disabled=index<0||index>=entries.length-1;
  }
  return {open,openGuide,close,receive};
};
