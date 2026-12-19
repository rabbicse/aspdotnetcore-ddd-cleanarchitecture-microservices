// Speaks script.json sentence by sentence and writes timeline.json (scene and sentence times) and voice.wav.
import {execFileSync as x} from 'node:child_process'; import fs from 'node:fs';
const W=process.env.WORK, V=process.env.VOICE||'Jamie (Premium)', LEAD=1.0, GAP=.28, TAIL=.75;
const scenes=JSON.parse(fs.readFileSync('script.json')); let t=0; const out=[], clips=[];
for(const s of scenes){const a=t; t+=s.id==='hook'?.9:LEAD; const cues=[];
  s.say.forEach((text,i)=>{const f=`${W}/${s.id}-${i}.wav`;
    x('say',['-v',V,'-r','172','-o',f,'--data-format=LEI16@22050',text]);
    const d=+x('ffprobe',['-v','error','-show_entries','format=duration','-of','csv=p=0',f]);
    cues.push({t:t,d,cap:(s.cap||s.say)[i]}); clips.push([f,t]); t+=d+GAP});
  t+=TAIL-GAP+(s.id==='cta'?3.2:0); out.push({id:s.id,start:a,end:t,cues})}
fs.writeFileSync('timeline.json',JSON.stringify({duration:t,scenes:out},null,1));
x('ffmpeg',['-v','error','-y',...clips.flatMap(c=>['-i',c[0]]),'-filter_complex',clips.map((c,i)=>`[${i}]aresample=48000,adelay=${Math.round(c[1]*1000)}[a${i}];`).join('')+clips.map((_,i)=>`[a${i}]`).join('')+`amix=inputs=${clips.length}:normalize=0,apad=whole_dur=${t}[o]`,'-map','[o]',`${W}/voice.wav`]);
const ts=s=>new Date(s*1000).toISOString().slice(11,23).replace('.',','); let n=0,srt='';
for(const s of out)for(const c of s.cues){const p=c.cap.split('|').map(q=>q.trim()),L=p.join('').length;let u=c.t;for(const q of p){const d=c.d*q.length/L;srt+=`${++n}\n${ts(u)} --> ${ts(u+d)}\n${q}\n\n`;u+=d}}
fs.writeFileSync('../digital-wallet-promo.srt',srt);
for(const s of out)console.log(s.id,s.start.toFixed(1),s.end.toFixed(1));
