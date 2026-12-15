import { t } from "./language.mjs";
const $=id=>document.getElementById(id);
const booleans=['enabled','previewEnabled','shareName','shareQth','shareLocator','shareCountry','shareCity'];
const integers=['maximumRequestsPerSession','maximumOutputTokens','maximumRetries','maximumHistoryTurns'];
const texts=['providerId','model','endpoint','gigaChatScope','conversationStyle','customInstructions'];
export function configureAiPanel(getClient,canEdit){
  let loaded,busy=false;
  const message=value=>$('aiState').textContent=value;
  const render=()=>{for(const key of [...booleans,...integers,...texts])$('ai_'+key).disabled=!loaded||busy||!canEdit();
    for(const key of ['aiKey','aiDeleteKey','aiSave','aiTest'])$(key).disabled=!loaded||busy||!canEdit();$('aiLoad').disabled=busy||!getClient();};
  const display=value=>{loaded=value;for(const key of booleans)$('ai_'+key).checked=!!value.settings[key];
    for(const key of [...integers,...texts])$('ai_'+key).value=value.settings[key]??'';
    $('aiKey').value='';$('aiDeleteKey').checked=false;message(value.hasCredential?t("aiSettingsLoadedWithKey"):t("aiSettingsLoadedWithoutKey"));};
  const values=()=>{const result={...loaded.settings};for(const key of booleans)result[key]=$('ai_'+key).checked;
    for(const key of integers){const field=$('ai_'+key);if(!field.checkValidity())throw Error('invalid');result[key]=Number(field.value);}
    for(const key of texts)result[key]=$('ai_'+key).value.trim()||null;
    if(result.conversationStyle==='custom'&&!result.customInstructions)throw Error('invalid');return result;};
  const action=async(callback)=>{if(busy||!getClient())return;busy=true;render();try{await callback();}
    catch(error){message(error.status===409?t("aiSettingsChangedElsewhere"):error.status===401||error.status===403?t("stationOperatorRequiredToSave"):error.message==='invalid'?t("checkAiLimitsAndStyle"):t("aiActionFailed"));}
    finally{busy=false;render();}};
  $('aiLoad').onclick=()=>action(async()=>display(await getClient().call('settings/ai')));
  const disclosure=$('ai').querySelector('details');
  disclosure.addEventListener('toggle',()=>{if(disclosure.open&&!loaded&&!busy)$('aiLoad').click();});
  $('ai_providerId').onchange=()=>{$('ai_endpoint').value='';$('aiKey').value='';$('aiDeleteKey').checked=false;message(t("aiProviderSelected"));};
  $('aiSave').onclick=()=>action(async()=>{if(!canEdit())return;
    if($('aiDeleteKey').checked&&$('aiKey').value)throw Error('invalid');
    const result=await getClient().call('settings/ai',{method:'PUT',body:{settings:values(),expectedRevision:loaded.revision,apiKey:$('aiKey').value||null,deleteCredential:$('aiDeleteKey').checked}});
    display(result);message(t("aiSettingsSavedForNextStart"));});
  $('aiTest').onclick=()=>action(async()=>{if(!canEdit())return;message(t("checkingAiProviderOnStation"));
    const result=await getClient().call('settings/ai/test',{method:'POST',timeout:35000,body:{settings:values(),apiKey:$('aiKey').value||null}});
    message(t("aiProviderTestSucceeded", result.elapsedSeconds.toFixed(1)));});
  render();return {refresh:render,open:()=>{disclosure.open=true;$('ai').scrollIntoView({behavior:'smooth',block:'start'});if(!loaded&&!busy)$('aiLoad').click();},clear:()=>{loaded=null;$('aiKey').value='';message(t("loadSettingsFromStation"));render();}};
}
