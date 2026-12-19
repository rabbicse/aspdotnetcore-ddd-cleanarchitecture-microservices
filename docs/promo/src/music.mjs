// Original soundtrack, synthesised here (no samples, nothing to license): pads, a plucked arpeggio, a soft train-like pulse.
import fs from 'node:fs';const T=JSON.parse(fs.readFileSync('timeline.json')),SR=48000,D=T.duration,N=Math.ceil(D*SR),L=new Float32Array(N),R=new Float32Array(N),B=60/100,bar=4*B;
const at=id=>T.scenes.find(s=>s.id===id).start,hz=m=>440*2**((m-69)/12),pick=at('onboarding'),fail=at('withdrawal'),bb=at('backbone'),cta=at('cta');
const add=(t,d,f,l,r)=>{const a=Math.max(0,t*SR|0),e=Math.min(N,(t+d)*SR|0);for(let i=a;i<e;i++){const v=f((i-a)/SR);L[i]+=v*l;R[i]+=v*r}};
const ch=[[45,57,60,64,71],[41,53,60,64,67],[48,55,60,64,71],[43,55,59,62,69]],low=[[45,57,60,64],[40,52,59,64]];
for(let b=0;b*bar<D;b++){const t=b*bar,f=t>fail-bar&&t<bb-bar,c=f?low[b%2]:ch[b%4];
 c.forEach((m,k)=>[-.06,.06].forEach((dt,s)=>{const w=2*Math.PI*hz(m+dt);add(t,bar+1.2,x=>{const e=Math.min(1,x/.9)*Math.min(1,(bar+1.2-x)/1.2);return e*(Math.sin(w*x)+.3*Math.sin(2*w*x)+.12*Math.sin(3*w*x))*(k?.028:.06)},s?.5:1,s?1:.5)}));
 if(t>3&&t<cta+4)for(let q=0;q<8;q++){if(f&&q%2)continue;const m=c[1+[0,2,1,3,2,1,3,2][q]%(c.length-1)]+12,w=2*Math.PI*hz(m),p=q%2?.75:.3;for(const[dl,g]of[[0,1],[B*.75,.35],[B*1.5,.15]])add(t+q*B/2+dl,1,x=>Math.min(1,x/.004)*Math.exp(-x*5.5)*(Math.sin(w*x)+.25*Math.sin(2*w*x)*Math.exp(-x*9))*.07*g,dl?p:1-p,dl?1-p:p)}
 if(t>=pick-.1&&t<cta)for(let q=0;q<4;q++){if(f&&q%2)continue;add(t+q*B,.35,x=>Math.sin(2*Math.PI*(46*x+3.2*(1-Math.exp(-x*32))))*Math.exp(-x*11)*.3,1,1);
  if(!f){let y=0;add(t+q*B+B/2,.06,x=>{const n=Math.random()*2-1,h=n-y;y=n;return h*Math.exp(-x*75)*.035},.8,1)}}}
for(const s of T.scenes.slice(1)){let y=0;add(s.start-.6,1.2,x=>{y+=(Math.random()*2-1-y)*.06;return y*Math.sin(Math.PI*x/1.2)**2*.22},1,1)}
const buf=Buffer.alloc(44+N*4);buf.write('RIFF',0);buf.writeUInt32LE(36+N*4,4);buf.write('WAVEfmt ',8);buf.writeUInt32LE(16,16);buf.writeUInt16LE(1,20);buf.writeUInt16LE(2,22);buf.writeUInt32LE(SR,24);buf.writeUInt32LE(SR*4,28);buf.writeUInt16LE(4,32);buf.writeUInt16LE(16,34);buf.write('data',36);buf.writeUInt32LE(N*4,40);
for(let i=0;i<N;i++){const t=i/SR,g=Math.min(1,t/1.2)*Math.min(1,(D-t)/3);[L,R].forEach((c,k)=>buf.writeInt16LE(Math.tanh(c[i]*g)*30000|0,44+i*4+k*2))}
fs.writeFileSync(process.env.WORK+'/music.wav',buf);
