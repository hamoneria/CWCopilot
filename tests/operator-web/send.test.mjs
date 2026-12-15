import test from 'node:test';
import assert from 'node:assert/strict';
import { StationClient } from '../../src/CWCopilot.Agent/OperatorWeb/protocol.mjs';

test('ручной и полуавтоматический режимы отправляют текст один раз, STOP отменяет подготовку', async t => {
  const elements = new Map();
  const field = (value = '') => ({
    value, defaultValue: value, children: [], addEventListener() {},
    append(...items) { this.children.push(...items); },
    replaceChildren(...items) { this.children = items; },
    querySelector() { return field(); },
    showModal() { assert.fail('Повторное подтверждение передачи'); }
  });
  const get = id => {
    if (!elements.has(id)) elements.set(id, field());
    return elements.get(id);
  };
  for (const [id, value] of Object.entries({wpm:'20',power:'5',minutes:'60',authMode:'Trusted'})) elements.set(id, field(value));
  const globals = {
    document: { documentElement: {}, addEventListener() {}, getElementById: get, createElement: () => field(), querySelectorAll: () => [] },
    location: { protocol: 'https:', search: '?lang=ru' }, window: { addEventListener() {} },
    localStorage: { getItem: () => null, setItem() {}, removeItem() {} }, requestAnimationFrame() {}
  };
  for (const [key, value] of Object.entries(globals)) {
    const old = Object.getOwnPropertyDescriptor(globalThis, key);
    Object.defineProperty(globalThis, key, { value, configurable: true });
    t.after(() => { if (old) Object.defineProperty(globalThis, key, old); else delete globalThis[key]; });
  }
  let snapshot = { revision: 1, stationProfileId: 'synthetic', mode: 'Manual', runState: 'Idle',
    history: [], expectations: [], phase: 'Listening', stage: 'listening', draftText: '' };
  const sent = [];
  let stopCount = 0, pendingSave, pendingSend;
  t.mock.method(StationClient.prototype, 'events', () => new Promise(() => {}));
  t.mock.method(StationClient.prototype, 'call', async (path, request = {}) => {
    switch (path) {
      case 'health': return { protocolVersion: '1.0', capabilities: ['station-session'], accessRole: 'Robot' };
      case 'settings': return { stationProfileId: snapshot.stationProfileId };
      case 'status': return { revision: 1, radio: { connectionState: 'Connected', isTransmitting: false, frequencyHz: 14060000 } };
      case 'operator/handoff': return null;
      case 'operator/lease': return { leaseToken: 'synthetic' };
      case 'session':
        if (request.method === 'PUT') {
          if (pendingSave) await pendingSave.promise;
          snapshot = { ...snapshot, ...request.body, revision: snapshot.revision + 1 };
        }
        return snapshot;
      case 'radio/cw/send':
        sent.push(request.body.text);
        if (pendingSend) await pendingSend.promise;
        return { accepted: true, radioStateRestored: true };
      case 'control/stop': stopCount++; return { accepted: true };
      default: assert.fail(path);
    }
  });
  const tick = () => new Promise(resolve => setImmediate(resolve));
  const edit = text => { get('draft').value = text; get('draft').oninput(); };
  const mode = async value => { get('mode').value = value; get('mode').onchange(); await tick(); };
  await import('../../src/CWCopilot.Agent/OperatorWeb/app.js');
  try {
    get('connectForm').onsubmit({ preventDefault() {} });
    await tick();
    assert.equal(get('take').hidden, false, get('notice').textContent);
    edit('XX0TEST K');
    assert.equal(get('send').disabled, true);
    await get('take').onclick();
    await mode('QsoRobot');
    assert.equal(get('manualSendHint').hidden, true);
    get('minutes').value = '0';
    get('minutes').oninput();
    assert.equal(get('start').disabled, true);
    for (const name of ['Manual', 'SemiAutomatic']) {
      await mode(name);
      assert.equal(get('manualSendHint').hidden, false);
      const text = name === 'Manual' ? 'XX0TEST K' : 'CQ DE XX0TEST K';
      edit(text);
      assert.equal(get('send').disabled, false, get('notice').textContent);
      const count = sent.length;
      pendingSend = Promise.withResolvers();
      const request = get('send').onclick();
      await tick();
      assert.equal(get('send').disabled, true);
      assert.equal(get('stop').disabled, false);
      get('send').onclick();
      pendingSend.resolve();
      await request;
      assert.deepEqual(sent.slice(count), [text]);
    }
    edit('CQ CQ DE XX0TEST K');
    pendingSave = Promise.withResolvers();
    const request = get('send').onclick();
    await get('stop').onclick();
    pendingSave.resolve();
    await request;
    assert.equal(stopCount, 1);
    assert.equal(sent.length, 2);
  } finally { get('logout').onclick(); }
});
