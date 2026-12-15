import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { test } from 'node:test';
import { readFile } from 'node:fs/promises';
import { catalog } from '../../src/CWCopilot.Agent/OperatorWeb/catalog.mjs';
import { selectLanguage, t } from '../../src/CWCopilot.Agent/OperatorWeb/language.mjs';
import { StationClient, sha256, encodePassword, manualSettings, automationSettings, describeTxMeter, splitText, remainingSeconds, stageText, decisionText, clientLabel } from '../../src/CWCopilot.Agent/OperatorWeb/protocol.mjs';

test('only built-in client labels change with the language of the observer', () => {
  try {
    selectLanguage('de');
    assert.equal(clientLabel('Автомат станции'), 'Stationsautomatik');
    assert.equal(clientLabel('Remote client · ABC123'), 'Remote-Client · ABC123');
    selectLanguage('ru');
    assert.equal(clientLabel('Stationsfenster · ABC123'), 'Панель станции · ABC123');
    assert.equal(clientLabel('Synthetic Owner · ABC123'), 'Synthetic Owner · ABC123');
    assert.equal(clientLabel('Remote client · custom'), 'Remote client · custom');
  } finally { selectLanguage('ru'); }
});

test('automation decisions follow the panel language and never show unknown codes', () => {
  try {
    for (const [language, phrase] of [['ru', 'окна работы'], ['en', 'operating window'], ['de', 'Betriebszeitfenster']]) {
      selectLanguage(language);
      assert.ok(decisionText('schedule_waiting').includes(phrase));
      assert.equal(decisionText('request_timeout'), decisionText('provider_timeout'));
      assert.notEqual(decisionText('tx_confirmed'), decisionText('tx_rejected'));
      assert.equal(decisionText('unknown_server_detail'), t('DecisionUnknown'));
      assert.equal(decisionText('constructor'), t('DecisionUnknown'));
    }
  } finally { selectLanguage('ru'); }
});

test('SHA-256 matches native vectors including non-ASCII VPN passwords',()=>{
  for(const value of ['', 'abc', 'synthetic-password', 'учебный пароль', 'x'.repeat(1000)])
    assert.equal(sha256(value),createHash('sha256').update(value).digest('hex').toUpperCase());
  assert.equal(encodePassword('synthetic-password'),createHash('sha256').update('CWCopilot/password/v1/synthetic-password').digest('hex').toUpperCase());
});
test('показания IC-7100 отличают паузу от отсутствия данных и предупреждают о сдвиге TX', () => {
  const meter = {observedAtUtc:'2026-01-02T03:04:05Z',vfoHz:14060000,splitMode:'Simplex',isActive:true,
    poPercent:50,swr:1.5,poSamples:3,swrSamples:1};
  try {
    selectLanguage('ru');
    assert.equal(describeTxMeter(null), null);
    const live = describeTxMeter(meter,'ru');
    assert.equal(live.warning,false);
    assert.match(live.values,/50%.*КСВ.*1,5/);
    assert.match(live.time,/03:04:05 UTC.*14.060000/);
    assert.match(live.samples,/3 \/ 1/);
    const missing = describeTxMeter({...meter,poPercent:null,poSamples:0},'ru');
    assert.match(missing.values,/нет данных/);
    const zero = describeTxMeter({...meter,poPercent:0},'ru');
    assert.match(zero.values,/0%/);
    assert.doesNotMatch(zero.values,/1,5/);
    for(const mode of ['Split','DupMinus','DupPlus','Unknown']) {
      const completed = describeTxMeter({...meter,isActive:false,splitMode:mode},'ru');
      assert.equal(completed.warning,true);
      assert.match(completed.title,/Последний/);
      assert.match(completed.split,/SPLIT|DUP/);
    }
    assert.equal(splitText('DupPlus').includes('DUP+'),true);
    selectLanguage('de');
    assert.match(describeTxMeter({...meter,swr:3},'de').values,/SWR ≥3/);
    selectLanguage('en');
    assert.match(describeTxMeter({...meter,swr:null,swrSamples:0},'en').values,/SWR -/);
  } finally { selectLanguage('ru'); }
});
test('manual settings do not depend on a hidden robot timer',()=>{
  assert.deepEqual(manualSettings(14060000,20,5),{frequencyHz:14060000,wordsPerMinute:20,rfPowerLevel:13});
  assert.throws(()=>manualSettings(14060000,60,5));
  assert.throws(()=>automationSettings({},14060000,20,5,0,true));
});
test('automation retains server schedule and priorities',()=>{
  const policy={schedule:{timeZoneId:'UTC',windows:[{days:127,startMinute:0,endMinute:60}]},correspondents:{priorityCallsigns:['XX1TEST'],excludedCallsigns:[],repeatScope:'AnyBand'},maximumTotalTransmissions:12};
  const next=automationSettings(policy,14060000,20,5,60,true);
  assert.deepEqual(next.schedule,policy.schedule);assert.deepEqual(next.correspondents,policy.correspondents);
  assert.equal(next.maximumTotalTransmissions,12);assert.equal(next.rfPowerLevel,13);
  assert.throws(()=>automationSettings(policy,14060000,60,5,60,true));
});
test('countdown follows server time plus monotonic elapsed',()=>{
  const s={deadlineUtc:'2026-01-02T00:01:00Z',serverTimeUtc:'2026-01-02T00:00:00Z'};
  assert.equal(remainingSeconds(s,1000,4000),57);assert.equal(remainingSeconds(s,0,90000),0);
  assert.equal(remainingSeconds({},0,1),null);
});
test('completed and paused stages are not mistaken for active TX',()=>{
  assert.equal(stageText({runState:'Paused',stage:'transmission_interrupted'}),'Передача не подтверждена');
  assert.equal(stageText({mode:'QsoRobot',runState:'Paused',stage:'paused'}),'Автомат на паузе');
  assert.match(stageText({mode:'SemiAutomatic',runState:'Paused',stage:'ready_to_send'}),/Ответ готов/);
  assert.equal(stageText({logged:true,runState:'Completed'}),'QSO завершено');
  assert.match(stageText({stage:'manual_text_sent'}),/RX подтверждён/);
  assert.match(stageText({stage:'awaiting_reply'}),/ожидаем ответ корреспондента/);
});
test('manual send connects the radio first and sends only once', async () => {
  const client = new StationClient(), lease = "synthetic-lease", sentText = {text:"XX0TEST"};
  const controller = new AbortController();
  for (const [initial, ready] of [["Disconnected",false], ["Disconnected",true], ["Connected",true], ["Faulted",false]]) {
    const calls = [];
    client.call = async (path, request) => {
      calls.push(path);
      assert.equal(request.signal, controller.signal);
      if (path === "status") return { radio: { connectionState:initial } };
      assert.equal(request.lease, lease);
      if (path === "radio/connect") return { radio: { connectionState: ready ? "Connected" : "Disconnected" } };
      assert.deepEqual(request.body, sentText);
      return { accepted:true, radioStateRestored:true };
    };
    const operation = client.sendManualCw(sentText, lease, controller.signal);
    if (ready) await operation;
    else await assert.rejects(operation, { code:"radio_not_ready" });
    assert.deepEqual(calls, ["status", ...(initial === "Disconnected" ? ["radio/connect"] : []), ...(ready ? ["radio/cw/send"] : [])]);
  }
});
test('every operator label and message has matching Russian, English and German translations', async () => {
  const root = new URL('../../src/CWCopilot.Agent/OperatorWeb/', import.meta.url);
  const files = await Promise.all(['index.html', 'app.js', 'ai-settings.mjs', 'protocol.mjs']
    .map(file => readFile(new URL(file, root), 'utf8')));
  const keys = new Set(files.flatMap(source => Array.from(
    source.matchAll(/(?:data-i18n(?:-aria-label|-title|-placeholder)?="|\bt\(")(\w+)"/g), match => match[1])));
  assert.deepEqual([...keys].sort(), Object.keys(catalog).sort());
  for (const [key, variants] of Object.entries(catalog)) {
    assert.equal(variants.length, 3, key);
    for (const value of variants) {
      assert.ok(value.trim(), key);
      assert.deepEqual(value.match(/\{\d+\}/g)?.sort() ?? [], variants[0].match(/\{\d+\}/g)?.sort() ?? [], key);
    }
  }
  try {
    assert.equal(selectLanguage('system', ['fr-CA', 'de-DE']), 'de');
    assert.match(stageText({mode:'SemiAutomatic',runState:'Paused',stage:'ready_to_send'}), /Antwort/);
    assert.equal(selectLanguage('en', ['ru']), 'en');
    assert.equal(t('qsoWith', 'XX1TEST'), 'QSO with XX1TEST');
  } finally { selectLanguage('ru'); }
});
test('commands carry secrets only in headers and are never retried or redirected',async()=>{
  const previous=globalThis.fetch;let count=0;
  globalThis.fetch=async(url,options)=>{count++;assert.equal(url,'/api/v1/radio/cw/send');assert.equal(options.redirect,'error');assert.equal(options.headers['X-CWCopilot-Access-Token'],'synthetic-secret');assert.equal(options.headers['X-CWCopilot-Operator-Lease'],'synthetic-lease');throw new TypeError('synthetic network failure');};
  try{await assert.rejects(new StationClient('synthetic-secret','synthetic-instance').call('radio/cw/send',{method:'POST',lease:'synthetic-lease',body:{text:'XX0TEST'}}));assert.equal(count,1);}finally{globalThis.fetch=previous;}
});
test('a stream restores complete messages when the tunnel splits the line ending', async () => {
  const previous = globalThis.fetch;
  const chunks = ['data: {"sequence":1}\r', '\n\r', '\n', 'data: {"sequence":2}\r\n\r', '\n'];
  globalThis.fetch = async () => new Response(new ReadableStream({
    start(controller) {
      for (const chunk of chunks) controller.enqueue(new TextEncoder().encode(chunk));
      controller.close();
    }
  }));
  try {
    const received = [];
    await new StationClient().events(event => received.push(event.sequence), new AbortController().signal);
    assert.deepEqual(received, [1, 2]);
  } finally { globalThis.fetch = previous; }
});
test('STOP runs independently of a pending transmission',async()=>{
  const previous=globalThis.fetch, controller=new AbortController();let started;
  const pending=new Promise(resolve=>{started=resolve;});let stopped=false;
  globalThis.fetch=async(url,options)=>{
    if(url.endsWith('/control/stop')){stopped=true;return new Response(JSON.stringify({accepted:true}));}
    started();return await new Promise((_,reject)=>options.signal.addEventListener('abort',()=>reject(new DOMException('aborted','AbortError')),{once:true}));
  };
  try{const client=new StationClient();const tx=client.call('radio/cw/send',{method:'POST',body:{text:'XX0TEST'},signal:controller.signal});
    await pending;await client.call('control/stop',{method:'POST',body:{}});assert.equal(stopped,true);controller.abort();await assert.rejects(tx);
  }finally{globalThis.fetch=previous;}
});
