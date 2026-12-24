// Short: I killed 1 of 3 workers mid-payment (the measured kill test of the films).
import {S,end,X,W,Y,KC} from './vkit.mjs';export {vertical} from './vkit.mjs';
export const chapters=[['Setup','green'],['The kill','coral'],['Result','green']].map(([n,c])=>({n,c}));
const P=['amber','violet','pink'];
export const scenes=[
S('k1',0,'I {coral!killed} 1 of 3 workers','Ten payments a second, coming in',
 ['Ten payments a second are coming into my digital wallet.','Three copies of a worker check them. Kafka gives each one its own partition.','Now I kill one of them, with kill minus nine. No goodbye.'],
 [{t:'flow',x:X,y:Y,w:W,h:600,nodes:{k:{x:0,y:0,w:960,h:100,c:KC,l:'Kafka topic',t:'payments to check',at:.1},
   ...Object.fromEntries([0,1,2].map(i=>['p'+i,{x:i*330,y:180,w:300,h:120,c:P[i],l:'partition '+i,at:.3+i*.05}])),
   ...Object.fromEntries([0,1,2].map(i=>['w'+i,{x:i*330,y:420,w:300,h:160,c:'green',l:'worker '+(i+1),t:'checks payments',at:1.1+i*.08,...(i===1?{off:2.25,offl:'KILLED'}:{})}]))},
  edges:[...[0,1,2].map(i=>['k','p'+i,{at:.3,c:'white'}]),...[0,1,2].map(i=>['p'+i,'w'+i,{at:1.2,c:P[i],...(i===1?{off:2.25}:{})}])]},
  {t:'cards',x:X,y:1190,w:W,h:190,hs:40,ts:28,items:[{c:'coral',h:'kill −9',t:'No clean shutdown, no goodbye.',at:2.2}]}]),
S('k2',1,'Did anyone {coral!notice}?','Each dot is one payment. Higher is slower',
 ['Every dot is one payment. Higher means it took longer.','Almost two thirds of the payments after the kill did not notice anything.','The rest waited, forty-five seconds at most, until Kafka gave their partition to a worker that was still alive.'],
 [{t:'dots',key:'kill3',x:X,y:Y+20,w:W,h:800,xm:45,xs:15,ym:50,ys:10,xl:'when the payment was sent',mark:12.2,ml:'kill −9',at:.1,from:.2,to:2.4,
   lb:[{x:14,y:9.5,c:'green',l:'63%: about a second, as before',fs:30,at:1.3},{x:20,y:49,c:'coral',l:'37%: waited, 45 s at most',fs:30,at:2.2}]}]),
S('k3',2,'{green!450} of 450 finished','Measured on one desktop computer',
 ['All four hundred and fifty payments finished.','None was lost, because Kafka kept the messages. And none was counted twice, because the inbox remembers every id.'],
 [{t:'num',v:450,l:'payments sent, and every one finished',x:X,y:Y+20,w:W,size:300,c:'green',ls:38,at:.1},
  {t:'cards',x:X,y:1010,w:W,h:370,cols:2,hs:42,ts:28,items:[{c:'cyan',h:'None lost',t:'Kafka kept every message until a worker took it.',at:1.1},{c:'violet',h:'None twice',t:'The inbox remembers every message id.',at:1.55}]}]),
end(2)];
