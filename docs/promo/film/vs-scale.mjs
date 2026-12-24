// Short: the 4th copy added nothing (the measured scaling round of the films).
import {S,end,X,W,Y} from './vkit.mjs';export {vertical} from './vkit.mjs';
export const chapters=[['Measured','green'],['Why','orange'],['Order','green']].map(([n,c])=>({n,c}));
const P=['amber','violet','pink'];
export const scenes=[
S('s1',0,'Copy 4 added {coral!nothing}','600 payments waiting. Checked per second:',
 ['Six hundred payments are waiting. How many can one worker check per second?','One copy checks eighty-seven. Two copies, a hundred and seven. Three copies, a hundred and forty-two.','And the fourth copy adds nothing. Here is why.'],
 [{t:'bars',x:X,y:Y,w:W,h:820,max:152,at:1,suf:'',vs:56,fs:36,gap:40,items:[{l:'1 copy',v:87,c:'cyan',at:1},{l:'2 copies',v:107,c:'blue',at:1.35},{l:'3 copies',v:142,c:'green',at:1.65},{l:'4 copies',v:141,c:'mute',at:2.1}]}]),
S('s2',1,'Kafka shares out the {orange!work}','Three partitions: one for each worker',
 ['The topic has three partitions, and Kafka gives each worker its own.','A fourth worker gets nothing to read. It just waits.','So the number of partitions is the ceiling. Decide it early.'],
 [{t:'flow',x:X,y:Y,w:W,h:680,nodes:{...Object.fromEntries([0,1,2].map(i=>['p'+i,{x:0,y:i*175,w:400,h:140,c:P[i],l:'partition '+i,at:.1+i*.05}])),
   ...Object.fromEntries([0,1,2].map(i=>['w'+i,{x:560,y:i*175,w:400,h:140,c:'green',l:'worker '+(i+1),at:.4+i*.08}])),
   w3:{x:560,y:540,w:400,h:130,c:'mute',l:'worker 4',t:'nothing left for it',solid:false,at:1}},
  edges:[0,1,2].map(i=>['p'+i,'w'+i,{at:.45+i*.08,c:P[i]}])},
  {t:'cards',x:X,y:1200,w:W,h:180,hs:40,ts:28,items:[{c:'coral',h:'Partitions are the ceiling',t:'Three partitions, at most three busy workers.',at:2.1}]}]),
S('s3',2,'And the order {green!holds}','One transfer, one partition',
 ['All messages about one transfer land in the same partition, so they stay in order. Start a copy, and Kafka shares again.','Then the next service becomes the limit, and you copy that one too.'],
 [{t:'cards',x:X,y:Y+20,w:W,h:800,cols:1,hs:42,ts:29,items:[{c:'orange',h:'One transfer, one partition',t:'Its messages stay in order, however many copies run.',at:.1},{c:'green',h:'Nothing to configure',t:'Start a copy, and Kafka shares the partitions again.',at:.6},{c:'amber',h:'Then the next limit shows up',t:'One wallet worker finishes 85 to 96 a second. Copy that one next.',at:1.1}]}]),
end(2)];
