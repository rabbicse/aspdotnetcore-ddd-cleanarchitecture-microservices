// Original soundtrack, synthesised here (no samples): warm pads, a plucked figure and a soft pulse; density changes per chapter.
import fs from 'node:fs';const T=JSON.parse(fs.readFileSync('timeline.json')),SR=48000,D=T.duration,N=Math.ceil(D*SR),L=new Float32Array(N),R=new Float32Array(N),B=60/88,bar=4*B;
const hz=m=>440*2**((m-69)/12),add=(t,d,f,l,r)=>{const a=Math.max(0,t*SR|0),e=Math.min(N,(t+d)*SR|0);for(let i=a;i<e;i++){const v=f((i-a)/SR);L[i]+=v*l;R[i]+=v*r}};
// per section: chord loop (bass first), pluck amount, pulse amount
const A=[[45,57,60,64,71],[41,53,60,64,67],[48,55,60,64,71],[43,55,59,62,69]],Bb=[[50,57,62,65,69],[46,58,62,65,69],[53,57,60,65,72],[48,55,60,64,67]],C=[[45,57,60,64],[40,52,59,64],[41,53,57,60],[43,55,59,62]],E_=[[48,55,60,64,67],[43,55,59,62,67],[45,57,60,64,69],[41,53,57,60,65]];
const M={hook:[C,0,0],origin:[C,.5,0],route:[A,.8,.5],0:[A,1,1],1:[E_,1,.9],2:[Bb,.6,.4],3:[C,.8,.7],4:[A,.5,.5],5:[Bb,.8,.6],6:[C,.6,.4],7:[E_,.9,.9],run:[E_,1,.9],cta:[E_,.7,0]};
for(let b=0;b*bar<D;b++){const t=b*bar,s=T.scenes.find(z=>t+bar/2<z.end)||T.scenes.at(-1),[P,pl,pu]=M[s.ch>=0?s.ch:s.id],c=P[b%4];
 c.forEach((m,k)=>[-.05,.05].forEach((dt,q)=>{const w=2*Math.PI*hz(m+dt);add(t,bar+1.4,x=>Math.min(1,x/1.1)*Math.min(1,(bar+1.4-x)/1.4)*(Math.sin(w*x)+.25*Math.sin(2*w*x)+.08*Math.sin(3*w*x))*(k?.026:.055),q?.5:1,q?1:.5)}));
 const pat=[[0,2,1,3,2,1,3,2],[0,-1,2,1,-1,3,2,-1]][(b>>2)%2];
 if(pl)for(let q=0;q<8;q++){if(pat[q]<0)continue;const m=c[1+pat[q]%(c.length-1)]+12,w=2*Math.PI*hz(m),p=q%2?.72:.28;for(const[dl,g]of[[0,1],[B*.75,.35],[B*1.5,.15]])add(t+q*B/2+dl,1.1,x=>Math.min(1,x/.006)*Math.exp(-x*5)*(Math.sin(w*x)+.2*Math.sin(2*w*x)*Math.exp(-x*9))*.06*g*pl,dl?p:1-p,dl?1-p:p)}
 if(pu)for(let q=0;q<4;q+=2)add(t+q*B,.4,x=>Math.sin(2*Math.PI*(46*x+2.6*(1-Math.exp(-x*30))))*Math.exp(-x*10)*.24*pu,1,1)}
const buf=Buffer.alloc(44+N*4);buf.write('RIFF',0);buf.writeUInt32LE(36+N*4,4);buf.write('WAVEfmt ',8);buf.writeUInt32LE(16,16);buf.writeUInt16LE(1,20);buf.writeUInt16LE(2,22);buf.writeUInt32LE(SR,24);buf.writeUInt32LE(SR*4,28);buf.writeUInt16LE(4,32);buf.writeUInt16LE(16,34);buf.write('data',36);buf.writeUInt32LE(N*4,40);
for(let i=0;i<N;i++){const t=i/SR,g=Math.min(1,t/1.5)*Math.min(1,(D-t)/4);[L,R].forEach((c,k)=>buf.writeInt16LE(Math.tanh(c[i]*g)*30000|0,44+i*4+k*2))}
fs.writeFileSync(process.env.WORK+'/music.wav',buf);
