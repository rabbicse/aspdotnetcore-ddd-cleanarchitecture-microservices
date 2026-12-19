// Shared building blocks for the two films: fixed colours per service, common layouts.
export const KC='#D9DEE8'; // Kafka
export const V={kyc:'cyan',wallet:'amber',screening:'coral',payout:'violet',partners:'pink',notify:'orange',acct:'green',audit:'teal',ana:'blue',rt:'lime',gw:'white'};
export const FX=72,FY=232,FW=1776,FH=690;
export const web=(clip,map,o={})=>({t:'film',clip,x:FX,y:FY,w:1180,h:697,map,c:'blue',...o});
export const ops=(clip,map,o={})=>({t:'film',clip,x:FX,y:FY,w:1180,h:697,map,url:'observability',c:'teal',...o});
export const phone=(clip,x,map,o={})=>({t:'film',phone:1,clip,x,y:FY-6,w:336,h:708,map,c:'pink',...o});
export const side=(items,o={})=>({t:'cards',x:1140,y:FY,w:708,h:697,cols:1,items,hs:33,ts:24,...o});
export const slim=(items,o={})=>side(items,{x:1276,w:572,...o}); // beside an app window
export const row=(items,o={})=>({t:'cards',x:FX,y:FY,w:FW,h:FH,items,...o});
export const code=(file,src,o={})=>({t:'code',x:FX,y:FY,w:1040,h:FH,file,src,size:24,...o});
export const term=(key,o={})=>({t:'term',key,x:FX,y:FY,w:1040,h:FH,size:22,...o});
export const chap=(n,h,t,c,say)=>({id:'chap'+n,ch:n,full:true,c,v:[{t:'chap',n,h,st:t,c}],say:[say],lead:1,tail:.5});
// the whole system; `at` gives the moment each layer appears
export const big=(at={},o={})=>{const s=(x,c,l,t,k)=>({x,y:236,w:236,h:112,c,l,t,at:at[k]??at.svc??.2}),g=256,a=at;return {t:'flow',x:FX,y:FY,w:FW,h:FH,
 nodes:{web:{x:330,y:0,w:270,h:78,c:'blue',l:'Web',t:'Next.js',at:a.cli??0},mob:{x:630,y:0,w:270,h:78,c:'pink',l:'Mobile',t:'Flutter',at:a.cli??0},chabi:{x:1290,y:0,w:290,h:78,c:'lime',l:'Chabi',t:'sign-in · Go',at:a.chabi??a.cli??0,solid:false},
 gw:{x:0,y:118,w:1776,h:70,c:'white',l:'API gateway',t:'',at:a.gw??.1},
 kyc:s(0,'cyan','KYC','who you are','kyc'),screening:s(g,'coral','Screening','sanctions, limits','screening'),wallet:s(2*g,'amber','Wallet','balances, sagas','wallet'),payout:s(3*g,'violet','Payout','bank payments','payout'),acct:s(4*g,'green','Accounting','general ledger','acct'),notify:s(5*g,'orange','Notification','emails','notify'),partners:s(6*g,'pink','Partners','fake card + bank','partners'),
 kafka:{x:0,y:416,w:1776,h:78,c:KC,l:'Apache Kafka',t:'10 topics · every message between services',at:a.kafka??.3},
 audit:{x:0,y:562,w:425,h:112,c:'teal',l:'Audit',t:'Go · what happened, when',at:a.go??.4},ana:{x:450,y:562,w:425,h:112,c:'blue',l:'Analytics',t:'Go · business numbers',at:a.go??.4},rt:{x:900,y:562,w:425,h:112,c:'lime',l:'Realtime',t:'Go · live updates',at:a.go??.4},obs:{x:1350,y:562,w:426,h:112,c:'mute',l:'OpenTelemetry',t:'traces, metrics, logs',at:a.obs??a.go??.4,solid:false}},
 edges:[...['web','mob'].map(k=>[k,'gw',{at:a.gw??.1,pk:1}]),...['kyc','screening','wallet','payout','acct'].map(k=>['gw',k,{at:a[k]??a.svc??.3,pk:1,c:'white'}]),...['kyc','screening','wallet','payout','acct','notify','partners'].map((k,i)=>[k,'kafka',{at:a.kafka??.4,dur:1.5+i*.13}]),...['audit','ana','rt'].map((k,i)=>['kafka',k,{at:a.go??.5,dur:1.6+i*.2,c:['teal','blue','lime'][i]}])],...o}};
