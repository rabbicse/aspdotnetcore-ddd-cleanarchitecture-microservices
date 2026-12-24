// Short: 50 identical payments at the same instant (the idempotency race of the films).
import {S,end,X,W,Y} from './vkit.mjs';export {vertical} from './vkit.mjs';
export const chapters=[['The test','coral'],['The answer','green'],['How','cyan']].map(([n,c])=>({n,c}));
export const scenes=[
S('f1',0,'50 payments at the {coral!same instant}','Same key, same ৳1,000. How many go through?',
 ['I pressed pay fifty times, at the same instant.','Same idempotency key, same thousand taka. How many payments go through?'],
 [{t:'num',v:50,l:'identical requests, in parallel',x:X,y:Y+20,w:W,size:330,c:'coral',ls:40,at:.1},
  {t:'term',key:'race50',x:X,y:960,w:W,h:420,size:30}]),
S('f2',1,'Exactly {green!one}','One transfer. ৳1,000 moved, once.',
 ['Forty-five got the same answer back. Five were told to try again.','And there was exactly one transfer. A thousand taka moved, once.'],
 [{t:'bars',x:X,y:Y+20,w:W,h:340,hz:true,lw:420,vw:120,bh:90,fs:40,vs:56,at:.1,items:[{l:'202, the same answer',v:45,c:'green'},{l:'409, try again',v:5,c:'amber'}]},
  {t:'num',v:1,l:'transfer exists',x:X,y:980,w:W,size:300,c:'green',ls:40,at:1.1}]),
S('f3',2,'How? One {cyan!key}','Saved in the same transaction as the payment',
 ['Every payment carries a key. The first request saves it, with the result, in the same transaction.','A copy that comes later gets the saved answer back. A copy that comes while the first one is still running is told to try again.'],
 [{t:'flow',x:X,y:Y,w:W,h:600,nodes:{r:{x:0,y:0,w:960,h:120,c:'white',l:'50 × pay',t:'one Idempotency-Key',at:.1},q:{x:230,y:200,w:500,h:120,c:'cyan',l:'Seen this key?',at:.2},
   a:{x:0,y:400,w:300,h:200,c:'green',l:'First',t:'do the work, save the key with it',at:.3},b:{x:330,y:400,w:300,h:200,c:'blue',l:'Done before',t:'the saved answer, again',at:1.1},c:{x:660,y:400,w:300,h:200,c:'amber',l:'Still running',t:'409: try again',at:1.55}},
  edges:[['r','q',{at:.2,c:'white'}],['q','a',{at:.3,c:'green'}],['q','b',{at:1.1,c:'blue'}],['q','c',{at:1.55,c:'amber'}]]},
  {t:'cards',x:X,y:1140,w:W,h:200,hs:40,ts:28,items:[{c:'green',h:'Nobody pays twice',t:'Not even by pressing fifty times.',at:1.85}]}]),
end(2)];
