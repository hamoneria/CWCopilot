import test from 'node:test';
import assert from 'node:assert/strict';
import {decodePcm,StationSound} from '../../src/CWCopilot.Agent/OperatorWeb/audio.mjs';
const frame=(sequence,extra={})=>({sequence,sampleRate:16000,channels:1,pcm16:Buffer.from([0,128,255,127,0,0]).toString('base64'),...extra});
test('PCM is actual signed little endian mono audio with bounded packets',()=>{
  assert.deepEqual(Array.from(decodePcm(frame(1))),[-1,32767/32768,0]);
  for(const value of [frame(1,{channels:2}),frame(1,{sampleRate:48000}),frame(1,{pcm16:'AA=='})])assert.throws(()=>decodePcm(value));
});
test('playback drops old frames, clears gaps and never accumulates a long queue',async()=>{
  let stopped=0,closed=0,created=0;
  const context={currentTime:0,destination:{},createGain:()=>({gain:{value:0},connect(){},disconnect(){}}),
    createBuffer:()=>({copyToChannel(){}}),createBufferSource:()=>({connect(){},disconnect(){},start(){created++;},stop(){stopped++;}}),close:async()=>closed++};
  const sound=new StationSound(context);sound.push(frame(1,{discontinuity:true}));sound.push(frame(1));assert.equal(created,1);
  assert.equal(sound.dropped,0);
  sound.push(frame(3));assert.equal(sound.dropped,1);assert.equal(stopped,1);
  sound.nextTime=1;sound.push(frame(4));assert.equal(sound.dropped,2);assert.equal(sound.sources.size,1);
  sound.volume=2;assert.equal(sound.gain.gain.value,1);await sound.close();assert.equal(sound.sources.size,0);assert.equal(closed,1);
});
