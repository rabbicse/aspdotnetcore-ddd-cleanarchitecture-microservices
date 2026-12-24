// Shared parts of the vertical Shorts (vs-*.mjs): 1080×1920, content between y≈540 and y≈1390 (the player covers the rest).
import {KC} from './kit.mjs';export {KC};
export const vertical=true,X=60,W=960,Y=500;
export const S=(id,ch,title,sub,say,v,o={})=>({id,ch,title,sub,say,v,lead:.3,...o});
export const end=ch=>S('end',ch,'System design of a {green!digital wallet}','Open source · .NET 10 · Go · Kafka',
 ['The full system design is thirty-five minutes long, on my channel. And all of the code is open source.'],
 [{t:'cards',x:X,y:620,w:W,h:700,cols:1,hs:44,ts:30,items:[{c:'amber',k:'Watch next',h:'The full system design',t:'35 minutes, on this channel',at:.1},{c:'cyan',k:'Open source',h:'github.com/rabbicse',t:'aspdotnetcore-ddd-cleanarchitecture-microservices',at:.45}]}],{tail:2.2});
