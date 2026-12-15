export function decodePcm(frame) {
  if(frame.sampleRate!==16000||frame.channels!==1||typeof frame.pcm16!=="string"||frame.pcm16.length>85336)throw Error("audio_format");
  const raw=atob(frame.pcm16);
  if(!raw.length||raw.length%2||raw.length>64000)throw Error("audio_format");
  const samples=new Float32Array(raw.length/2);
  for(let i=0;i<samples.length;i++){let value=raw.charCodeAt(i*2)|(raw.charCodeAt(i*2+1)<<8);if(value>=32768)value-=65536;samples[i]=value/32768;}
  return samples;
}
export class StationSound {
  constructor(context){this.context=context;this.gain=context.createGain();this.gain.connect(context.destination);this.sources=new Set();this.nextTime=0;this.sequence=0;this.dropped=0;this.volume=.5;}
  set volume(value){this.gain.gain.value=Math.max(0,Math.min(1,Number(value)||0));}
  push(frame){
    if(frame.sequence<=this.sequence)return;
    const samples = decodePcm(frame).slice(-4800);
    const queuedSeconds = this.nextTime - this.context.currentTime + samples.length / 16000;
    if (this.sequence > 0 && (frame.sequence !== this.sequence + 1 || frame.discontinuity || queuedSeconds > .35)) {
      this.reset();
      this.dropped++;
    }
    this.sequence=frame.sequence;
    const buffer=this.context.createBuffer(1,samples.length,16000);buffer.copyToChannel(samples,0);
    const source=this.context.createBufferSource();source.buffer=buffer;source.connect(this.gain);this.sources.add(source);
    source.onended=()=>{source.disconnect();this.sources.delete(source);};
    const at=Math.max(this.context.currentTime+.05,this.nextTime);source.start(at);this.nextTime=at+samples.length/16000;
  }
  reset(){for(const source of this.sources){source.onended=null;try{source.stop();}catch{}source.disconnect();}this.sources.clear();this.nextTime=0;}
  async close(){this.reset();this.gain.disconnect();await this.context.close();}
}
