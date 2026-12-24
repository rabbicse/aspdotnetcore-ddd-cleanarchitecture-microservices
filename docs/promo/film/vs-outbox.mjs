// Short: how a payment survives a crash (outbox and inbox).
import {S,end,X,W,Y,KC} from './vkit.mjs';export {vertical} from './vkit.mjs';
export const chapters=[['The bug','coral'],['Outbox','orange'],['Inbox','cyan']].map(([n,c])=>({n,c}));
export const scenes=[
S('o1',0,'The bug in most {coral!event-driven} demos','Save the data. Then send the message.',
 ['Most event-driven demos save the data, and then send the message.','If the process dies between those two lines, the money moved, and no other service ever hears about it.'],
 [{t:'flow',x:X,y:Y+40,w:W,h:480,nodes:{u:{x:230,y:0,w:500,h:120,c:'amber',l:'Payment',at:.1},d:{x:0,y:300,w:420,h:170,c:'blue',l:'Database',t:'balance changed ✓',at:.2},k:{x:540,y:300,w:420,h:170,c:KC,l:'Kafka',t:'never told',at:1.1,off:1.3,offl:'CRASH'}},
  edges:[['u','d',{at:.2,c:'blue'}],['u','k',{at:1,c:'coral',off:1.3}]]},
  {t:'cards',x:X,y:1120,w:W,h:260,hs:42,ts:29,items:[{c:'coral',h:'Money moved. Nobody heard.',t:'No ledger line, no email, no live update.',at:1.6}]}]),
S('o2',1,'The {orange!outbox}','The change and its message, in one transaction',
 ['The fix: save the change and its message in the same transaction. That is the outbox.','A small relay sends the message to Kafka a moment later.','If the relay dies, the row is still there. The message can be late, but it cannot disappear.'],
 [{t:'flow',x:X,y:Y,w:W,h:800,nodes:{db:{x:0,y:0,w:960,h:280,c:'blue',l:'',solid:false},t:{x:40,y:36,w:420,h:170,c:'amber',l:'transfers',t:'the change',at:.15},o:{x:500,y:36,w:420,h:170,c:'orange',l:'outbox_messages',t:'the event',at:.4},
   r:{x:230,y:400,w:500,h:140,c:'orange',l:'Relay',t:'looks twice a second',at:1.1},k:{x:230,y:650,w:500,h:140,c:KC,l:'Kafka',at:1.35}},
  edges:[['db','r',{at:1.1,c:'orange'}],['r','k',{at:1.35,c:'orange'}]]},
  {t:'text',s:'one transaction',x:X,y:Y+222,w:W,al:'center',size:30,wt:800,c:'blue',at:.15}]),
S('o3',2,'The {cyan!inbox}','Arrives twice, counts once',
 ['But a late message can arrive twice. So the receiver remembers every message id. That is the inbox.','I sent twenty copies of one real event. Nothing changed.'],
 [{t:'flow',x:X,y:Y,w:W,h:560,nodes:{k:{x:230,y:0,w:500,h:110,c:KC,l:'Kafka',at:.05},i:{x:230,y:190,w:500,h:130,c:'cyan',l:'Seen this id?',t:'inbox_messages',at:.2},
   h:{x:0,y:400,w:450,h:150,c:'green',l:'First time',t:'do the work, save the id',at:.45},s:{x:510,y:400,w:450,h:150,c:'coral',l:'Seen before',t:'skip, nothing changes',at:.75}},
  edges:[['k','i',{at:.2,c:'cyan'}],['i','h',{at:.45,c:'green'}],['i','s',{at:.75,c:'coral'}]]},
  {t:'cards',x:X,y:1140,w:W,h:240,bs:80,ts:28,items:[{c:'green',k:'20 copies of one real event',big:'0 changes',t:'Same balances, same ledger.',at:1.1}]}]),
end(2)];
