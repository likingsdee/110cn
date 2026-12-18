'use strict';
const {test} = require('node:test');
const assert = require('node:assert/strict');
let core;
try { core = require('../../Server/src/Serve100.Host/GmWeb/s9a1.js'); } catch { core = {}; }
const characters = [
  {characterId:1, account:'account-a', name:'甲', level:100, job:0},
  {characterId:2, account:'account-a', name:'乙', level:90, job:1},
  {characterId:3, account:'account-b', name:'丙', level:80, job:2}
];
let sequence = 0;
const uuid = () => `aaaaaaaa-bbbb-4ccc-8ddd-${String(++sequence).padStart(12,'0')}`;
const options = kind => ({kind, characters, sourceIdentity:'source-a', uuid, templateId:100, count:2, amount:300, name:'材料'});
function storage() {
  let value = '[]';
  return {getItem:() => value, setItem:(_key, next) => { value = next; }};
}

test('native Int64 mail receipts retain exact IDs and confirm original requests', async () => {
  const store = storage(), batch = core.createBatch(options('mail'));
  const original = JSON.stringify(batch.map(row => row.request));
  for (const status of ['Granted','Replay']) {
    await core.sendBatch(batch,{storage:store,send:async () => core.parseReply(
      `{"success":true,"readBack":true,"queued":false,"status":"${status}","messageId":8895779135261777135}`)});
    assert.ok(batch.every(row => row.status === 'confirmed'));
    assert.ok(batch.every(row => row.result.messageId === '8895779135261777135'));
    assert.equal(JSON.stringify(batch.map(row => row.request)),original);
    assert.equal(core.read(store)[0].result.messageId,'8895779135261777135');
  }
});

test('mail receipt IDs accept exact decimal strings and reject invalid or rounded identifiers', async () => {
  for (const messageId of [1,Number.MAX_SAFE_INTEGER,'1','9223372036854775807',0,-1,1.5,
    Number.MAX_SAFE_INTEGER+1,null,'0','-1','1e3','1.5','9223372036854775808','unknown']) {
    const batch=core.createBatch(options('mail'));
    await core.sendBatch(batch,{storage:storage(),send:async () =>
      ({success:true,readBack:true,queued:false,status:'Granted',messageId})});
    const valid=[1,Number.MAX_SAFE_INTEGER,'1','9223372036854775807'].includes(messageId);
    assert.ok(batch.every(row => row.status === (valid ? 'confirmed' : 'unknown')),String(messageId));
  }
});

test('PVF changes retain credit visibility and duplicate blocking while mail stays resource-bound', async () => {
  assert.equal(typeof core.sourceFor, 'function');
  const before = {sourceIdentity:'db-pvf-a',creditSourceIdentity:'db-credit'};
  const after = {sourceIdentity:'db-pvf-b',creditSourceIdentity:'db-credit'};
  const credit = core.createBatch({...options('credit'),sourceIdentity:core.sourceFor(before,'credit')});
  const mail = core.createBatch({...options('mail'),sourceIdentity:core.sourceFor(before,'mail')});
  credit.forEach(row => row.status = 'queued');
  assert.ok(credit.every(row => core.belongs(row,after)));
  assert.ok(mail.every(row => !core.belongs(row,after)));
  assert.ok(credit.every(row => !core.belongs(row,{...after,creditSourceIdentity:'other-db'})));
  assert.throws(() => core.createBatch({...options('credit'),sourceIdentity:core.sourceFor(after,'credit'),existing:credit}), /待核对/);
  const original = JSON.stringify(credit.map(row => row.request));
  const calls = [];
  await core.sendBatch(credit,{storage:storage(),send:async(path,body) => {
    assert.equal(body.sourceIdentity,core.sourceFor(after,'credit'));
    calls.push(path);return {success:true,readBack:true,queued:true,status:'Queued'};
  }});
  assert.equal(JSON.stringify(credit.map(row => row.request)),original);
  assert.ok(calls.every(path => path === '/api/s9a1/credit'));
});

test('mail targets every character; credit targets one selected character per actual account', () => {
  assert.equal(typeof core.createBatch, 'function', 'batch helpers must be available without a browser');
  const mail = core.createBatch(options('mail'));
  const credit = core.createBatch(options('credit'));
  assert.deepEqual(mail.map(row => row.request.characterId), [1,2,3]);
  assert.deepEqual(credit.map(row => row.request.characterId), [1,3]);
  assert.equal(new Set(mail.map(row => row.request.requestId)).size, 3);
  assert.equal(new Set(mail.map(row => row.batchId)).size, 1);
  assert.equal(mail[0].kind, 'mail');
  assert.match(credit[0].request.requestId, /^31570001-bbbb-4ccc-8ddd-/);
  assert.match(credit[1].request.requestId, /^31570003-bbbb-4ccc-8ddd-/);
});

test('failed whole-batch persistence aborts all network writes', async () => {
  const batch = core.createBatch(options('mail'));
  let sent = 0;
  const broken = {getItem:() => '[]', setItem:() => {throw Error('quota');}};
  await assert.rejects(core.sendBatch(batch, {storage:broken, send:async () => {sent++;}}), /quota/);
  assert.equal(sent, 0);
});

test('whole batch is stored before first call and retries retain exact route, identity and payload', async () => {
  const store = storage(), batch = core.createBatch(options('credit'));
  const calls = [], original = JSON.stringify(batch.map(row => row.request));
  let active = 0;
  const send = async (path, body) => {
    assert.equal(++active, 1, 'batch sends must remain sequential');
    assert.equal(JSON.parse(store.getItem()).length, 2, 'all targets must already be durable');
    calls.push({path, body:JSON.parse(JSON.stringify(body))});
    await Promise.resolve(); active--;
    throw Error('lost response');
  };
  await core.sendBatch(batch, {storage:store, send});
  assert.ok(batch.every(row => row.status === 'unknown'));
  const reloaded = JSON.parse(store.getItem());
  await core.sendBatch(reloaded, {storage:store, send});
  assert.equal(JSON.stringify(reloaded.map(row => row.request)), original);
  assert.deepEqual(calls.slice(0,2), calls.slice(2));
  assert.ok(calls.every(row => row.path === '/api/s9a1/credit'));
});

test('queued receipts stay pending; readback delivery and old mail retries use the right contract', async () => {
  const store = storage(), batch = core.createBatch(options('mail'));
  const progress = [];
  await core.sendBatch(batch, {storage:store, onProgress:value => progress.push(value), send:async () =>
    ({success:true, readBack:true, queued:true, status:'Queued'})});
  assert.ok(batch.every(row => row.status === 'queued'));
  assert.equal(progress.at(-1).queued, 3);
  assert.equal(progress.at(-1).confirmed, 0);
  const old = {...batch[0], request:{...batch[0].request}}; delete old.kind;
  let route;
  await core.sendBatch([old], {storage:store, send:async path => {
    route = path; return {success:true, readBack:true, queued:false, status:'Replay', messageId:10};
  }});
  assert.equal(route, '/api/s9a1/grant');
  assert.equal(old.status, 'confirmed');
});

test('same pending operation is blocked, including another character on the credited account', () => {
  const credit = core.createBatch(options('credit'));
  assert.throws(() => core.createBatch({...options('credit'), characters:[characters[1]], existing:credit}), /待核对/);
  const mail = core.createBatch(options('mail'));
  delete mail[0].kind;
  assert.throws(() => core.createBatch({...options('mail'), existing:mail}), /待核对/);
  assert.equal(core.createBatch({...options('credit'), amount:301, existing:credit}).length, 2);
});

test('selection and sends are bounded to 100 and missing account identity cannot be credited', async () => {
  const many = Array.from({length:101}, (_, i) => ({characterId:i+1,account:'a'+i,name:'角色'}));
  assert.throws(() => core.createBatch({...options('mail'), characters:many}), /100/);
  assert.throws(() => core.createBatch({...options('credit'), characters:[{characterId:1,name:'未知账号'}]}), /账号/);
  let calls = 0;
  await assert.rejects(core.sendBatch(Array(101).fill({}), {storage:storage(), send:async () => {calls++;}}), /100/);
  assert.equal(calls, 0);
});

test('a rejected retry cannot erase an earlier unknown or queued result', async () => {
  const store = storage(), batch = core.createBatch(options('credit'));
  batch[0].status = 'unknown'; batch[1].status = 'queued';
  await core.sendBatch(batch, {storage:store, send:async () => {const error = Error('forbidden'); error.rejected = true; throw error;}});
  assert.equal(batch[0].status, 'unknown');
  assert.equal(batch[1].status, 'queued');
});

test('UUID generation stays cryptographically random on HTTP origins without randomUUID', () => {
  const provider = {getRandomValues:bytes => { for (let i = 0; i < bytes.length; i++) bytes[i] = i; return bytes; }};
  assert.equal(core.randomUuid(provider), '00010203-0405-4607-8809-0a0b0c0d0e0f');
});

test('incomplete delivery receipt stays unknown and receipt storage failure stops the rest of a batch', async () => {
  const batch = core.createBatch(options('mail'));
  const store = storage();
  await core.sendBatch([batch[0]], {storage:store, send:async () => ({success:true,readBack:true,status:'Granted',queued:false})});
  assert.equal(batch[0].status, 'unknown');
  let writes = 0, calls = 0, durable = '[]';
  const failsOnReceipt = {getItem:() => durable, setItem:(_key, next) => {
    if (++writes === 3) throw Error('receipt quota'); durable = next;
  }};
  await assert.rejects(core.sendBatch(batch, {storage:failsOnReceipt, send:async () => {
    calls++; return {success:true,readBack:true,status:'Granted',queued:false,messageId:5};
  }}), /receipt quota/);
  assert.equal(calls, 1);
  assert.deepEqual(JSON.parse(durable).map(row => row.request), batch.map(row => row.request));
});

const jadeCatalog = () => ({ready:true, templates:[
  {templateId:901,name:'指定辟邪玉',subType:0,rarity:2,slots:[
    {mountingId:0,label:'辟邪玉词条',options:[{typeId:11,key:'native attack',label:'攻击词条',minimum:-20,maximum:30}]},
    {mountingId:0,label:'辟邪玉词条',options:[{typeId:12,key:'native stat',label:'属性词条',minimum:1,maximum:100}]}
  ]},
  {templateId:902,name:'指定玉荣',subType:1,rarity:1,slots:[
    {mountingId:1,label:'红色词条',options:[{typeId:21,key:'red option',label:'红色属性',minimum:1,maximum:50}]},
    {mountingId:2,label:'蓝色词条',options:[{typeId:22,key:'blue option',label:'蓝色属性',minimum:1,maximum:60}]},
    {mountingId:3,label:'绿色词条',options:[{typeId:23,key:'green option',label:'绿色属性',minimum:1,maximum:70}]}
  ]}
]});
const jadeSpec = () => ({state:{first:{typeId:11,value:-20,mountingId:0},second:{typeId:12,value:100,mountingId:0},third:null,fourth:null}});
const jadeOptions = () => ({...options('mail'),templateId:901,count:100,weiyang:jadeSpec(),weiyangCatalog:jadeCatalog()});

test('custom mail freezes a copied complete four-slot specification for every target', () => {
  const input = jadeOptions(), batch = core.createBatch(input);
  assert.deepEqual(batch[0].request.weiyang, input.weiyang);
  assert.notEqual(batch[0].request.weiyang, input.weiyang);
  assert.notEqual(batch[0].request.weiyang, batch[1].request.weiyang);
  input.weiyang.state.first.value = 4;
  assert.equal(batch[0].request.weiyang.state.first.value, -20);
  assert.ok(Object.isFrozen(batch[0].request));
  assert.ok(Object.isFrozen(batch[0].request.weiyang.state));
  assert.ok(Object.isFrozen(batch[0].request.weiyang.state.first));
  assert.throws(() => {batch[0].request.weiyang.state.first.value = 9;}, TypeError);
  assert.equal(batch[0].kind, 'mail');
  assert.equal(batch[0].request.count,100);
});

test('custom mail requires ready registered metadata and exact supported slots', () => {
  for (const metadata of [undefined,{}, {ready:false,templates:jadeCatalog().templates}, {ready:true,templates:[]}]) {
    assert.throws(() => core.createBatch({...jadeOptions(),weiyangCatalog:metadata}), /索引|模板/);
  }
  const broken = jadeCatalog(); broken.templates[0].slots = [];
  assert.throws(() => core.createBatch({...jadeOptions(),weiyangCatalog:broken}), /索引|模板/);
  const mismatched = {...jadeCatalog(),sourceIdentity:'other-source'};
  assert.throws(() => core.createBatch({...jadeOptions(),weiyangCatalog:mismatched}), /索引|数据源/);
  for (const mutate of [
    spec => {spec.state.second = null;},
    spec => {spec.state.third = {typeId:11,value:1,mountingId:0};},
    spec => {delete spec.state.fourth;},
    spec => {spec.state.first.typeId = 12;},
    spec => {spec.state.first.mountingId = 1;},
    spec => {spec.state.first.value = 0;},
    spec => {spec.state.first.value = -21;},
    spec => {spec.state.first.value = 31;},
    spec => {spec.state.first.value = 1.5;},
    spec => {spec.state.first.value = '2';}
  ]) {
    const input = jadeOptions(); mutate(input.weiyang);
    assert.throws(() => core.createBatch(input), /词条|槽|数值/);
  }
});

test('custom nonstackable count is 1 through 100; ordinary mail and credit stay unchanged', () => {
  for (const count of [0,101,1.5,1000000]) assert.throws(() => core.createBatch({...jadeOptions(),count}), /100|数量/);
  assert.equal(core.createBatch({...jadeOptions(),count:1})[0].request.count,1);
  assert.throws(() => core.createBatch({...jadeOptions(),kind:'credit'}), /邮件/);
  assert.equal(core.createBatch({...options('mail'),count:1000000})[0].request.count,1000000);
  assert.ok(core.createBatch(options('mail')).every(row => !Object.hasOwn(row.request,'weiyang')));
});

test('jade colors and native ranges follow metadata order without percent conversion', () => {
  assert.equal(typeof core.weiyangTemplate, 'function');
  const catalog = jadeCatalog(), spec = {state:{
    first:{typeId:21,value:50,mountingId:1},second:{typeId:22,value:60,mountingId:2},third:{typeId:23,value:70,mountingId:3},fourth:null
  }};
  const batch = core.createBatch({...jadeOptions(),templateId:902,weiyang:spec});
  assert.deepEqual(batch[0].request.weiyang,spec);
  assert.match(core.weiyangSummary(catalog,902,spec), /红色词条.*红色属性.*50/);
  assert.match(core.weiyangSummary(catalog,902,spec), /蓝色词条.*蓝色属性.*60/);
  assert.match(core.weiyangSummary(catalog,902,spec), /绿色词条.*绿色属性.*70/);
  assert.doesNotMatch(core.weiyangSummary(catalog,902,spec), /%/);
  spec.state.first.mountingId = 2;
  assert.throws(() => core.createBatch({...jadeOptions(),templateId:902,weiyang:spec}), /词条|槽/);
});

test('custom retry preserves same ID and all parameters after reload and editor changes', async () => {
  const input = jadeOptions(), store = storage(), batch = core.createBatch(input), calls = [];
  const original = JSON.stringify(batch.map(row => row.request));
  const send = async (path,body) => {
    assert.equal(JSON.parse(store.getItem()).length,3);
    assert.ok(JSON.parse(store.getItem()).every(row => row.request.weiyang.state.second.value === 100));
    calls.push({path,body:JSON.parse(JSON.stringify(body))});
    throw Error('response lost');
  };
  await core.sendBatch(batch,{storage:store,send});
  input.weiyang.state.second.value = 1;
  const restored = core.read(store);
  assert.ok(Object.isFrozen(restored[0].request.weiyang.state.first));
  await core.sendBatch(restored,{storage:store,send});
  assert.equal(JSON.stringify(restored.map(row => row.request)),original);
  assert.deepEqual(calls.slice(0,3),calls.slice(3));
  assert.ok(calls.every(row => row.path === '/api/s9a1/grant'));
});

test('custom mail cannot send when complete batch persistence fails', async () => {
  const batch = core.createBatch(jadeOptions()); let sent = 0;
  await assert.rejects(core.sendBatch(batch,{storage:{getItem:() => '[]',setItem:() => {throw Error('quota');}},send:async () => {sent++;}}),/quota/);
  assert.equal(sent,0);
});

test('existing pending ordinary mail blocks custom intent; rejected old mail is never auto retried', async () => {
  const old = core.createBatch({...options('mail'),templateId:901});
  assert.throws(() => core.createBatch({...jadeOptions(),existing:old}),/待核对/);
  old.forEach(row => {delete row.kind; row.status = 'rejected';});
  const next = core.createBatch({...jadeOptions(),existing:old});
  const calls = [];
  await core.sendBatch(next,{storage:storage(),send:async (_path,body) => {
    calls.push(body); return {success:true,readBack:true,status:'Granted',queued:false,messageId:5};
  }});
  assert.equal(calls.length,3);
  assert.ok(calls.every(row => row.weiyang));
  assert.ok(calls.every(row => !old.some(previous => previous.request.requestId === row.requestId)));
});

test('gold-only mail and crafted equipment mail preserve exact frozen attributes and validate bounds', () => {
  const goldBatch = core.createBatch({
    kind: 'mail', goldOnly: true, characters, sourceIdentity: 'source-a', uuid,
    templateId: 0, count: 0, gold: 5000000, sender: '活动大使', title: '补偿'
  });
  assert.equal(goldBatch.length, 3);
  assert.equal(goldBatch[0].request.templateId, 0);
  assert.equal(goldBatch[0].request.count, 0);
  assert.equal(goldBatch[0].request.gold, 5000000);
  assert.equal(goldBatch[0].request.sender, '活动大使');
  assert.throws(() => core.createBatch({ kind: 'mail', goldOnly: true, characters, sourceIdentity: 'source-a', uuid, gold: 0 }), /金币/);

  const craftBatch = core.createBatch({
    ...options('mail'), count: 1, qualityPercent: 100, reinforcement: 12, forge: 8,
    amplificationType: 3, amplificationValue: 110
  });
  assert.equal(craftBatch[0].request.qualityPercent, 100);
  assert.equal(craftBatch[0].request.reinforcement, 12);
  assert.equal(craftBatch[0].request.forge, 8);
  assert.equal(craftBatch[0].request.amplificationType, 3);
  assert.equal(craftBatch[0].request.amplificationValue, 110);
  assert.match(craftBatch[0].configuration, /最上级.*强化 \+12.*锻造 \+8.*红字力量 \+110/);
  assert.throws(() => core.createBatch({ ...options('mail'), count: 1, reinforcement: 32 }), /强化/);
  assert.throws(() => core.createBatch({ ...options('mail'), count: 1, amplificationType: 3, amplificationValue: 0 }), /红字/);
});

test('concurrent sendMailBatch submits crafted equipment and gold-only payloads in chunks', async () => {
  const store = storage();
  const craftBatch = core.createBatch({
    ...options('mail'), count: 1, qualityPercent: 100, reinforcement: 12, gold: 888
  });
  const submitted = [];
  await core.sendBatch(craftBatch, {
    storage: store,
    sendMailBatch: async requests => {
      submitted.push(requests);
      return {
        results: requests.map((r, idx) => ({
          success: true, readBack: true, queued: false, status: 'Granted', messageId: String(1000 + idx)
        }))
      };
    }
  });
  assert.equal(submitted.length, 1);
  assert.equal(submitted[0].length, 3);
  assert.equal(submitted[0][0].reinforcement, 12);
  assert.equal(submitted[0][0].gold, 888);
  assert.ok(craftBatch.every(r => r.status === 'confirmed'));
});

test('sendCreditBatch chunks large batches into groups of 25 with incremental progress updates', async () => {
  const store = storage();
  const manyChars = Array.from({ length: 60 }, (_, i) => ({
    characterId: i + 1, account: `acc-${i + 1}`, name: `角色${i + 1}`, level: 110, job: 0
  }));
  const creditBatch = core.createBatch({
    kind: 'credit', characters: manyChars, sourceIdentity: 'source-credit', uuid, amount: 1000000
  });
  const chunkSizes = [];
  const progressCounts = [];
  await core.sendBatch(creditBatch, {
    storage: store,
    sendCreditBatch: async requests => {
      chunkSizes.push(requests.length);
      return {
        results: requests.map(r => ({
          success: true, readBack: true, queued: false, status: 'Granted',
          requestId: r.requestId, currentCera: 1000000
        }))
      };
    },
    onProgress: value => progressCounts.push(value.completed)
  });
  assert.deepEqual(chunkSizes, [25, 25, 10]);
  assert.deepEqual(progressCounts, [0, 25, 50, 60]);
  assert.ok(creditBatch.every(r => r.status === 'confirmed'));
});
