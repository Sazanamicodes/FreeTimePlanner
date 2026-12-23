import test from "node:test";
import assert from "node:assert/strict";
import {readFile} from "node:fs/promises";
const source = await readFile(new URL("../src/FreeTimePlanner.Client/wwwroot/session.js", import.meta.url), "utf8");
let serial = 0;
const auth = (id="session-1") => ({accessToken:"test-access",refreshToken:"test-refresh",email:"me@example.com",clientSessionId:id,refreshAtUnixMs:9e12});
async function setup(t) {
    const originals = Object.fromEntries(["Date","document","window","sessionStorage","setTimeout","clearTimeout"].map(k=>[k,globalThis[k]]));
    let now=1_000_000, nextTimer=1;
    const timers=new Map(), rows=new Map(), notifications=[], modules=[];
    const target = () => {
        const listeners=new Map();
        return {addEventListener:(type,fn)=>{if(!listeners.has(type))listeners.set(type,new Set());listeners.get(type).add(fn);},
            removeEventListener:(type,fn)=>listeners.get(type)?.delete(fn),fire:(type,event={})=>{for(const fn of [...(listeners.get(type)||[])])fn(event);}};
    };
    const doc=target(),win=target();doc.baseURI="https://example.com/FreeTimePlanner/";
    const storage={blocked:false,getItem:k=>rows.get(k)??null,setItem(k,v){if(this.blocked)throw Error("Storage blocked");rows.set(k,v);},removeItem:k=>rows.delete(k)};
    globalThis.Date=class extends originals.Date{static now(){return now;}};
    Object.assign(globalThis,{document:doc,window:win,sessionStorage:storage,setTimeout:(fn,delay)=>{const id=nextTimer++;timers.set(id,{fn,at:now+delay});return id;},clearTimeout:id=>timers.delete(id)});
    const receiver={invokeMethodAsync:(name,id)=>{notifications.push({name,id});return Promise.resolve();}};
    async function load() {
        const module=await import(`data:text/javascript;base64,${Buffer.from(source).toString("base64")}#${serial++}`);
        modules.push(module);
        const restored=module.initialize(receiver,"https://example.supabase.co");
        return {module,restored};
    }
    function advance(ms,runTimers=true) {
        const end=now+ms;
        if(runTimers) while(true) {
            const due=[...timers].filter(([,v])=>v.at<=end).sort((a,b)=>a[1].at-b[1].at)[0];
            if(!due)break;
            timers.delete(due[0]);now=due[1].at;due[1].fn();
        }
        now=end;
    }
    t.after(()=>{for(const m of modules)m.dispose();for(const [k,v]of Object.entries(originals)){if(v===undefined)delete globalThis[k];else globalThis[k]=v;}});
    return {rows,storage,notifications,doc,win,advance,load,...await load()};
}
test("refresh restores sign-in without extending its existing idle deadline",async t=>{
    const e=await setup(t);e.module.start(auth());e.advance(120_000);e.module.dispose();
    const refreshed=await e.load();assert.equal(refreshed.restored.auth.email,"me@example.com");
    e.advance(180_000);assert.equal(refreshed.module.isActive(),false);assert.equal(e.rows.size,0);assert.equal(e.notifications.length,1);
});
test("user interaction renews the five-minute idle window",async t=>{
    const e=await setup(t);e.module.start(auth());e.advance(240_000);e.doc.fire("pointerdown",{isTrusted:true});
    e.advance(240_000);assert.equal(e.module.isActive(),true);e.advance(60_000);assert.equal(e.module.isActive(),false);
});
test("background token rotation does not count as user activity",async t=>{
    const e=await setup(t);e.module.start(auth());e.advance(240_000);
    assert.equal(e.module.replaceTokens({...auth(),refreshToken:"new-test-refresh"}),true);
    e.advance(60_000);assert.equal(e.module.isActive(),false);
});
test("expired background tab cannot be revived by its first click",async t=>{
    const e=await setup(t);e.module.start(auth());e.advance(360_000,false);
    e.doc.fire("visibilitychange");e.doc.fire("pointerdown",{isTrusted:true});
    assert.equal(e.module.isActive(),false);assert.equal(e.notifications.length,1);assert.equal(e.rows.size,0);
});
test("corrupted stored credentials are discarded",async t=>{
    const e=await setup(t);e.module.start(auth());const key=[...e.rows.keys()][0];e.module.dispose();e.rows.set(key,"broken json");
    const refreshed=await e.load();assert.equal(refreshed.restored.auth,null);assert.equal(e.rows.size,0);
});
test("stale logout cannot remove a newer sign-in",async t=>{
    const e=await setup(t);e.module.start(auth("old"));e.module.start(auth("new"));e.module.clear("old");
    assert.equal(e.module.isActive(),true);e.module.clear("new");assert.equal(e.module.isActive(),false);
    const refreshed=await e.load();assert.equal(refreshed.restored.auth,null);
});
test("untrusted synthetic events do not keep a session alive",async t=>{
    const e=await setup(t);e.module.start(auth());e.advance(240_000);e.doc.fire("keydown",{isTrusted:false});
    e.advance(60_000);assert.equal(e.module.isActive(),false);
});
test("a backward clock change cannot extend the idle deadline",async t=>{
    const e=await setup(t);e.module.start(auth());e.advance(-1,false);assert.equal(e.module.isActive(),false);
});
test("empty new-tab storage does not restore sign-in",async t=>{
    const e=await setup(t);e.module.start(auth());e.module.dispose();e.rows.clear();
    const fresh=await e.load();assert.equal(fresh.restored.auth,null);assert.equal(fresh.module.isActive(),false);
});
test("failed storage write cannot leave an active untracked session",async t=>{
    const e=await setup(t);e.storage.blocked=true;assert.throws(()=>e.module.start(auth()),/Storage blocked/);assert.equal(e.module.isActive(),false);
});
