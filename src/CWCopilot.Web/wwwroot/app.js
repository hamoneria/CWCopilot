const $=id=>document.getElementById(id);
const commandHeaders={'X-CWCopilot-Web-Request':'1'};
const supportedLanguages=['en','ru','de'];
const requestedLanguage=new URLSearchParams(location.search).get('lang');
let language=supportedLanguages.includes(requestedLanguage)?requestedLanguage:
  (supportedLanguages.includes(localStorage.getItem('cwcopilot-language'))?localStorage.getItem('cwcopilot-language'):'en');
const t=(key,values={})=>{
  const template=window.CWCopilotLocales[language]?.[key]??window.CWCopilotLocales.en[key]??key;
  return Object.entries(values).reduce((text,[name,value])=>text.replaceAll(`{${name}}`,String(value)),template);
};
function applyLanguage(){
  document.documentElement.lang=language;
  $('language').value=language;
  for(const element of document.querySelectorAll('[data-i18n]'))element.textContent=t(element.dataset.i18n);
  renderDashboard(dashboard);
}
function setLanguage(next){
  if(!supportedLanguages.includes(next))return;
  language=next;localStorage.setItem('cwcopilot-language',next);applyLanguage();refresh();
}
const serverTextKeys={
  'INACTIVE':'status_inactive','STARTING':'status_starting','TX · TRANSMITTING':'status_transmitting',
  'RX · LISTENING':'status_listening','COMPLETED':'status_completed',
  'RX · PASSIVE LISTENING':'status_passive','STOPPED':'status_stopped',
  'Check the parameters and run the arm preview.':'next_check',
  'After the interlock check, the quiet interval before CQ will begin.':'next_start_cq',
  'After the interlock check, continuous listening for incoming CQ will begin.':'next_start_wait',
  'The QSO completed and was written to ADIF.':'next_qso_logged',
  'Auto-TX is disarmed; check the outcome and remaining RX.':'next_disarmed',
  'The session is inactive; the radio has returned to safe RX.':'next_stopped',
  'The semi-automatic assistant is disabled.':'qso_off',
  'Listening for CQ and addressed messages; every transmission requires confirmation.':'qso_listening',
  'A general CQ call is ready.':'qso_cq_ready',
  'QSO reset; listening for the next CQ.':'qso_reset_listening',
  'The standard QSO is complete. Reset the assistant for the next contact.':'qso_complete_reset',
  'Transmission confirmed; waiting for the next addressed QSO phase.':'qso_wait_phase',
  'A fragment was received, but the next QSO phase is not clear yet.':'qso_fragment',
  'A reply to the received text is ready.':'qso_reply',
  'A general CQ call is ready. Transmission requires separate operator confirmation.':'qso_general_confirm',
  'A CQ and caller callsign were detected. A reply is ready.':'qso_detected',
  'Your callsign was found in the received text. RST and profile data are ready.':'qso_exchange',
  'TU/73/SK was detected. A standard QSO closing is ready.':'qso_closing'
};
const localizeServerText=text=>serverTextKeys[text]?t(serverTextKeys[text]):text;
const localRobotStrategy=preview=>t(preview.initiateCq?'robot_strategy_cq':'robot_strategy_wait');
const localRobotPlan=preview=>preview.initiateCq
  ?t('robot_plan_cq',{quiet:Number($('robot-quiet').value),calls:preview.maximumCqCalls,reply:Number($('robot-reply').value),cycle:Number($('robot-cycle').value)})
  :t('robot_plan_wait');
let dashboard=null;
let timelineEvents=[];
let pendingTx=null;
let txAnimation=0;
let txBusy=false;
let loadedSuggestionRevision=null;
let robotTransmissionText=null;

function renderOperation(d){
  if(!d)return;
  const robotActive=d.robotSession.active;
  const transmitting=d.status.radio.isTransmitting;
  const receiving=d.status.audio.isMonitoring;
  const actualText=d.robotSession.currentTransmission?.text||
    (txBusy&&pendingTx?.text)||'—';
  $('tx-actual').textContent=transmitting?actualText:t('no_tx');
  if(transmitting){
    $('operation-now').textContent=t('now_transmitting');
    $('operation-now-detail').textContent=actualText;
  }else if(receiving){
    $('operation-now').textContent=t('now_receiving');
    $('operation-now-detail').textContent=t('actual_frequency_mode',{
      frequency:d.status.radio.frequencyHz?
        (d.status.radio.frequencyHz/1e6).toFixed(6):'—',
      mode:d.status.radio.mode||'—'
    });
  }else{
    $('operation-now').textContent=t('now_idle');
    $('operation-now-detail').textContent=d.status.activity;
  }
  $('operation-next').textContent=robotActive?
    localizeServerText(d.robotSession.nextAction):
    t(d.webControl.hasControl?'next_operator_action':'next_take_control');
  $('operation-next-detail').textContent=robotActive?
    d.robotSession.stage:t('next_manual_detail');
  if(d.robotSession.deadlineUtc){
    const seconds=Math.max(0,Math.ceil(
      (new Date(d.robotSession.deadlineUtc)-Date.now())/1000));
    $('operation-deadline').textContent=t('seconds_count',{seconds});
    $('operation-deadline-detail').textContent=t('robot_deadline');
  }else{
    $('operation-deadline').textContent='—';
    $('operation-deadline-detail').textContent=t('no_deadline');
  }
  document.querySelector('.operation-strip').classList.toggle('transmitting',transmitting);
}

function renderRxDraftState(){
  if(!dashboard)return;
  const actualFrequency=dashboard.status.radio.frequencyHz;
  const actualMode=(dashboard.status.radio.mode||'').toLowerCase();
  const draftFrequency=Number($('rx-frequency').value);
  const draftMode=$('rx-mode').value.toLowerCase();
  const matches=actualFrequency===draftFrequency&&actualMode===draftMode;
  $('rx-draft-state').textContent=t(matches?'rx_draft_matches':'rx_draft_differs');
  $('rx-draft-state').classList.toggle('warning',!matches);
}

function renderDashboard(d){
  if(!d)return;
  $('header-station-name').textContent=
    `${d.station.callsign} · ${d.station.profileName}`;
  $('header-station-detail').textContent=
    `${d.station.radioModel} · ${d.station.agentEndpoint}`;
  $('station-name').textContent=d.station.profileName;
  $('station-callsign').textContent=t('station_callsign',{callsign:d.station.callsign});
  $('station-agent').textContent=t('station_agent',{
    model:d.station.radioModel,
    endpoint:d.station.agentEndpoint
  });
  $('rx-actual').textContent=t('actual_frequency_mode',{
    frequency:d.status.radio.frequencyHz?
      (d.status.radio.frequencyHz/1e6).toFixed(6):'—',
    mode:d.status.radio.mode||'—'
  });
  renderRxDraftState();
  renderOperation(d);
}

async function errorText(response){
  try{const body=await response.json();return body.error||`HTTP ${response.status}`;}
  catch{return `HTTP ${response.status}`;}
}

function mergeEvent(item){
  if(timelineEvents.some(existing=>existing.sequence===item.sequence))return;
  timelineEvents.unshift(item);
  timelineEvents=timelineEvents.slice(0,200);
  renderEvents(timelineEvents);
}

function renderEvents(items){
  const box=$('events');
  const follow=box.scrollTop<=4;
  const oldHeight=box.scrollHeight;
  const oldTop=box.scrollTop;
  box.replaceChildren();
  for(const item of items){
    const row=document.createElement('div');row.className='event';
    const time=document.createElement('time');time.textContent=new Date(item.timestampUtc).toLocaleTimeString();
    const kind=document.createElement('span');kind.className='kind';kind.textContent=item.type;
    const body=document.createElement('div');body.className='body';
    const main=document.createElement('div');main.textContent=item.decodedText||item.message;
    if(item.decodedText)main.className='decoded';
    if(item.type==='TX')main.className='tx';
    body.append(main);
    if(item.decodedText&&item.toneFrequencyHz!=null&&item.wordsPerMinute!=null){
      const detail=document.createElement('div');detail.className='detail';
      detail.textContent=`${item.toneFrequencyHz.toFixed(0)} Hz · ${item.wordsPerMinute.toFixed(1)} WPM`;
      body.append(detail);
    }
    row.append(time,kind,body);box.append(row);
  }
  if(follow)box.scrollTop=0;else box.scrollTop=oldTop+box.scrollHeight-oldHeight;
}

async function refresh(){
  try{
    const r=await fetch('/api/dashboard',{cache:'no-store'});
    if(!r.ok)throw new Error(await errorText(r));
    const d=await r.json();dashboard=d;
    renderDashboard(d);
    $('role').textContent=t('role',{role:d.health.accessRole});
    $('agent').textContent=d.health.status;
    $('lease').textContent=d.status.operatorLease?t('lease_owner',{name:d.status.operatorLease.clientName}):t('lease_free');
    $('radio').textContent=`${d.status.radio.connectionState} · ${d.status.radio.mode??'—'}`;
    $('frequency').textContent=d.status.radio.frequencyHz?`${(d.status.radio.frequencyHz/1e6).toFixed(6)} MHz`:'—';
    $('audio').textContent=d.status.audio.connectionState;
    $('activity').textContent=d.status.activity;
    $('robot').textContent=d.robotArm.isArmed?'ARMED':'DISARMED';
    $('updated').textContent=new Date(d.status.timestampUtc).toLocaleTimeString();
    const control=d.webControl.hasControl;
    const robotActive=d.robotSession.active;
    const occupied=!!d.status.operatorLease&&!control;
    const pending=d.webControl.requestedHandoffState==='Pending';
    $('take').textContent=t(occupied?'control_request':'control_take');
    $('take').disabled=control||pending||d.health.accessRole==='Viewer';
    $('tx-preview').disabled=d.health.accessRole==='Viewer';
    $('tx-send').disabled=!control||txBusy;
    $('release').disabled=!control||txBusy||robotActive;
    $('rx-start').disabled=!control||txBusy||robotActive;
    $('rx-stop').disabled=!control||txBusy||robotActive;
    const incoming=control&&d.handoff?.state==='Pending'&&d.handoff.requesterClientName!==d.webControl.clientName;
    $('approve').hidden=!incoming;$('deny').hidden=!incoming;
    if(incoming)$('lease').textContent=t('handoff_incoming',{name:d.handoff.requesterClientName});
    $('qso-phase').textContent=d.qso.enabled?t(`qso_${d.qso.phase}`):t('disabled');
    $('qso-remote').textContent=t('correspondent',{value:d.qso.remoteCallsign||'—'});
    $('qso-received').textContent=t('last_rx',{value:d.qso.lastReceivedText||'—'});
    $('qso-explanation').textContent=localizeServerText(d.qso.explanation);
    $('qso-enable').textContent=t(d.qso.enabled?'assistant_disable':'assistant_enable');
    $('qso-enable').disabled=robotActive;
    $('qso-cq').disabled=!d.qso.enabled||txBusy||robotActive;
    $('qso-reset').disabled=!d.qso.enabled||txBusy||robotActive;
    if(d.qso.suggestion&&d.qso.suggestion.revision!==loadedSuggestionRevision){
      loadedSuggestionRevision=d.qso.suggestion.revision;
      $('tx-text').value=d.qso.suggestion.text;
      $('message').textContent=t('reply_ready',{value:localizeServerText(d.qso.suggestion.explanation)});
    }
    document.querySelector('.robot-panel').classList.toggle('active',robotActive);
    $('robot-activity').textContent=localizeServerText(d.robotSession.activity);
    $('robot-stage').textContent=d.robotSession.stage;
    $('robot-next').textContent=d.robotSession.error||localizeServerText(d.robotSession.nextAction);
    $('robot-counters').textContent=`TX ${d.robotSession.totalTransmissions} · CQ ${d.robotSession.cqCallsSent}/${d.robotSession.maximumCqCalls} · ${t('cycle')} ${d.robotSession.cqCycleNumber}`;
    $('robot-countdown').textContent=d.robotSession.deadlineUtc?t('until_step',{seconds:Math.max(0,Math.ceil((new Date(d.robotSession.deadlineUtc)-Date.now())/1000))}):'—';
    $('robot-preview').disabled=robotActive||d.health.accessRole!=='Robot';
    $('robot-start').disabled=robotActive||!control||d.health.accessRole!=='Robot';
    $('robot-stop').disabled=!robotActive;
    $('tx-preview').disabled=d.health.accessRole==='Viewer'||robotActive;
    $('tx-send').disabled=!control||txBusy||robotActive;
    if(d.robotSession.currentTransmission&&d.robotSession.currentTransmission.text!==robotTransmissionText){
      robotTransmissionText=d.robotSession.currentTransmission.text;
      showPreview(d.robotSession.currentTransmission);
    }
    if(!d.robotSession.currentTransmission&&robotTransmissionText){completeTx();robotTransmissionText=null;}
    if(timelineEvents.length===0){timelineEvents=d.events||[];renderEvents(timelineEvents);}
  }catch(e){$('message').textContent=t('agent_unavailable',{error:e.message});}
}

async function post(path,body){
  const options={method:'POST',headers:commandHeaders};
  if(body!==undefined){options.headers={...commandHeaders,'Content-Type':'application/json'};options.body=JSON.stringify(body);}
  const response=await fetch(path,options);
  if(!response.ok)throw new Error(await errorText(response));
  return response.json();
}

async function control(path,ok){
  try{await post(path);$('message').textContent=ok;await refresh();}
  catch(e){$('message').textContent=t('operation_failed',{error:e.message});}
}

$('take').addEventListener('click',()=>{
  const occupied=!!dashboard?.status.operatorLease&&!dashboard?.webControl.hasControl;
  return control(occupied?'/api/control/handoff/request':'/api/control/take',t(occupied?'handoff_requested':'control_acquired'));
});
$('release').addEventListener('click',()=>control('/api/control/release',t('control_released')));

async function resolveHandoff(path,ok){
  const requestId=dashboard?.handoff?.requestId;if(!requestId)return;
  try{await post(path,{requestId});$('message').textContent=ok;await refresh();}
  catch(e){$('message').textContent=t('handoff_failed',{error:e.message});}
}
$('approve').addEventListener('click',()=>resolveHandoff('/api/control/handoff/approve',t('handoff_complete')));
$('deny').addEventListener('click',()=>resolveHandoff('/api/control/handoff/deny',t('request_denied')));

$('rx-start').addEventListener('click',async()=>{
  const body={frequencyHz:Number($('rx-frequency').value),mode:$('rx-mode').value,squelchLevel:Number($('rx-squelch').value)};
  try{await post('/api/rx/start',body);$('message').textContent=t('rx_started');await refresh();}
  catch(e){$('message').textContent=t('rx_failed',{error:e.message});}
});
$('rx-stop').addEventListener('click',()=>control('/api/rx/stop',t('rx_restored')));
for(const id of ['rx-frequency','rx-mode'])$(id).addEventListener('input',renderRxDraftState);

$('qso-enable').addEventListener('click',async()=>{
  try{const enabled=!dashboard?.qso.enabled;await post('/api/qso/mode',{enabled});if(!enabled)loadedSuggestionRevision=null;$('message').textContent=t(enabled?'assistant_enabled':'assistant_disabled');await refresh();}
  catch(e){$('message').textContent=t('assistant_failed',{error:e.message});}
});
$('qso-cq').addEventListener('click',async()=>{try{await post('/api/qso/cq');$('message').textContent=t('cq_ready');await refresh();}catch(e){$('message').textContent=t('cq_failed',{error:e.message});}});
$('qso-reset').addEventListener('click',async()=>{try{await post('/api/qso/reset');loadedSuggestionRevision=null;$('message').textContent=t('qso_reset_done');await refresh();}catch(e){$('message').textContent=t('qso_reset_failed',{error:e.message});}});

function robotRequest(confirmation=null){return {frequencyHz:Number($('rx-frequency').value),wordsPerMinute:Number($('tx-wpm').value),rfPowerLevel:Number($('tx-power').value),sessionDurationSeconds:Number($('robot-session').value),initiateCq:$('robot-strategy').value==='cq',maximumCqCalls:Number($('robot-calls').value),quietSeconds:Number($('robot-quiet').value),replyWaitSeconds:Number($('robot-reply').value),cycleListenSeconds:Number($('robot-cycle').value),confirmation};}
async function previewRobot(){return post('/api/robot/preview',robotRequest());}
$('robot-preview').addEventListener('click',async()=>{try{const p=await previewRobot();$('message').textContent=t('robot_preview',{strategy:localRobotStrategy(p),plan:localRobotPlan(p)});}catch(e){$('message').textContent=t('robot_not_ready',{error:e.message});}});
$('robot-start').addEventListener('click',async()=>{try{const p=await previewRobot();const question=t('robot_confirm',{strategy:localRobotStrategy(p),plan:localRobotPlan(p),frequency:p.frequencyHz,wpm:p.wordsPerMinute,power:p.rfPowerLevel,session:p.sessionDurationSeconds});if(!confirm(question)){$('message').textContent=t('robot_arm_cancelled');return;}await post('/api/robot/start',{...robotRequest('QSO_ROBOT_TX_ARM')});$('message').textContent=t('robot_started');await refresh();}catch(e){$('message').textContent=t('robot_start_failed',{error:e.message});}});
$('robot-stop').addEventListener('click',async()=>{try{await post('/api/robot/stop');$('message').textContent=t('robot_stopped');await refresh();}catch(e){$('message').textContent=t('robot_stop_failed',{error:e.message});}});
$('robot-strategy').addEventListener('change',()=>{const own=$('robot-strategy').value==='cq';for(const id of ['robot-calls','robot-quiet','robot-reply','robot-cycle'])$(id).disabled=!own;});
$('robot-strategy').dispatchEvent(new Event('change'));

function txRequest(confirmed=false){return {text:$('tx-text').value,wordsPerMinute:Number($('tx-wpm').value),frequencyHz:Number($('rx-frequency').value),rfPowerLevel:Number($('tx-power').value),confirmed,qsoSuggestionRevision:loadedSuggestionRevision};}
function showPreview(preview){
  pendingTx=preview;
  $('tx-live').classList.remove('active');
  $('tx-done').textContent='';$('tx-current').textContent='';$('tx-pending').textContent=preview.text;
  $('morse-done').textContent='';$('morse-current').textContent='';$('morse-pending').textContent=preview.morse;
  $('tx-progress-bar').style.width='0%';
  $('tx-progress-text').textContent=`RX · 0.0 / ${preview.durationSeconds.toFixed(1)} ${t('seconds_short')}`;
}
async function previewTx(){const preview=await post('/api/tx/preview',txRequest(false));showPreview(preview);return preview;}
$('tx-preview').addEventListener('click',async()=>{try{const p=await previewTx();$('message').textContent=t('tx_preview_ready',{band:p.bandName,seconds:p.durationSeconds.toFixed(1)});}catch(e){$('message').textContent=t('tx_not_ready',{error:e.message});}});

function animateTx(){
  if(!pendingTx)return;
  cancelAnimationFrame(txAnimation);
  const plan=pendingTx;const started=performance.now();$('tx-live').classList.add('active');
  const frame=now=>{
    const elapsed=Math.min(plan.durationSeconds,(now-started)/1000);
    const fraction=plan.durationSeconds?elapsed/plan.durationSeconds:1;
    const ti=Math.min(plan.text.length,Math.floor(plan.text.length*fraction));
    const mi=Math.min(plan.morse.length,Math.floor(plan.morse.length*fraction));
    $('tx-done').textContent=plan.text.slice(0,ti);$('tx-current').textContent=plan.text.slice(ti,ti+1);$('tx-pending').textContent=plan.text.slice(ti+1);
    $('morse-done').textContent=plan.morse.slice(0,mi);$('morse-current').textContent=plan.morse.slice(mi,mi+1);$('morse-pending').textContent=plan.morse.slice(mi+1);
    $('tx-progress-bar').style.width=`${fraction*100}%`;
    $('tx-progress-text').textContent=`TX · ${elapsed.toFixed(1)} / ${plan.durationSeconds.toFixed(1)} ${t('seconds_short')}`;
    if(fraction<1)txAnimation=requestAnimationFrame(frame);else $('tx-progress-text').textContent=t('waiting_cat',{seconds:plan.durationSeconds.toFixed(1)});
  };
  txAnimation=requestAnimationFrame(frame);
}

function completeTx(){
  if(!pendingTx)return;
  cancelAnimationFrame(txAnimation);
  $('tx-live').classList.remove('active');
  $('tx-done').textContent=pendingTx.text;$('tx-current').textContent='';$('tx-pending').textContent='';
  $('morse-done').textContent=pendingTx.morse;$('morse-current').textContent='';$('morse-pending').textContent='';
  $('tx-progress-bar').style.width='100%';$('tx-progress-text').textContent=t('tx_complete');
}

$('tx-send').addEventListener('click',async()=>{
  try{
    const preview=await previewTx();
    const question=t('tx_confirm',{text:preview.text,frequency:preview.frequencyHz,wpm:preview.wordsPerMinute,power:preview.rfPowerLevel,seconds:preview.durationSeconds.toFixed(1)});
    if(!confirm(question)){$('message').textContent=t('tx_cancelled');return;}
    txBusy=true;$('tx-send').disabled=true;$('release').disabled=true;$('rx-start').disabled=true;$('rx-stop').disabled=true;
    $('message').textContent=t('waiting_tx');
    const response=await post('/api/tx/send',{...txRequest(true),text:preview.text});
    completeTx();
    mergeEvent({sequence:`local-${Date.now()}`,timestampUtc:response.completedAtUtc,type:'TX',message:preview.text,decodedText:null,toneFrequencyHz:null,wordsPerMinute:preview.wordsPerMinute});
    $('message').textContent=response.warning||t('tx_result',{count:response.characterCount,adif:response.qsoLogged===true?t('adif_updated'):''});
    await refresh();
  }catch(e){$('tx-live').classList.remove('active');$('message').textContent=t('tx_failed',{error:e.message});await refresh();}
  finally{txBusy=false;await refresh();}
});

$('stop').addEventListener('click',async()=>{
  if(!confirm(t('emergency_confirm')))return;
  try{await post('/api/stop');$('tx-live').classList.remove('active');$('message').textContent=t('stop_accepted');await refresh();}
  catch(e){$('message').textContent=t('stop_failed',{error:e.message});}
});

const eventSource=new EventSource('/api/events');
eventSource.onmessage=event=>{
  const item=JSON.parse(event.data);mergeEvent(item);
  if(item.type==='CwTransmitStarted'&&pendingTx&&(txBusy||dashboard?.robotSession.active))animateTx();
};
eventSource.onerror=()=>{$('message').textContent=t('events_reconnecting');};

$('language').addEventListener('change',event=>setLanguage(event.target.value));
applyLanguage();refresh();setInterval(refresh,2000);
