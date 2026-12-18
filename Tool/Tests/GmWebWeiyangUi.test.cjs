'use strict';
const {test} = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const {webcrypto} = require('node:crypto');
const webRoot = path.resolve(__dirname,'../../Server/src/Serve100.Host/GmWeb');
const html = fs.readFileSync(path.join(webRoot,'index.html'),'utf8');
const source = fs.readFileSync(path.join(webRoot,'s9a1.js'),'utf8');
const metadata = () => ({ready:true,sourceIdentity:'test-source',templates:[{
  templateId:902,name:'指定玉荣',subType:1,rarity:2,slots:[
    {mountingId:1,label:'红色词条',options:[{typeId:21,key:'native red',label:'红色属性',minimum:1,maximum:50}]},
    {mountingId:2,label:'蓝色词条',options:[{typeId:22,key:'native blue',minimum:-10,maximum:10}]},
    {mountingId:3,label:'绿色词条',options:[{typeId:23,key:'native green',label:'绿色属性',minimum:1,maximum:70}]}
  ]
}]});
class Element {
  constructor(tag) {
    this.tagName = tag; this.children = []; this.value = ''; this.dataset = {};
    this.disabled = false; this.hidden = false; this.textContent = ''; this.classList = {toggle(){}};
  }
  append(...nodes) {this.children.push(...nodes);}
  replaceChildren(...nodes) {this.children = []; this.append(...nodes);}
  setAttribute(key,value) {this[key] = value;}
  querySelectorAll(selector) {
    const tags = selector.split(',').map(tag => tag.trim()), results = [];
    for (const child of this.children) {
      if (tags.includes(child.tagName)) results.push(child);
      if (child.querySelectorAll) results.push(...child.querySelectorAll(selector));
    }
    return results;
  }
  scrollIntoView() {}
  focus() {}
}
const flush = () => new Promise(resolve => setImmediate(resolve));
async function browser(catalog = metadata(), replyText) {
  const nodes = new Map([...html.matchAll(/<([a-z]+)\b[^>]*\bid="([^"]+)"[^>]*>/g)].map(match => [match[2],new Element(match[1])]));
  const categories = [...html.matchAll(/data-kind="([^"]*)"/g)].map(match => {const node = new Element('button'); node.dataset.kind = match[1]; return node;});
  let durable = '[]'; const calls = [], dialogs = [];
  const document = {getElementById:id => nodes.get(id),createElement:tag => new Element(tag),querySelectorAll:() => categories};
  const fetch = async (route,options) => {
    if (options.method === 'POST') {
      calls.push({route,body:JSON.parse(options.body),durable:JSON.parse(durable)});
      const text = replyText || '{"success":true,"readBack":true,"status":"Granted","queued":false,"messageId":42}';
      return {ok:true,text:async () => text,json:async () => JSON.parse(text)};
    }
    const result = route === '/api/s9a1/status' ? {serverRunning:true,ready:true,loaded:3,sourceIdentity:'test-source',creditSourceIdentity:'test-credit',pvf:'test',token:'synthetic'}
      : route === '/api/s9a1/characters' ? {status:'Ready',characters:[{characterId:1,account:'test-a',name:'甲',level:100,job:0},{characterId:2,account:'test-b',name:'乙',level:100,job:1}]}
      : route === '/api/s9a1/weiyang' ? catalog
      : {total:3,items:[{itemId:902,name:'指定玉荣',kind:'equipment',tag:'odd',rarity:2,level:100},{itemId:903,name:'未注册玉',kind:'odd',tag:'odd',rarity:2,level:100},{itemId:100,name:'普通材料',kind:'stackable',tag:'material',rarity:0,level:1}]};
    return {ok:result !== null,status:result === null ? 404 : 200,
      text:async () => JSON.stringify(result || {error:'metadata missing'}),json:async () => result || {error:'metadata missing'}};
  };
  vm.runInNewContext(source,{document,fetch,crypto:webcrypto,URLSearchParams,setTimeout:() => 1,clearTimeout(){},
    localStorage:{getItem:() => durable,setItem:(_key,value) => {durable = value;}},confirm:message => {dialogs.push(message); return true;}});
  await flush(); await flush();
  return {nodes,calls,dialogs,records:() => JSON.parse(durable),id:id => nodes.get(id),selectAll:() => nodes.get('select-visible').onclick(),setCatalog:value => {catalog = value;},flush};
}

test('custom mail HTTP numeric Int64 receipts show confirmed instead of requiring manual reconciliation', async () => {
  const env=await browser(metadata(),'{"success":true,"readBack":true,"status":"Granted","queued":false,"messageId":8895779135261777135}');
  env.selectAll();
  env.id('weiyang-template').value='902'; env.id('weiyang-template').onchange();
  const selects=env.id('weiyang-slots').querySelectorAll('select');
  const values=env.id('weiyang-slots').querySelectorAll('input');
  for(let i=0;i<selects.length;i++) {selects[i].value=String(21+i); selects[i].onchange(); values[i].value='1';}
  env.id('weiyang-count').value='4';
  env.id('weiyang-form').onsubmit({preventDefault(){}}); await env.flush(); await env.flush();
  assert.equal(env.calls.length,2);
  assert.ok(env.records().every(row => row.status==='confirmed'));
  assert.ok(env.records().every(row => row.result.messageId==='8895779135261777135'));
  assert.match(env.id('feedback').textContent,/已确认 2/);
  assert.match(env.id('feedback').textContent,/待核对 0/);
});

test('missing or unready customization index disables jade controls while ordinary mail remains usable', async () => {
  for (const catalog of [null,{}, {ready:true,templates:{}}, {ready:false,templates:metadata().templates},{ready:true,templates:[]},{...metadata(),sourceIdentity:'other-source'}]) {
    const env = await browser(catalog); env.selectAll();
    assert.ok(env.id('weiyang-form'),'dedicated customization form must exist');
    assert.equal(env.id('weiyang-submit').disabled,true);
    assert.match(env.id('weiyang-status').textContent,/更新索引/);
    const buttons = env.id('items').querySelectorAll('button');
    assert.equal(buttons[0].disabled,true);
    assert.equal(buttons[1].disabled,true);
    assert.equal(buttons[2].disabled,false);
    assert.equal(env.calls.length,0);
  }
});

test('odd search results open registered customization only and preserve unsupported disabled state', async () => {
  const env = await browser(); env.selectAll();
  const buttons = env.id('items').querySelectorAll('button');
  assert.equal(buttons[0].textContent,'定制发放');
  assert.equal(buttons[0].disabled,false);
  assert.equal(buttons[1].disabled,true);
  assert.match(buttons[1].title,/未支持/);
  buttons[0].onclick();
  assert.equal(env.id('weiyang-template').value,'902');
  const slots = env.id('weiyang-slots').children;
  assert.equal(slots.length,3);
  assert.match(slots[0].children[0].textContent,/红色/);
  assert.match(slots[1].children[0].textContent,/蓝色/);
  assert.match(slots[2].children[0].textContent,/绿色/);
  assert.equal(env.calls.length,0);
});

test('custom form confirms exact values, colors and target counts before durable mail submission', async () => {
  const env = await browser(); env.selectAll();
  assert.ok(env.id('weiyang-form'),'dedicated customization form must exist');
  const template = env.id('weiyang-template'); template.value = '902'; template.onchange();
  const selects = env.id('weiyang-slots').querySelectorAll('select');
  const inputs = env.id('weiyang-slots').querySelectorAll('input');
  for (let index = 0; index < selects.length; index++) {
    selects[index].value = String(21 + index); selects[index].onchange();
    assert.equal(inputs[index].required,true); assert.equal(inputs[index].step,'1');
    inputs[index].value = String(index === 1 ? -10 : index === 0 ? 50 : 70);
  }
  assert.equal(inputs[0].max,'50'); assert.equal(inputs[1].min,'-10');
  env.id('weiyang-count').value = '100';
  env.id('weiyang-form').onsubmit({preventDefault(){}}); await env.flush();
  assert.equal(env.dialogs.length,1);
  assert.match(env.dialogs[0],/2 个角色/); assert.match(env.dialogs[0],/100 件/);
  assert.match(env.dialogs[0],/红色词条.*红色属性.*50/);
  assert.match(env.dialogs[0],/蓝色词条.*native blue.*-10/);
  assert.match(env.dialogs[0],/绿色词条.*绿色属性.*70/);
  assert.equal(env.calls.length,2);
  assert.ok(env.calls.every(call => call.route === '/api/s9a1/grant' && call.body.count === 100));
  assert.ok(env.calls.every(call => call.durable.length === 2 && call.durable.every(row => row.request.weiyang.state.third.value === 70)));
  assert.deepEqual(env.calls[0].body.weiyang.state,{first:{typeId:21,value:50,mountingId:1},second:{typeId:22,value:-10,mountingId:2},third:{typeId:23,value:70,mountingId:3},fourth:null});
});

test('index refresh updates odd availability and preserves edits while metadata is unchanged', async () => {
  const env = await browser({ready:false,templates:[]}); env.selectAll();
  const rows = env.id('items').children;
  assert.match(rows[0].querySelectorAll('small')[0].textContent,/未支持/);
  env.setCatalog(metadata()); await env.id('refresh').onclick();
  assert.equal(rows[0].querySelectorAll('button')[0].disabled,false);
  assert.match(rows[0].querySelectorAll('small')[0].textContent,/指定属性/);
  const template = env.id('weiyang-template'); template.value = '902'; template.onchange();
  const select = env.id('weiyang-slots').querySelectorAll('select')[0]; select.value = '21'; select.onchange();
  const value = env.id('weiyang-slots').querySelectorAll('input')[0]; value.value = '42';
  await env.id('refresh').onclick();
  assert.equal(env.id('weiyang-slots').querySelectorAll('input')[0].value,'42');
  env.setCatalog({ready:false,templates:[]}); await env.id('refresh').onclick();
  assert.equal(rows[0].querySelectorAll('button')[0].disabled,true);
  assert.equal(env.id('weiyang-submit').disabled,true);
  assert.equal(env.id('weiyang-slots').children.length,0);
});
