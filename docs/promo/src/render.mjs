// node render.mjs frames 3 12.5 ...   -> stills;   node render.mjs video -> $WORK/video.mp4 (4 parallel segments)
import http from 'node:http';import fs from 'node:fs';import path from 'node:path';import {spawn,execFileSync} from 'node:child_process';import {createRequire} from 'node:module';
const root=path.resolve(import.meta.dirname,'../../..'),W=process.env.WORK,FPS=30,{chromium}=createRequire(process.env.PW||root+'/clients/web/package.json')('playwright-core');
const ty={'.html':'text/html','.json':'application/json','.png':'image/png','.ttf':'font/ttf'};
const srv=http.createServer((q,r)=>{const f=path.join(root,decodeURIComponent(q.url.split('?')[0]));if(!f.startsWith(root+path.sep)||!fs.existsSync(f)){r.writeHead(404);return r.end()}r.setHeader('content-type',ty[path.extname(f)]||'application/octet-stream');fs.createReadStream(f).pipe(r)});
await new Promise(r=>srv.listen(0,'127.0.0.1',r));const b=await chromium.launch(process.env.CHROME?{executablePath:process.env.CHROME}:{});
const open=async()=>{const p=await b.newPage({viewport:{width:1920,height:1080}});p.on('pageerror',e=>console.error('PAGE',e.message));await p.goto(`http://127.0.0.1:${srv.address().port}/docs/promo/src/index.html`);await p.waitForFunction('window.READY',null,{timeout:15000});return p};
const [mode,...a]=process.argv.slice(2);
if(mode==='frames'){const p=await open();for(const t of a){await p.evaluate(`seek(${t})`);await p.screenshot({path:`${W}/f-${String(t).padStart(5,'0')}.png`})}}
else{const N=4,p0=await open(),dur=await p0.evaluate('DUR');await p0.close();const F=Math.ceil(dur*FPS),t0=Date.now();
 await Promise.all([...Array(N).keys()].map(async n=>{const p=await open(),s=Math.floor(F*n/N),e=Math.floor(F*(n+1)/N),ff=spawn('ffmpeg',['-v','error','-y','-f','image2pipe','-framerate',FPS,'-c:v','mjpeg','-i','-','-c:v','libx264','-preset','medium','-crf','17','-pix_fmt','yuv420p','-vf','scale=in_range=full:out_range=tv','-color_range','tv',`${W}/seg${n}.mp4`],{stdio:['pipe','inherit','inherit']});
  for(let i=s;i<e;i++){await p.evaluate(`seek(${i/FPS})`);const j=await p.screenshot({type:'jpeg',quality:96});if(!ff.stdin.write(j))await new Promise(r=>ff.stdin.once('drain',r))}
  ff.stdin.end();await new Promise((r,x)=>ff.on('close',c=>c?x(c):r()))}));
 fs.writeFileSync(`${W}/list.txt`,[...Array(N).keys()].map(n=>`file seg${n}.mp4`).join('\n'));execFileSync('ffmpeg',['-v','error','-y','-f','concat','-i',`${W}/list.txt`,'-c','copy',`${W}/video.mp4`]);console.log(F,'frames',(Date.now()-t0)/1000,'s')}
await b.close();srv.close();
