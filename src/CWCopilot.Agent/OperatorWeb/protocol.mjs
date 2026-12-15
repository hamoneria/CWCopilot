import { t } from "./language.mjs";
import { catalog } from "./catalog.mjs";
// Браузер не исполняет QSO: он отображает серверный снимок и отправляет однократные команды.
export const API = "/api/v1/";
export class StationHttpError extends Error {
  constructor(status, code) { super(`Station request failed (${status})`); this.status = status; this.code = code; }
}
export class StationClient {
  constructor(token = "", instance = globalThis.crypto?.randomUUID?.() ?? `browser-${Date.now()}-${Math.random()}`) {
    this.token = token; this.instance = instance;
  }
  headers(lease) {
    const headers = { "X-CWCopilot-Client-Instance": this.instance, "X-CWCopilot-Browser": "1" };
    if (this.token) headers["X-CWCopilot-Access-Token"] = this.token;
    if (lease) headers["X-CWCopilot-Operator-Lease"] = lease;
    return headers;
  }
  async call(path, { method = "GET", body, lease, claim, timeout = 15000, signal } = {}) {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), timeout);
    const cancel = () => controller.abort();
    signal?.addEventListener("abort", cancel, { once: true });
    if (signal?.aborted) controller.abort();
    const headers = this.headers(lease);
    if (body !== undefined) headers["Content-Type"] = "application/json";
    if (claim) headers["X-CWCopilot-Handoff-Claim"] = claim;
    try {
      const response = await fetch(API + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body),
        signal: controller.signal, redirect: "error", cache: "no-store", credentials: "omit" });
      const text = await response.text();
      let value;
      try { value = text ? JSON.parse(text) : null; } catch { throw new StationHttpError(response.status, "invalid_response"); }
      if (!response.ok) throw new StationHttpError(response.status, value?.code);
      return value;
    } finally { clearTimeout(timer); signal?.removeEventListener("abort", cancel); }
  }
  async events(onEvent, signal) {
    const response = await fetch(API + "events?features=live-cw", { headers: this.headers(), signal,
      redirect: "error", cache: "no-store", credentials: "omit" });
    if (!response.ok) throw new StationHttpError(response.status);
    const reader = response.body.getReader(), decoder = new TextDecoder();
    let pending = "";
    try {
      while (!signal.aborted) {
        const { value, done } = await reader.read(); if (done) break;
        pending = (pending + decoder.decode(value, { stream: true })).replaceAll("\r\n", "\n");
        if (pending.length > 1024 * 1024) throw new Error("Event buffer exceeded limit");
        let end;
        while ((end = pending.indexOf("\n\n")) >= 0) {
          const data = pending.slice(0, end).split("\n").filter(x => x.startsWith("data:")).map(x => x.slice(5).trimStart()).join("\n");
          pending = pending.slice(end + 2);
          if (data) onEvent(JSON.parse(data));
        }
      }
    } finally { await reader.cancel().catch(() => {}); reader.releaseLock(); }
  }
  async sendManualCw(body, lease, signal) {
    let status;
    const unsafe = value => value?.radio?.isTransmitting || value?.radio?.connectionState === "Faulted" ||
      ["Faulted", "Stopping", "Transmitting"].includes(value?.activity);
    try {
      status = await this.call("status", { signal });
      if (!unsafe(status) && status?.radio?.connectionState === "Disconnected") {
        status = await this.call("radio/connect", { method: "POST", body: {}, lease, signal });
      }
    } catch (error) {
      if (signal?.aborted || error?.status === 401 || error?.status === 403) throw error;
      throw new StationHttpError(409, "radio_not_ready");
    }
    if (status?.radio?.connectionState !== "Connected" || unsafe(status)) {
      throw new StationHttpError(409, "radio_not_ready");
    }
    const sent = await this.call("radio/cw/send", { method: "POST", lease, signal, timeout: 60000, body });
    if (!sent?.accepted || !sent.radioStateRestored) throw new StationHttpError(409, "transmission_unconfirmed");
    return sent;
  }
  async audio(onFrame,signal){
    const response=await fetch(API+"audio/stream",{headers:this.headers(),signal,redirect:"error",cache:"no-store",credentials:"omit"});
    if(!response.ok)throw new StationHttpError(response.status);
    const reader=response.body.getReader(),decoder=new TextDecoder();let pending="";
    try{while(!signal.aborted){const {value,done}=await reader.read();if(done)break;pending+=decoder.decode(value,{stream:true});
      if(pending.length>256000)throw Error("audio_format");let end;
      while((end=pending.indexOf("\n"))>=0){const line=pending.slice(0,end);pending=pending.slice(end+1);if(line.length>128000)throw Error("audio_format");if(line.trim())onFrame(JSON.parse(line));}
    }}finally{await reader.cancel().catch(()=>{});reader.releaseLock();}
  }
}
export function remainingSeconds(session, receivedAt, now) {
  const end = Date.parse(session?.deadlineUtc), server = Date.parse(session?.serverTimeUtc);
  if (!Number.isFinite(end) || !Number.isFinite(server)) return null;
  return Math.max(0, Math.ceil((end - server - Math.max(0, now - receivedAt)) / 1000));
}
export function splitText(mode) {
  switch (mode) {
    case "Simplex": return t("MeterSplitOff");
    case "Split": return t("MeterOffset", "SPLIT");
    case "DupMinus": return t("MeterOffset", "DUP-");
    case "DupPlus": return t("MeterOffset", "DUP+");
    default: return t("MeterSplitUnknown");
  }
}
export function describeTxMeter(meter, language) {
  if (!meter) return null;
  const { poPercent: po, swr, splitMode, vfoHz, poSamples, swrSamples } = meter;
  const date = new Date(meter.observedAtUtc);
  const number = n => n.toLocaleString(language, { maximumFractionDigits: 2 });
  const time = Number.isFinite(date.getTime()) ? date.toISOString().slice(11,19) + " UTC" : "-";
  const powerValid = poSamples > 0 && Number.isFinite(po) && po >= 0;
  const swrValid = powerValid && po > 0 && swrSamples > 0 && Number.isFinite(swr) && swr >= 1;
  return {
    title: meter.isActive ? t("MeterActive") : t("MeterLast"),
    values: !powerValid ? t("MeterNoData") : po === 0 ? t("MeterZero") :
      t("MeterValues", po >= 100 ? "≥100%" : "≈" + number(po) + "%",
        !swrValid ? "-" : swr >= 3 ? "≥3" : "≈" + swr.toLocaleString(language, {minimumFractionDigits:1, maximumFractionDigits:2})),
    time: time + " · VFO " + t("radioFrequency", (vfoHz/1e6).toFixed(6)),
    samples: t("MeterSamples", poSamples, swrSamples),
    split: splitText(splitMode),
    warning: !swrValid || swr >= 3 || splitMode !== "Simplex"
  };
}
export function manualSettings(frequencyHz, wordsPerMinute, percent) {
  if (!Number.isSafeInteger(frequencyHz) || frequencyHz <= 0 || !Number.isInteger(wordsPerMinute) || wordsPerMinute < 6 || wordsPerMinute > 48 ||
    !Number.isFinite(percent) || percent < 0 || percent > 100) throw new Error("invalid_settings");
  return { frequencyHz, wordsPerMinute, rfPowerLevel: Math.round(percent * 255 / 100) };
}
export function automationSettings(previous, frequencyHz, wordsPerMinute, percent, minutes, initiateCq) {
  if (!Number.isInteger(minutes) || minutes < 1 || minutes > 480) throw new Error("invalid_settings");
  return { ...previous, ...manualSettings(frequencyHz, wordsPerMinute, percent), sessionDurationSeconds: minutes * 60, initiateCq };
}
export function clientLabel(name) {
  const match = /^(.+)( · [\dA-Fa-f]{6})$/.exec(name);
  if (match) {
    if (catalog.OwnerRemote.includes(match[1])) return t("OwnerRemote") + match[2];
    if (catalog.OwnerAtStation.includes(match[1]) || match[1] === "CWCopilot Desktop") return t("OwnerAtStation") + match[2];
  }
  if (name === catalog.OwnerAutomation[0]) return t("OwnerAutomation");
  switch (name) {
    case "CWCopilot Browser": return t("OwnerBrowser");
    case "CWCopilot Desktop Settings": return t("OwnerSettings");
    case "CWCopilot Desktop": return t("OwnerAtStation");
    case "CWCopilot AI-robot": return t("OwnerAiRobot");
    case "CWCopilot QSO-robot": return t("OwnerQsoRobot");
    default: return name;
  }
}

export function decisionText(code, fallback = t("DecisionUnknown")) {
  switch (code) {
    case "schedule_no_window": case "schedule_finished": return t("DecisionScheduleNoWindow");
    case "schedule_waiting": return t("DecisionScheduleWaiting");
    case "schedule_window_open": return t("DecisionScheduleWindowOpen");
    case "schedule_window_closed": return t("DecisionScheduleWindowClosed");
    case "schedule_tx_deferred": return t("DecisionScheduleTxDeferred");
    case "outside_time_window": return t("DecisionOutsideTimeWindow");
    case "correspondent_excluded": return t("DecisionCorrespondentExcluded");
    case "repeat_qso_skipped": case "worked_before_skipped": return t("DecisionRepeatQsoSkipped");
    case "correspondent_selected": return t("DecisionCorrespondentSelected");
    case "tx_confirmed": return t("DecisionTxConfirmed");
    case "ai_tx_confirmed": return t("DecisionAiTxConfirmed");
    case "tx_rejected": return t("DecisionTxRejected");
    case "ai_decision": return t("DecisionAiDecision");
    case "stop_requested": case "stopped": return t("DecisionStopRequested");
    case "mode_handoff": return t("DecisionModeHandoff");
    case "operator_lock": case "agent_capability_lock": return t("DecisionOperatorLock");
    case "operator_profile_missing": return t("DecisionOperatorProfileMissing");
    case "radio_not_ready": return t("DecisionRadioNotReady");
    case "receive_pipeline_unhealthy": case "audio_resume_failed": return t("DecisionReceivePipelineUnhealthy");
    case "frequency_outside_cw_segment": return t("DecisionFrequencyOutsideCwSegment");
    case "rf_power_limit": return t("DecisionRfPowerLimit");
    case "message_length_limit": case "body_too_long": case "message_too_long": return t("DecisionMessageLengthLimit");
    case "message_duration_limit": case "duration_too_long": return t("DecisionMessageDurationLimit");
    case "attempt_limit": case "transmission_limit_reached": return t("DecisionAttemptLimit");
    case "message_limit_reached": return t("DecisionMessageLimitReached");
    case "session_timeout": return t("DecisionSessionTimeout");
    case "empty_reply": return t("DecisionEmptyReply");
    case "ai_request_started": return t("DecisionAiRequestStarted");
    case "ai_request_retry": return t("DecisionAiRequestRetry");
    case "ai_request_limit_reached": return t("DecisionAiRequestLimitReached");
    case "authentication_failed": return t("DecisionAuthenticationFailed");
    case "endpoint_not_found": return t("DecisionEndpointNotFound");
    case "rate_limited": return t("DecisionRateLimited");
    case "provider_timeout": case "request_timeout": return t("DecisionProviderTimeout");
    case "network_failure": case "provider_unavailable": return t("DecisionNetworkFailure");
    case "provider_rejected_request": case "provider_failure": case "invalid_response": return t("DecisionProviderRejectedRequest");
    case "response_too_large": case "request_too_large": return t("DecisionResponseTooLarge");
    case "redirect_blocked": case "request_uri_unsafe": return t("DecisionRedirectBlocked");
    case "not_addressed_to_session": return t("DecisionNotAddressedToSession");
    case "unsupported_character": case "message_not_cw_safe": return t("DecisionUnsupportedCharacter");
    case "callsign_in_body": return t("DecisionCallsignInBody");
    case "radio_restore_not_confirmed": case "safe_rx_unconfirmed": return t("DecisionRadioRestoreNotConfirmed");
    case "qso_completed": return t("DecisionQsoCompleted");
    case "formal_qso_completed": return t("DecisionFormalQsoCompleted");
    case "soft_stop_completed": return t("DecisionSoftStopCompleted");
    case "transmission_cancelled": return t("DecisionTransmissionCancelled");
    case "stale_contact": case "stale_reply": case "invalid_pending_reply": return t("DecisionStaleContact");
    case "reservation_lost": return t("DecisionReservationLost");
    case "event_stream_ended": case "agent_error": case "automation_failed": return t("DecisionEventStreamEnded");
    case "ai_server_not_configured": return t("DecisionAiServerNotConfigured");
    case "ai_privacy_permission_required": return t("DecisionAiPrivacyPermissionRequired");
    case "operator_profile_changed": return t("DecisionOperatorProfileChanged");
    default: return fallback;
  }
}
export function stageText(s) {
  if (!s) return t("waitingForStationState");
  if (s.stage === "safe_rx_unconfirmed" || s.errorCode === "safe_rx_unconfirmed") return t("radioFaultRxUnknown");
  if (s.stage === "transmission_interrupted" || s.errorCode === "transmission_interrupted") return t("transmissionUnconfirmed");
  if (s.runState === "Faulted") return t("sessionStoppedByError");
  if (s.runState === "Pausing") return t("stoppingAfterCurrentStep");
  if (s.runState === "Paused" && !["Manual", "SemiAutomatic"].includes(s.mode)) return t("automationPaused");
  if (s.logged || s.runState === "Completed") return t("qsoCompleted");
  if (s.stage === "transmitting" || s.stage === "awaiting_rx" || s.transmitText) return t("transmittingAwaitingRx");
  if (s.stage === "ready_to_send") return t("replyReadyAwaitingSend");
  if (s.stage === "manual_text_sent") return t("textSentChooseQsoStep");
  if (s.stage === "awaiting_reply") return t("txCompleteAwaitingReply");
  if (s.stage?.includes("schedule")) return t("waitingForOperatingWindow");
  if (s.phase?.includes("Exchange")) return t("exchangingReports");
  if (s.phase?.includes("Closing")) return t("closingQso");
  if (s.phase?.includes("CallAnswer")) return t("waitingForCallReply");
  if (s.phase === "profile_required") return t("operatorCallsignRequired");
  return t("listeningOnAir");
}
// SHA-256 нужен и внутри HTTP VPN, где WebCrypto недоступен. Проверяется стандартными векторами.
export function sha256(text) {
  const bytes = new TextEncoder().encode(text), length = bytes.length;
  const buffer = new Uint8Array(Math.ceil((length + 9) / 64) * 64); buffer.set(bytes); buffer[length] = 0x80;
  const view = new DataView(buffer.buffer); view.setUint32(buffer.length - 4, length * 8);
  const h = [0x6a09e667,0xbb67ae85,0x3c6ef372,0xa54ff53a,0x510e527f,0x9b05688c,0x1f83d9ab,0x5be0cd19];
  const k = [0x428a2f98,0x71374491,0xb5c0fbcf,0xe9b5dba5,0x3956c25b,0x59f111f1,0x923f82a4,0xab1c5ed5,0xd807aa98,0x12835b01,0x243185be,0x550c7dc3,0x72be5d74,0x80deb1fe,0x9bdc06a7,0xc19bf174,0xe49b69c1,0xefbe4786,0x0fc19dc6,0x240ca1cc,0x2de92c6f,0x4a7484aa,0x5cb0a9dc,0x76f988da,0x983e5152,0xa831c66d,0xb00327c8,0xbf597fc7,0xc6e00bf3,0xd5a79147,0x06ca6351,0x14292967,0x27b70a85,0x2e1b2138,0x4d2c6dfc,0x53380d13,0x650a7354,0x766a0abb,0x81c2c92e,0x92722c85,0xa2bfe8a1,0xa81a664b,0xc24b8b70,0xc76c51a3,0xd192e819,0xd6990624,0xf40e3585,0x106aa070,0x19a4c116,0x1e376c08,0x2748774c,0x34b0bcb5,0x391c0cb3,0x4ed8aa4a,0x5b9cca4f,0x682e6ff3,0x748f82ee,0x78a5636f,0x84c87814,0x8cc70208,0x90befffa,0xa4506ceb,0xbef9a3f7,0xc67178f2];
  const rotate = (x,n) => (x >>> n) | (x << (32-n)), w = new Uint32Array(64);
  for (let offset=0; offset<buffer.length; offset+=64) {
    for(let i=0;i<16;i++) w[i]=view.getUint32(offset+i*4);
    for(let i=16;i<64;i++) { const a=w[i-15],b=w[i-2]; w[i]=(w[i-16]+(rotate(a,7)^rotate(a,18)^(a>>>3))+w[i-7]+(rotate(b,17)^rotate(b,19)^(b>>>10)))>>>0; }
    let [a,b,c,d,e,f,g,z]=h;
    for(let i=0;i<64;i++){ const t1=(z+(rotate(e,6)^rotate(e,11)^rotate(e,25))+((e&f)^(~e&g))+k[i]+w[i])>>>0;
      const t2=((rotate(a,2)^rotate(a,13)^rotate(a,22))+((a&b)^(a&c)^(b&c)))>>>0;
      z=g;g=f;f=e;e=(d+t1)>>>0;d=c;c=b;b=a;a=(t1+t2)>>>0; }
    [a,b,c,d,e,f,g,z].forEach((v,i)=>h[i]=(h[i]+v)>>>0);
  }
  return h.map(v=>v.toString(16).padStart(8,"0")).join("").toUpperCase();
}
export const encodePassword = password => sha256("CWCopilot/password/v1/" + password);
