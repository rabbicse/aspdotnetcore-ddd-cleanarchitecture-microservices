// Speaks script.json sentence by sentence (macOS `say`, Jamie Premium, slowed), writes timeline.json, voice.wav and the subtitles.
import {execFileSync as x,execFile} from 'node:child_process';import {promisify} from 'node:util';import fs from 'node:fs';
const W=process.env.WORK,V=process.env.VOICE||'Jamie (Premium)',GAP=.42,run=promisify(execFile);
const SAY=[[/\bKYC\b/g,'K Y C'],[/\bCQRS\b/g,'C Q R S'],[/ASP\.NET/g,'A S P dot net'],[/(^|\s)\.NET/g,'$1dot net'],[/\bDistCache\b/g,'Dist Cache'],[/\bAPI\b/g,'A P I'],[/\bMongoDB\b/g,'Mongo D B'],[/\bChabi\b/g,'Chah-bee'],[/\biOS\b/g,'i O S']];
const spoken=s=>SAY.reduce((a,[r,w])=>a.replace(r,w),s).replace(/([.!?:])\s+/g,'$1 [[slnc 150]] ').replace(/,\s+/g,', [[slnc 60]] ');
const sc=JSON.parse(fs.readFileSync('script.json')),jobs=[];
for(const s of sc)s.say.forEach((t,i)=>jobs.push([`${W}/v-${s.id}-${i}.wav`,spoken(t)]));
for(let i=0;i<jobs.length;i+=4)await Promise.all(jobs.slice(i,i+4).map(([f,t])=>run('say',['-v',V,'-r','128','-o',f,'--data-format=LEI16@22050',t])));
let t=0;const out=[],clips=[],EXTRA={hook:.6,route:2.6,web1:.8,web4:.4,arch:1.2,trace:1.2,ops:2,cta:4};
for(const s of sc){const a=t,cues=[];t+=s.id==='hook'?1:.85;s.say.forEach((c,i)=>{const f=`${W}/v-${s.id}-${i}.wav`,d=+x('ffprobe',['-v','error','-show_entries','format=duration','-of','csv=p=0',f]);cues.push({t,d,cap:c});clips.push([f,t]);t+=d+GAP});t+=.45+(EXTRA[s.id]||0);out.push({id:s.id,ch:s.ch??-1,start:a,end:t,cues})}
fs.writeFileSync('timeline.json',JSON.stringify({duration:t,scenes:out}));
x('ffmpeg',['-v','error','-y',...clips.flatMap(c=>['-i',c[0]]),'-filter_complex',clips.map((c,i)=>`[${i}]aresample=48000:resampler=soxr,adelay=${Math.round(c[1]*1000)}[a${i}];`).join('')+clips.map((_,i)=>`[a${i}]`).join('')+`amix=inputs=${clips.length}:normalize=0,apad=whole_dur=${t},highpass=f=70,highshelf=f=6000:g=-3,equalizer=f=250:t=o:w=1:g=2,acompressor=threshold=-24dB:ratio=2:attack=12:release=180:knee=6,aecho=1.0:1.0:35|61:0.035|0.02[o]`,'-map','[o]','-ac','1',`${W}/voice.wav`]);
// captions: split long sentences at punctuation into lines of at most ~74 characters, timed by length
export const split=c=>{const p=c.split(/(?<=[.,:!?])\s+/),o=[];for(const q of p){if(o.length&&(o.at(-1)+' '+q).length<=74)o[o.length-1]+=' '+q;else o.push(q)}return o};
const ts=s=>new Date(s*1000).toISOString().slice(11,23).replace('.',',');let n=0,srt='';for(const s of out)for(const c of s.cues){c.parts=[];const p=split(c.cap),L=p.join('').length;let u=c.t;for(const q of p){const d=c.d*q.length/L;c.parts.push([u,q]);srt+=`${++n}\n${ts(u)} --> ${ts(u+d)}\n${q}\n\n`;u+=d}}
fs.writeFileSync('timeline.json',JSON.stringify({duration:t,scenes:out}));fs.writeFileSync('../digital-wallet-tour.srt',srt);
console.log(out.map(s=>s.id+' '+s.start.toFixed(1)+' ['+s.cues.map(c=>(c.t-s.start).toFixed(1)).join(' ')+'] '+(s.end-s.start).toFixed(1)).join('\n'),'\ntotal',t.toFixed(1),'max line',Math.max(...out.flatMap(s=>s.cues.flatMap(c=>c.parts.map(p=>p[1].length)))))
