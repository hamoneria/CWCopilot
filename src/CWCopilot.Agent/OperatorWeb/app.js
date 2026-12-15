import { t, bindPanelLanguage } from "./language.mjs";
import { StationClient, StationHttpError, encodePassword, remainingSeconds, manualSettings, automationSettings, splitText, describeTxMeter, stageText, decisionText, clientLabel } from "./protocol.mjs";
import { StationSound } from "./audio.mjs";
import { configureAiPanel } from "./ai-settings.mjs";
const $ = id => document.getElementById(id);
const monitorOnly=new URLSearchParams(location.search).get("monitor")==="1";
let client, epoch=0, connected=false, health, status, session, settings, handoff, lease, claim;
let busy=false, stopping=false, commandController, streamController, pollTimer, renewTimer;
let receivedAt=0, renderedRevision=-1, renderedControl="", draftKey, draftDirty=false, draftConflict=false, proposed;
const editedParameters = new Set();
let frame, previousSpectrum=[], dirtySpectrum=false, frameSequence=0, drawnSequence=-1;
let lastVisualizationAt=0;
let sound, soundController, soundFreshness, lastAudioAt=0;
function stopSound(message=t("soundOff")){
  soundController?.abort();soundController=null;clearInterval(soundFreshness);const previous=sound;sound=null;
  if(previous)previous.close().catch(()=>{});text("soundState",message);text("listenSound",t("listenToAudio"));
}
const show=(id,value)=>$(id).hidden=!value;
function text(id, value) {
  const element = $(id), next = String(value ?? "");
  if (element.textContent !== next) element.textContent = next;
}
const active=()=>["Starting","Running","Pausing"].includes(session?.runState);
const safe=()=>status?.activity!=="Faulted"&&status?.radio?.connectionState!=="Faulted";
const controls=()=>!monitorOnly&&connected&&!!lease&&["Operator","Robot"].includes(health?.accessRole);
const editable=()=>controls()&&!busy&&!stopping&&!active();
const aiPanel=configureAiPanel(()=>connected?client:null,()=>!monitorOnly&&connected&&["Operator","Robot"].includes(health?.accessRole));
function notice(value){ text("notice",value);show("notice",!!value); }
function applyRadioStatus(value) {
  if (!status || value.revision >= status.revision) status = value;
}
function errorMessage(error,transmit=false){
  if(error?.code==="receive.operator_busy"||error?.code==="operator_lease_unavailable")return t("otherOperatorBusy");
  if(error?.code==="safe_rx_unconfirmed"||error?.code==="radio_not_safe_for_takeover")return t("radioFaultRxUnknown");
  if(error?.code==="radio_not_ready")return t("radioPrepareFailed");
  if(error?.code==="receive_not_ready")return t("receivePrepareFailed");
  if(error?.code==="transmission_unconfirmed")return t("transmitUnknown");
  if(error?.code==="session_contact_stale")return t("ErrorContactStale");
  if(error?.code==="session_contact_changed")return t("ErrorContactChanged");
  if(error?.code==="session_manual_call")return t("ErrorManualCall");
  if(error?.code==="session_edited_reply")return t("ErrorEditedReply");
  if(error?.code==="session_tx_busy")return t("ErrorRobotTxBusy");
  if(error?.code==="session_operator_required")return t("OperatorCallsignRequired");
  if(error?.code==="session_automation_disabled")return t("AutomaticTXIsDisabledOnAgent");
  if(error?.code==="session_audio_output_required")return t("UsbCwSetup");
  if(error?.code==="session_call_excluded")return t("DecisionCorrespondentExcluded");
  if(error?.code==="session_unavailable")return t("sessionUpdateRequired");
  if(error?.code==="invalid_response")return t("invalidStationReply");
  if(error?.code==="browser_origin_rejected")return t("browserAddressDenied");
  if(error?.status===401)return t("credentialsRejected");
  if(error?.status===403)return t("actionDenied");
  if(error?.status===409)return t("stationChanged");
  if(transmit&&(!error?.status||error.status>=500))return t("transmitUnknown");
  if(error?.status===400)return decisionText(error.code,t("stationRejectedAction"));
  return t("stationOffline");
}
function saveLocalDraft(){
  if(!draftKey)return;
  try{if(draftDirty)localStorage.setItem(draftKey,$("draft").value);else localStorage.removeItem(draftKey);}
  catch{notice(t("draftStorageFailed"));}
}
function applySession(value,savedText){
  if(session?.stationProfileId===value.stationProfileId&&value.revision<session.revision)return;
  const newKey=`cwcopilot-draft:${settings?.serverId??location.origin}:${value.stationProfileId}`;
  if(draftKey!==newKey){draftKey=newKey;editedParameters.clear();let stored=null;try{stored=localStorage.getItem(draftKey);}catch{}
    draftDirty=stored!==null;draftConflict=false;$("draft").value=stored??value.draftText??"";renderedRevision=-1;}
  if(savedText!==undefined&&$("draft").value===savedText){draftDirty=false;draftConflict=false;}
  if(draftDirty&&session?.draftText!==value.draftText&&$("draft").value!==value.draftText)draftConflict=true;
  session=value;receivedAt=performance.now();
  syncOperatingParameters(value.automation);
  if(!draftDirty)$("draft").value=value.draftText??"";
  saveLocalDraft();render();
}
function syncOperatingParameters(automation) {
  const frequency = status?.radio?.frequencyHz || automation?.frequencyHz;
  const values = {
    frequency: frequency ?? $("frequency").defaultValue,
    wpm: automation?.wordsPerMinute ?? $("wpm").defaultValue,
    power: automation ? Math.round(automation.rfPowerLevel * 100 / 255) : $("power").defaultValue,
    minutes: automation ? Math.max(1, Math.ceil(automation.sessionDurationSeconds / 60)) : $("minutes").defaultValue,
    initiateCq: automation?.initiateCq ?? false
  };
  for (const [id, value] of Object.entries(values)) {
    const field = $(id);
    const checkbox = field.type === "checkbox";
    if (editedParameters.has(id)) {
      if (checkbox ? field.checked !== value : field.value !== String(value)) continue;
      editedParameters.delete(id);
    }
    if (checkbox) field.checked = value;
    else if (field.value !== String(value)) field.value = value;
  }
}
async function refresh(currentEpoch=epoch){
  if(!client||currentEpoch!==epoch||document.hidden)return;
  try{
    const [nextSession,nextHandoff]=await Promise.all([client.call("session"),client.call("operator/handoff")]);
    if(currentEpoch!==epoch)return;
    const nextStatus=await client.call("status");
    if(currentEpoch!==epoch)return;
    if(status&&(!connected||nextStatus.revision<status.revision)){
      const currentHealth=await client.call("health");
      if(currentEpoch!==epoch)return;
      if(currentHealth.startedAtUtc!==health?.startedAtUtc){
        status=null;session=null;renderedRevision=-1;dropLease(false);
        const currentSettings=await client.call("settings");
        if(currentEpoch!==epoch)return;
        settings=currentSettings;
      }
      health=currentHealth;
    }
    if(settings?.stationProfileId!==nextSession.stationProfileId){const nextSettings=await client.call("settings");if(currentEpoch!==epoch)return;settings=nextSettings;}
    const recovered = !connected;
    applyRadioStatus(nextStatus);handoff=nextHandoff;connected=true;applySession(nextSession);
    if(recovered){notice("");startStream(currentEpoch);}
    if(claim&&handoff?.state==="Approved"){
      const response=await client.call("operator/handoff/claim",{method:"POST",body:{},claim});
      if(currentEpoch!==epoch)return;
      claim=null;
      if(response.lease){setLease(response.lease);if(!stopping&&!busy)notice(t("handoffApproved"));}
      else if(!stopping&&!busy)notice(response.state==="Denied"?t("handoffDenied"):t("handoffExpired"));
    } else if(claim&&(!handoff||["Denied","Expired","Claimed"].includes(handoff.state))){
      claim=null;
      if(!stopping&&!busy)notice(handoff?.state==="Denied"?t("handoffDenied"):t("handoffExpired"));
    }
    render();
  }catch(error){if(currentEpoch!==epoch)return;connected=false;streamController?.abort();dropLease(true);render();notice(errorMessage(error));}
  finally{if(currentEpoch===epoch)pollTimer=setTimeout(()=>refresh(currentEpoch),750);}
}
function startStream(currentEpoch){
  streamController?.abort();streamController=new AbortController();
  const signal=streamController.signal;
  client.events(event=>{
    if(currentEpoch!==epoch)return;
    if(event.audioVisualization&&connected&&status?.audio?.isMonitoring){frame=event.audioVisualization;lastVisualizationAt=performance.now();dirtySpectrum=true;frameSequence++;text("level",`${frame.rmsDbfs.toFixed(1)} dBFS`);$("meter").value=frame.rmsDbfs;}
    if(event.cwReception){const p=event.cwReception.signals.find(x=>x.isSelected);
      text("preview",p?.text||t("waitingForSignalText"));text("morse",p?.morse||"");text("quality",p?t("signalConfidence", Math.round(p.toneFrequencyHz), Math.round(p.confidence*100)):"");}
    if(event.uncertainCw){text("uncertain",t("uncertainReception", event.uncertainCw.text));show("uncertain",true);}
    if(event.type==="CwDecoded"&&event.decodedCw?.confidence>=.65)show("uncertain",false);
  },signal).catch(()=>{}).finally(()=>{
    if(currentEpoch===epoch&&!signal.aborted&&!document.hidden)setTimeout(()=>{if(currentEpoch===epoch&&connected&&!signal.aborted)startStream(currentEpoch);},1500);
  });
}
async function connect(){
  const currentEpoch=++epoch;
  connected=false;clearTimeout(pollTimer);streamController?.abort();dropLease(true);stopSound();render();
  notice(t("connectingToStation"));
  try{
    const [nextHealth,nextSettings]=await Promise.all([client.call("health"),client.call("settings")]);
    if(currentEpoch!==epoch)return;
    if(nextHealth.protocolVersion!=="1.0"||!nextHealth.capabilities?.includes("station-session"))throw new StationHttpError(400,"session_unavailable");
    health=nextHealth;settings=nextSettings;session=null;status=null;renderedRevision=-1;
    show("login",false);show("workspace",true);notice("");
    await refresh(currentEpoch);if(currentEpoch===epoch&&connected&&location.hash==='#ai')aiPanel.open();
  }catch(error){if(currentEpoch===epoch){connected=false;render();notice(errorMessage(error));}}
}
function dropLease(release){
  const previous=lease;lease=null;claim=null;clearTimeout(renewTimer);
  if(release&&previous&&client)client.call("operator/lease",{method:"DELETE",lease:previous,timeout:5000}).catch(()=>{});
}
function setLease(value){lease=value.leaseToken;clearTimeout(renewTimer);const currentEpoch=epoch;
  const renew=async()=>{try{await client.call("operator/lease/renew",{method:"POST",body:{requestedDurationSeconds:30},lease});
    if(currentEpoch===epoch&&lease)renewTimer=setTimeout(renew,10000);
  }catch{if(currentEpoch===epoch){dropLease(false);render();notice(t("controlLost"));}}};
  renewTimer=setTimeout(renew,10000);render();
}
async function command(action,{transmit=false}={}){
  if(busy||stopping||!connected)return;
  const currentEpoch=epoch, controller=new AbortController();commandController=controller;busy=true;notice("");render();
  try{await action(controller.signal);}
  catch(error){if(currentEpoch===epoch&&!controller.signal.aborted)notice(errorMessage(error,transmit));}
  finally{if(currentEpoch===epoch&&commandController===controller){busy=false;commandController=null;render();}}
}
async function updateSession(change,signal){
  const result=await client.call("session",{method:"PUT",lease,body:{expectedRevision:session.revision,mode:session.mode,...change},signal});
  if(signal?.aborted)return;
  applySession(result,change.draftText);
}
async function stop(){
  if(!client||stopping)return;
  stopping=true;commandController?.abort();commandController=null;busy=false;render();const currentEpoch=epoch;
  try{const result=await client.call("control/stop",{method:"POST",body:{}});
    if(currentEpoch===epoch)notice(result.accepted?t("stopConfirmed"):t("stopRejected"));
  }catch{if(currentEpoch===epoch)notice(t("stopUnknown"));}
  finally{if(currentEpoch===epoch){stopping=false;render();}}
}
function confirm(kind,title,detail,value){proposed={kind,revision:session?.revision,...value};text("confirmTitle",title);text("confirmDetail",detail);show("confirmStale",false);$("confirmAction").disabled=false;$("confirmation").showModal();}
function parameters(robot){
  const frequency = Number($("frequency").value), speed = Number($("wpm").value), power = Number($("power").value);
  return robot ? automationSettings(session?.automation,frequency,speed,power,Number($("minutes").value),$("initiateCq").checked)
    : manualSettings(frequency,speed,power);
}
function renderTxMeter(radio) {
  const meter = describeTxMeter(connected ? status?.txMeter : null, document.documentElement.lang);
  const current = connected && !radio?.isTransmitting && radio?.connectionState === "Connected" && radio.splitMode;
  show("radioSplit", !!current);
  text("radioSplit", current ? splitText(current) : "");
  $("radioSplit").className = current === "Simplex" ? "hint" : "offset";
  show("txMeter", !!meter);
  if (!meter) return;
  $("txMeter").className = meter.warning ? "meter warning" : "meter";
  $("txMeter").title = t("MeterHelp");
  text("txMeterTitle", meter.title);
  text("txValues", meter.values);
  text("txTime", meter.time);
  text("txSamples", meter.samples);
  text("txSplit", meter.split);
}
function render(){
  aiPanel.refresh();
  text("connection",connected?t("connectedToStation"):t("disconnected"));text("ownership",lease?t("youHaveControl"):t("observing"));
  $("stop").disabled=monitorOnly||!client||stopping||health?.accessRole==="Monitor";text("stop",stopping?"STOP…":"STOP");
  if(!settings)return;
  text("stationName",settings.stationProfileName||t("myStation"));text("training",settings.isTraining?t("trainingBand"):"");
  text("stationState",lease?t("youHaveControl"):claim?t("handoffPending"):status?.operatorLease?t("observingOperator", clientLabel(status.operatorLease.clientName)):t("observingAvailable"));
  const canTake=!monitorOnly&&connected&&["Operator","Robot"].includes(health?.accessRole);
  show("take",!lease&&!status?.operatorLease&&canTake);show("release",!!lease);show("requestControl",!lease&&!!status?.operatorLease&&canTake);
  $("take").disabled=busy||!!claim||!safe();$("release").disabled=busy;$("requestControl").disabled=busy||!!claim;
  text("requestControl",claim?t("requestSent"):t("requestControl"));show("reconnect",!connected);
  show("handoff",!!lease&&handoff?.state==="Pending");text("handoffText",handoff?t("operatorRequestsControl", clientLabel(handoff.requesterClientName)):"");
  const radio=status?.radio,monitoring=status?.audio?.isMonitoring;
  renderTxMeter(radio);
  text("radioFrequency",connected&&radio?.frequencyHz?t("radioFrequency", (radio.frequencyHz/1e6).toFixed(6)):"—");
  text("radioState",!connected?t("unknownState"):!safe()?t("radioFaultRxUnknown"):radio?.isTransmitting?t("transmittingNow"):monitoring?t("receivingNow"):t("receiveOff"));
  text("audioState",!connected?t("unknownState"):radio?.isTransmitting?t("localTxDecoderPaused"):monitoring?t("receiveActive"):t("receiveOff"));
  if(!connected||!monitoring||(frame&&performance.now()-lastVisualizationAt>3000)){
    if(frame){frame=null;previousSpectrum=[];dirtySpectrum=false;for(const id of ['spectrum','waterfall']){const c=$(id);c.getContext('2d').clearRect(0,0,c.width,c.height);}}
    text('level','—');$('meter').value=-100;text('preview',connected&&!monitoring?t("receiveOff"):t("noFreshData"));text('morse','');text('quality','');show("uncertain",false);
  }
  $("listenSound").disabled=!connected||!monitoring;
  if(sound&&(!connected||!monitoring))stopSound(t("audioStopped"));
  const maySetReceiver=canTake&&!active()&&!radio?.isTransmitting&&safe()&&(!!lease||!status?.operatorLease);
  $("frequency").disabled=!maySetReceiver||busy||stopping;
  $("receive").disabled=$("frequency").disabled;
  text("receiveHint",!connected?t("noFreshData"):radio?.isTransmitting?t("localTxDecoderPaused"):monitorOnly||health?.accessRole==="Monitor"||(!lease&&status?.operatorLease)
    ? monitoring?t("observeLiveAudioHint"):t("observerReceiveOffHint") : t("listenWithoutControlHint"));
  text("receive",monitoring?t("configureReceive"):t("startReceive"));
  $("mode").disabled=(!controls()&&!(canTake&&active()))||busy; if(session)$("mode").value=session.mode;
  const robot=["QsoRobot","AiRobot"].includes(session?.mode);
  text("modeHint",robot?t("automationOnServer"):session?.mode==="SemiAutomatic"?t("editSuggestedReply"):t("enterTextToSend"));
  show("aiUsage",session?.mode==="AiRobot"&&session?.aiRequestsRemaining!==null&&session?.aiRequestsRemaining!==undefined);
  text("aiUsage",t("aiRequestsRemaining", session?.aiConversationStyle==="formal"?t("formalQsoLocal"):session?.aiConversationStyle==="custom"?t("customConversation"):t("freeConversation"), session?.aiRequestsUsed??0, session?.aiRequestsRemaining??"—"));
  show("running",active());show("robotOptions",robot);show("send",!robot);show("manualSendHint",!robot);show("start",robot);
  ["prepare","reset","saveDraft"].forEach(id=>$(id).disabled=!editable());$("draft").readOnly=!editable()||robot;
  show("draftActions",draftDirty);text("draftState",draftConflict?t("draftConflict"):draftDirty?t("draftOnlyInTab"):t("replySavedToStation"));
  ["wpm","power","minutes","initiateCq"].forEach(id=>$(id).disabled=!editable());
  let valid=true;try{parameters(robot);}catch{valid=false;}
  $("send").disabled=!editable()||!safe()||!valid||!$("draft").value.trim()||radio?.isTransmitting;
  $("start").disabled=!editable()||!safe()||!valid||health?.accessRole!=="Robot";
  ["pause","pauseAfter"].forEach(id=>$(id).disabled=!canTake||busy);
  $("loadLogbook").disabled=!connected||busy;
  if(!session)return;
  const idleReceiverOff=connected&&!monitoring&&session.runState==="Idle"&&!session.draftText&&!session.remoteCallsign&&!session.transmitText&&!session.history.length;
  text("qsoTitle",session.remoteCallsign?t("qsoWith", session.remoteCallsign):t("qsoProgress"));text("stage",!connected?t("unknownState"):idleReceiverOff?t("receiveOff"):stageText(session));
  text("completion",session.logged?t("qsoLogged"):session.phase==="Completed"?t("qsoAwaitingLog"):"");
  text("sessionError",session.errorCode==="transmission_interrupted"?t("transmissionUnconfirmed"):session.errorCode==="ai_request_limit_reached"?t("aiRequestLimitReached"):session.errorCode?decisionText(session.errorCode,t("sessionFaultNoAutoResume")):"");show("sessionError",!!session.errorCode);
  show("recover",editable()&&["session_file_invalid","session_corrupt","session_save_failed","session_event_overflow"].includes(session.errorCode));
  const controlKey=`${!!lease}:${editable()}:${connected}:${!!monitoring}`;
  if(renderedRevision!==session.revision||renderedControl!==controlKey){renderedRevision=session.revision;renderedControl=controlKey;renderTimeline();}
  if(proposed&&$("confirmation").open){const stale=proposed.revision!==session.revision;show("confirmStale",stale);$("confirmAction").disabled=stale||busy;}
}
function renderTimeline(){
  const container=$("timeline"), nearEnd=container.scrollHeight-container.scrollTop-container.clientHeight<60;
  container.replaceChildren();
  const add=(label,message,kind,replySequence)=>{const item=document.createElement("li");item.className=kind;
    const title=document.createElement("small");title.textContent=label;const body=document.createElement("p");body.textContent=message;item.append(title,body);
    if(replySequence!==undefined&&editable()&&session.mode==="SemiAutomatic"){const button=document.createElement("button");button.textContent=t("continueQsoAction");
      button.onclick=()=>command(signal=>updateSession({selectedReceiveSequence:replySequence},signal));item.append(button);}
    container.append(item);};
  session.history.slice(-100).forEach(x=>add(x.confirmed?(x.isReceived?t("receivedConfirmed"):t("transmittedRxConfirmed")):t("transmissionUnconfirmed"),x.text,x.confirmed?"past":"current",x.isReceived?x.sequence:undefined));
  if(session.transmitText)add(t("transmittingNowLabel"),session.transmitText,"current");
  else if(session.draftText&&session.stage==="ready_to_send")add(t("replyReadyToSend"),session.draftText,"current");
  session.expectations.forEach(x=>add(x.isReceived?t("expectedRxText"):t("nextTxText"),x.text,"expected"));
  if(!container.children.length)add(!connected?t("unknownState"):status?.audio?.isMonitoring?t("listeningOnAir"):t("receiveOff"),t("noConfirmedQsoMessages"),"past");
  if(nearEnd)container.scrollTop=container.scrollHeight;
  const decisions=$("decisionList");decisions.replaceChildren();for(const decision of (session.decisions??[]).slice(-20).reverse()){
    const p=document.createElement("p");p.textContent=[decision.callsign,decisionText(decision.code)].filter(Boolean).join(" · ");decisions.append(p);}
}
$("connectForm").onsubmit=event=>{event.preventDefault();if(location.protocol==="http:"&&!$("trustedHttp").checked){notice(t("confirmTrustedHttpNetwork"));return;}
  const mode=$("authMode").value,secret=$("secret").value;if(mode!=="Trusted"&&!secret){notice(t("enterStationCredential"));return;}
  client=new StationClient(mode==="Password"?encodePassword(secret):mode==="Token"?secret.trim():"");$("secret").value="";connect();};
$("authMode").onchange=()=>show("secretLabel",$("authMode").value!=="Trusted");show("httpNotice",location.protocol==="http:");
$("stop").onclick=stop;$("reconnect").onclick=connect;
$("listenSound").onclick=async()=>{
  if(sound){stopSound();return;}
  try{
    const currentEpoch=epoch,context=new AudioContext();await context.resume();
    if(currentEpoch!==epoch||!connected||!status?.audio?.isMonitoring){await context.close();return;}
    sound=new StationSound(context);sound.volume=Number($("volume").value)/100;
    text("listenSound",t("muteStationAudio"));text("soundState",t("connectingStationAudio"));lastAudioAt=performance.now();
    const controller=new AbortController();soundController=controller;
    soundFreshness=setInterval(()=>{if(sound&&performance.now()-lastAudioAt>2000){sound.reset();text("soundState",t("noFreshStationAudio"));}},1000);
    client.audio(frame=>{if(controller.signal.aborted||!sound||!status?.audio?.isMonitoring)return;lastAudioAt=performance.now();sound.push(frame);text("soundState",t("stationAudioGaps", sound.dropped));},controller.signal)
      .then(()=>{if(!controller.signal.aborted)stopSound(t("stationAudioStreamClosed"));})
      .catch(()=>{if(!controller.signal.aborted)stopSound(t("stationAudioUnavailable"));});
  }catch{stopSound(t("browserAudioStartFailed"));}
};
$("volume").oninput=()=>{text("volumeValue",`${$("volume").value}%`);if(sound)sound.volume=Number($("volume").value)/100;};
$("logout").onclick=()=>{aiPanel.clear();stopSound();epoch++;clearTimeout(pollTimer);streamController?.abort();commandController?.abort();dropLease(true);client=null;connected=false;busy=false;session=null;settings=null;show("workspace",false);show("login",true);notice("");render();};
$("take").onclick=()=>command(async signal=>{const value=await client.call("operator/lease",{method:"POST",body:{clientName:"CWCopilot Browser",requestedDurationSeconds:30},signal});setLease(value);renderedRevision=-1;render();});
$("release").onclick=()=>command(async signal=>{await client.call("operator/lease",{method:"DELETE",lease,signal});dropLease(false);renderedRevision=-1;});
$("requestControl").onclick=()=>command(async signal=>{const ticket=await client.call("operator/handoff",{method:"POST",body:{clientName:"CWCopilot Browser",requestedDurationSeconds:120},signal});claim=ticket.claimToken;handoff=ticket.handoff;});
$("approve").onclick=()=>confirm("handoff",t("confirmControlHandoff"),t("controlHandoffStopsTx"));
$("deny").onclick=()=>command(async signal=>{handoff=await client.call("operator/handoff/deny",{method:"POST",lease,body:{requestId:handoff.requestId},signal});});
$("receive").onclick=()=>command(async signal=>{const frequencyHz=Number($("frequency").value);if(!Number.isSafeInteger(frequencyHz)||frequencyHz<=0)throw Error("invalid_frequency");
  const body={frequencyHz,mode:"Cw",filter:1,squelchLevel:0};
  if(!lease)applyRadioStatus(await client.call("radio/receive/start",{method:"POST",body,signal}));
  else{await client.call("radio/connect",{method:"POST",body:{},lease,signal});await client.call("radio/receive/configure",{method:"POST",body,lease,signal});applyRadioStatus(await client.call("audio/monitor/start",{method:"POST",body:{},lease,signal}));}});
$("mode").onchange=()=>{const mode=$("mode").value;command(async signal=>{
  if(active()){
    applySession(await client.call("session/pause",{method:"POST",body:{afterCurrentQso:false},signal}));
    const deadline=performance.now()+75000;
    while(active()){
      if(signal.aborted)throw new DOMException("aborted","AbortError");
      if(performance.now()>deadline)throw Error("pause_timeout");
      await new Promise(resolve=>setTimeout(resolve,500));applySession(await client.call("session",{signal}));
    }
    setLease(await client.call("operator/lease",{method:"POST",body:{clientName:"CWCopilot Browser",requestedDurationSeconds:30},signal}));
  }
  await updateSession({mode},signal);
});};
$("prepare").onclick=()=>command(signal=>updateSession({prepareCq:true},signal));
$("reset").onclick=()=>confirm("reset",t("confirmResetQso"),t("resetKeepsLogbook"));
$("draft").oninput=()=>{draftDirty=$("draft").value!==session?.draftText;draftConflict=false;saveLocalDraft();render();};
$("saveDraft").onclick=()=>command(signal=>updateSession({draftText:$("draft").value},signal));
$("discardDraft").onclick=()=>{draftDirty=false;draftConflict=false;$("draft").value=session?.draftText??"";saveLocalDraft();render();};
["frequency","wpm","power","minutes","initiateCq"].forEach(id=>$(id).oninput=()=>{editedParameters.add(id);render();});
$("send").onclick=()=>{
  if ($("send").disabled || !editable() || !["Manual","SemiAutomatic"].includes(session?.mode)) return;
  const text = $("draft").value, options = parameters(false), owner = lease;
  const { stationProfileId, mode } = session;
  return command(async signal=>{
    if (session.draftText !== text) await updateSession({draftText:text},signal);
    if (signal.aborted) return;
    if (!connected || lease !== owner || session?.stationProfileId !== stationProfileId ||
        session.mode !== mode || active() || session.draftText !== text) {
      notice(t("stationChanged"));
      return;
    }
    const sent = await client.sendManualCw({
      text, wordsPerMinute:options.wordsPerMinute, frequencyHz:options.frequencyHz,
      rfPowerLevel:options.rfPowerLevel, confirmation:"CW_SEND_AUTHORIZED", stationOwnsQsoLogging:true
    },owner,signal);
    if (signal.aborted) return;
    const audioWarning = sent.receptionReady === false ? t("sentWithoutReplyAudio") : "";
    if (audioWarning) notice(audioWarning);
    try {
      const completedSession = await client.call("session",{signal});
      const latestStatus = await client.call("status",{signal});
      if (signal.aborted) return;
      applyRadioStatus(latestStatus);
      applySession(completedSession);
    } catch {
      if (!signal.aborted) { connected=false; render(); notice(audioWarning || t("txConfirmedRefreshPending")); }
    }
  },{transmit:true});
};
$("start").onclick=()=>{const options=parameters(true);confirm("start",t("confirmStartAutomation"),t("automationTransmitAuthorization", options.sessionDurationSeconds/60),{options});};
$("pause").onclick=()=>command(async signal=>applySession(await client.call("session/pause",{method:"POST",body:{afterCurrentQso:false},signal})));
$("pauseAfter").onclick=()=>command(async signal=>applySession(await client.call("session/pause",{method:"POST",body:{afterCurrentQso:true},signal})));
$("recover").onclick=()=>confirm("recover",t("confirmRestoreSession"),t("restoreResetsDamagedSession"));
$("confirmation").addEventListener("close",()=>{const request=proposed;proposed=null;if($("confirmation").returnValue!=="confirm"||!request||request.revision!==session?.revision)return;
  command(async signal=>{
    if(request.kind==="reset")await updateSession({resetQso:true},signal);
    if(request.kind==="recover")applySession(await client.call("session/recover",{method:"POST",lease,body:{expectedRevision:request.revision},signal}));
    if(request.kind==="handoff"){await client.call("operator/handoff/approve",{method:"POST",lease,body:{requestId:handoff.requestId},signal});dropLease(false);}
    if(request.kind==="start"){const started=await client.call("session/start",{method:"POST",lease,body:{expectedRevision:request.revision,mode:session.mode,settings:request.options,confirmAutomaticTransmit:true},signal});dropLease(false);applySession(started);}
  },{transmit:request.kind==="start"});
});
$("loadLogbook").onclick=()=>command(async signal=>{const log=await client.call("logbook?limit=100",{signal});text("logCount",t("logbookRecentCount", log.totalCount));
  const table=document.createElement("table"),head=document.createElement("tr");[t("callsignColumn"),t("utcDateColumn"),t("megahertzUnit"),"RST TX / RX"].forEach(label=>{const th=document.createElement("th");th.textContent=label;head.append(th);});table.append(head);
  for(const entry of log.entries){const row=document.createElement("tr");[entry.callsign,entry.startedAtUtc,entry.frequencyMegahertz??"—",`${entry.rstSent??"—"} / ${entry.rstReceived??"—"}`].forEach(value=>{const td=document.createElement("td");td.textContent=String(value);row.append(td);});table.append(row);}$("logEntries").replaceChildren(table);});
function relinquishForBackground(){epoch++;dropLease(true);stopSound();streamController?.abort();clearTimeout(pollTimer);commandController?.abort();busy=false;connected=false;render();}
document.addEventListener("visibilitychange",()=>{if(document.hidden)relinquishForBackground();else if(client)connect();});
window.addEventListener("pagehide",()=>{if(lease&&client)fetch("/api/v1/operator/lease",{method:"DELETE",headers:client.headers(lease),keepalive:true,credentials:"omit"}).catch(()=>{});});
function draw(){
  if(!document.hidden&&frame&&dirtySpectrum){
    const canvas=$("spectrum"),waterfall=$("waterfall"),width=Math.max(1,Math.min(1400,Math.floor(canvas.clientWidth))),height=78;
    if(canvas.width!==width){canvas.width=width;canvas.height=height;waterfall.width=width;waterfall.height=128;previousSpectrum=[];}
    const ctx=canvas.getContext("2d"),values=frame.spectrumDbfs.slice(0,1024);ctx.clearRect(0,0,width,height);ctx.strokeStyle="#67e8d7";ctx.lineWidth=1.5;ctx.beginPath();
    let moving=false;values.forEach((value,i)=>{const target=Math.max(0,Math.min(1,(value+100)/100));const old=previousSpectrum[i]??target;const v=old+(target-old)*.35;previousSpectrum[i]=v;if(Math.abs(target-v)>.001)moving=true;const x=i*width/Math.max(1,values.length-1),y=height*(1-v);if(i)ctx.lineTo(x,y);else ctx.moveTo(x,y);});ctx.stroke();dirtySpectrum=moving;
    if(drawnSequence!==frameSequence){drawnSequence=frameSequence;const wc=waterfall.getContext("2d");wc.drawImage(waterfall,0,0,width,127,0,1,width,127);const line=wc.createImageData(width,1);
      for(let x=0;x<width;x++){const value=values[Math.floor(x/width*values.length)]??-100,n=Math.max(0,Math.min(1,(value+95)/65));line.data[x*4]=Math.round(20+n*210);line.data[x*4+1]=Math.round(30+n*215);line.data[x*4+2]=Math.round(50+n*120);line.data[x*4+3]=255;}wc.putImageData(line,0,0);}
  }
  const seconds=remainingSeconds(session,receivedAt,performance.now());text("countdown",connected&&seconds!==null?t("nextStepCountdown", seconds):"");requestAnimationFrame(draw);
}
bindPanelLanguage(() => { renderedRevision = -1; renderedControl = ""; render(); });
requestAnimationFrame(draw);
