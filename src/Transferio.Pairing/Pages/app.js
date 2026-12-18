"use strict";
const $ = id => document.getElementById(id);
const block = 1024*1024, small = 8*block, quota = 32*block;
const file = $("files"), msg = $("draft"), chat = $("chat"), list = $("transfers");
const empty = () => ({ entries:[], hidden:[], decisions:{}, meta:{}, pending:null, draft:"", ended:false });
let data = empty(), active=false, stopped=!!data.ended, alive=true, code="", confirmed=false, polling=false, sending=false;
let mayEnterManually=false, waitingForManual=false;
const manual=$("manual"), manualCode=$("manualCode"), manualSubmit=$("manualSubmit");
let auto=false, switching=false, rows=[], historyKind="file", lastFiles="", lastHistory="", lastMsgs="", previewUrl, runningUpload=false, generation=0;
const sources=new Map(), downloads=new Set(), failures=new Map(), byteProgress=new Map(), renders=new Map();
const wait = n => new Promise(r=>setTimeout(r,n));
const say = t => { $("notice").textContent=t; };
// File/history/pending data stay in memory. Only an unsent draft may recover via ciphertext for this verified PC session.
const store = () => {};
const bytes = n => n<1024 ? n+" B" : n<block ? (n/1024).toFixed(1)+" KiB" : (n/block).toFixed(1)+" MiB";
function pref(key,fallback){try{return localStorage.getItem("transferio."+key) ?? fallback;}catch{return fallback;}}
function setPref(key,value){try{localStorage.setItem("transferio."+key,value);}catch{/* settings last only this visit */}}
function applyTheme(t){if(!["light","dark","system"].includes(t))t="system";document.documentElement.dataset.theme=t;$("theme").value=t;}
applyTheme(pref("theme","system"));$("theme").onchange=()=>{applyTheme($("theme").value);setPref("theme",$("theme").value);};
$("auto").checked=false;
msg.value=data.draft||"";msg.oninput=()=>{data.draft=msg.value;draftRevision++;removeDraftCipher();if(draftKey)void saveDraft(draftKey,generation,draftRevision);else void recoverDraft();};msg.onkeydown=e=>{if((e.ctrlKey||e.metaKey)&&e.key==="Enter"&&!e.isComposing){e.preventDefault();$("send").click();}};
function node(tag, val, cls){const e=document.createElement(tag);if(val!=null)e.textContent=val;if(cls)e.className=cls;return e;}
function button(label,action){const b=node("button",label);b.type="button";b.onclick=()=>Promise.resolve(action()).catch(()=>say("That action did not complete. Try again."));return b;}
function openHistory(kind){if(!$("history").open){historyKind=kind;$("history").open=true;}}
function pane(text){$("filesPane").hidden=text;$("textPane").hidden=!text;$("textTab").setAttribute("aria-pressed",String(text));$("filesTab").setAttribute("aria-pressed",String(!text));}
$("filesTab").onclick=()=>pane(false);$("textTab").onclick=()=>pane(true);$("hf").onclick=()=>{historyKind="file";renderHistory();};$("ht").onclick=()=>{historyKind="text";renderHistory();};
const cachedBlobs = new Map(), receiveControllers = new Map();let cachedSize=0;
async function cached(id,blob,forget=false){
 if(forget){const old=cachedBlobs.get(id);if(old){cachedSize-=old.size;cachedBlobs.delete(id);}return null;}
 if(!blob)return cachedBlobs.get(id)||null;
 if(blob.size>small)return null;const old=cachedBlobs.get(id);if(old){cachedBlobs.delete(id);cachedSize-=old.size;}
 while(cachedSize+blob.size>quota&&cachedBlobs.size){const key=cachedBlobs.keys().next().value;cachedSize-=cachedBlobs.get(key).size;cachedBlobs.delete(key);}
 cachedBlobs.set(id,blob);cachedSize+=blob.size;return null;
}
async function req(path, body, opt={}) {
  const args={method:body===undefined?"GET":"POST",cache:"no-store",credentials:"same-origin",redirect:"error",signal:AbortSignal.timeout(20000),...opt};
  if(body!==undefined){args.body=JSON.stringify(body);args.headers={"Content-Type":"application/json","X-Transferio":"1",...args.headers};}
  return fetch(path,args);
}
async function act(path,body={}){const r=await req(path,body);if(!r.ok)throw Error("refused");return r;}
const draftSlot="transferio.draft.v1", draftContext=new TextEncoder().encode("Transferio browser draft v1");
const maxDraft=8000, maxDraftEnvelope=65000;
let draftKey=null, draftLoading=false, draftRevision=0;
function readDraftCipher(){try{return sessionStorage.getItem(draftSlot);}catch{return null;}}
function removeDraftCipher(){try{sessionStorage.removeItem(draftSlot);}catch{/* storage unavailable */}}
function abandonDraft(){draftRevision++;draftKey=null;removeDraftCipher();}
function asBase64(bytes){let text="";for(const byte of bytes)text+=String.fromCharCode(byte);return btoa(text);}
function fromBase64(text){return Uint8Array.from(atob(text),ch=>ch.charCodeAt(0));}
function stillDraft(key,epoch,revision){return active&&!stopped&&key===draftKey&&epoch===generation&&revision===draftRevision&&!data.pending;}
async function saveDraft(key,epoch,revision){
 const value=data.draft;
 if(!stillDraft(key,epoch,revision)||!value||value.length>maxDraft)return;
 try{
   const nonce=crypto.getRandomValues(new Uint8Array(12));
   const encrypted=await crypto.subtle.encrypt({name:"AES-GCM",iv:nonce,additionalData:draftContext},key,new TextEncoder().encode(JSON.stringify(value)));
   if(stillDraft(key,epoch,revision))sessionStorage.setItem(draftSlot,JSON.stringify({n:asBase64(nonce),c:asBase64(new Uint8Array(encrypted))}));
 }catch{/* Unsupported or blocked browsers can still keep a draft in memory. */}
}
async function recoverDraft(){
 if(draftKey||draftLoading||!active||stopped||!globalThis.crypto?.subtle)return;
 const stored=readDraftCipher();if(stored===null&&!data.draft)return;
 const epoch=generation, revision=draftRevision;draftLoading=true;
 try{
   const response=await req("/api/draft-key",undefined,{headers:{"X-Transferio":"1"}});if(!response.ok)return;
   const payload=await response.json();
   if(epoch!==generation||!active||stopped||typeof payload.key!=="string"||payload.key.length!==44)return;
   const raw=fromBase64(payload.key);payload.key="";
   let key;
   try{if(raw.byteLength!==32)return;key=await crypto.subtle.importKey("raw",raw,"AES-GCM",false,["encrypt","decrypt"]);}
   finally{raw.fill(0);}
   if(epoch!==generation||!active||stopped)return;
   draftKey=key;
   if(stored===null||revision!==draftRevision||data.draft||data.pending){void saveDraft(key,epoch,draftRevision);return;}
   try{
     if(stored.length>maxDraftEnvelope)throw Error();
     const envelope=JSON.parse(stored);
     if(typeof envelope.n!=="string"||envelope.n.length!==16||typeof envelope.c!=="string")throw Error();
     const nonce=fromBase64(envelope.n), ciphertext=fromBase64(envelope.c);
     if(nonce.length!==12||ciphertext.length<16)throw Error();
     const plain=await crypto.subtle.decrypt({name:"AES-GCM",iv:nonce,additionalData:draftContext},key,ciphertext);
     const value=JSON.parse(new TextDecoder("utf-8",{fatal:true}).decode(plain));
     if(typeof value!=="string"||value.length>maxDraft)throw Error();
     if(stillDraft(key,epoch,revision)&&!data.draft)msg.value=data.draft=value;
   }catch{if(stillDraft(key,epoch,revision))removeDraftCipher();}
 }catch{/* Retry key fetch on a later authenticated poll; do not upload the draft. */}
 finally{draftLoading=false;}
}
function endpoint(id,op){return "/api/files/"+encodeURIComponent(id)+"/"+op;}
function item(x, arrived=false){
 if(data.hidden.includes(x.id))return;
 const old=data.entries.find(e=>e.id===x.id);
 if(old){if(Object.keys(x).every(k=>old[k]===x[k]))return;Object.assign(old,x);}
 else{data.entries.unshift(x);if(arrived)openHistory(x.kind);
   while(data.entries.length>100){const e=data.entries.pop();hideId(e.id);void cached(e.id,null,true);}}
 store();
}
function hideId(id){if(!data.hidden.includes(id)) data.hidden.push(id);if(data.hidden.length>512)data.hidden.shift();}
function remove(id){data.entries=data.entries.filter(e=>e.id!==id);hideId(id);store();void cached(id,null,true);renderHistory();}
function clip(value){
 navigator.clipboard?.writeText(value).then(()=>say("Copied."),()=>selectText(value)) ?? selectText(value);
}
function selectText(value){const box=node("textarea");box.value=value;box.readOnly=true;showViewer("Select and copy",box);box.select();}
function showViewer(label,content){if($("viewer").open)$("viewer").close();$("vtitle").textContent=label;$("preview").replaceChildren(content);$("viewer").showModal();}
$("closePreview").onclick=()=>$("viewer").close();$("viewer").onclose=()=>{$("preview").replaceChildren();if(previewUrl)URL.revokeObjectURL(previewUrl);previewUrl=null;};
function mime(name){const ext=name.toLowerCase().split(".").pop();return ({png:"image/png",jpg:"image/jpeg",jpeg:"image/jpeg",gif:"image/gif",webp:"image/webp",mp4:"video/mp4",webm:"video/webm",mp3:"audio/mpeg",wav:"audio/wav",ogg:"audio/ogg",pdf:"application/pdf",txt:"text/plain",md:"text/plain",csv:"text/plain",json:"text/plain",log:"text/plain"})[ext]||"";}
async function preview(e){
 const b=await cached(e.id) || sources.get(e.id);const type=mime(e.name);
 if(!b||!type||b.size>small){say("Preview unavailable. Open the saved copy in a compatible app.");return;}
 if(type==="text/plain"){showViewer(e.name,node("pre",(await b.slice(0,128*1024).text())+(b.size>128*1024?"\n[Preview truncated]":"")));return;}
 let v=node(type.startsWith("image/")?"img":type.startsWith("video/")?"video":type.startsWith("audio/")?"audio":"iframe");
 if(v.tagName==="IFRAME"){v.setAttribute("sandbox","");v.title="Sandboxed PDF preview";}
 else if(v.tagName==="IMG")v.alt=e.name;else v.controls=true;
 showViewer(e.name,v);previewUrl=URL.createObjectURL(new Blob([b],{type}));v.src=previewUrl;
}
function downloadLink(href,name){const a=node("a","Download "+name);a.href=href;a.download=name;a.rel="noopener noreferrer";return a;}
function downloadBlob(b,name){const url=URL.createObjectURL(new Blob([b],{type:"application/octet-stream"}));const a=downloadLink(url,name);document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(url),15000);}
function renderHistory(){
 const entries=data.entries;const key=JSON.stringify([historyKind,entries,active]);
 if(key===lastHistory)return;lastHistory=key;
 $("counts").textContent="("+entries.filter(e=>e.kind==="file").length+" files · "+entries.filter(e=>e.kind==="text").length+" texts)";
 $("hf").setAttribute("aria-pressed",String(historyKind==="file"));$("ht").setAttribute("aria-pressed",String(historyKind==="text"));
 const frag=document.createDocumentFragment();
 for(const e of entries.filter(x=>x.kind===historyKind)){
   const li=node("li");if(e.kind==="text"){li.append(node("div",e.text,"message"),node("small",e.sender+" · "+(e.delivered?"Delivered":"Sent"),"meta"),button("Copy",()=>clip(e.text)));}
   else{li.append(node("strong",e.name),node("small",e.sender+" · "+bytes(e.size)+" · "+e.status,"meta"));
     if(mime(e.name)&&e.size<=small)li.append(button("Preview",()=>preview(e)));
     if(e.sender==="PC")li.append(button("Save a copy",async()=>{const b=await cached(e.id);if(b){downloadBlob(b,e.name);return;}if(active&&rows.some(x=>x.id===e.id&&["Complete","Accepted"].includes(x.state))){handOff(e);return;}say("The bytes are no longer in this tab. Check your Downloads.");}));
     li.append(button("Find saved copy",async()=>{if(!window.showOpenFilePicker){say("Check your browser’s Downloads or the folder you chose.");return;}
       try{await showOpenFilePicker({startIn:"downloads",multiple:false});}catch{} }));
   }
   li.append(button("Remove from history",()=>remove(e.id)));frag.append(li);
 }
 $("entries").replaceChildren(frag);
}
function displayMessages(messages){
 const key=JSON.stringify(messages);if(key===lastMsgs)return;lastMsgs=key;
 const nodes=[];
 for(const m of messages){if(!m.id)continue;item({kind:"text",id:m.id,sender:m.sender,text:m.text,delivered:m.delivered===true},m.sender==="PC");
 const li=node("li");li.append(node("span",m.sender+": "+m.text,"message"),node("small",m.delivered?"Delivered":"Sent","meta"));nodes.push(li);}
 $("messages").replaceChildren(...nodes);
}
async function sendText(){
 if(!active||sending)return;const text=msg.value;
 if(!data.pending){if(!text.trim()||text.length>maxDraft)return;draftRevision++;removeDraftCipher();data.pending={id:crypto.randomUUID(),text};store();}
 sending=true;$("send").disabled=true;msg.disabled=true;$("delivery").textContent="Pending…";
 try{const r=await req("/api/send",data.pending);if(r.status===409||r.status===413||r.status===400){data.pending=null;$("delivery").textContent="Not accepted. Check the message length and session limits.";return;}
 if(!r.ok)throw Error();data.pending=null;msg.value=data.draft="";$("delivery").textContent="Sent to PC. Delivery appears in history when the desktop reads it.";}
 catch{$("delivery").textContent="Could not confirm sending. Retry uses the same message ID.";}
 finally{sending=false;$("send").disabled=!active;msg.disabled=!!data.pending;$("send").textContent=data.pending?"Retry":"Send to PC";store();void poll();}
}
$("send").onclick=sendText;
const terminal = s=>["Complete","Declined","Cancelled","Failed"].includes(s);
async function signatures(f){
 const out=[];for(let o=0;o<f.size;o+=block){const d=await crypto.subtle.digest("SHA-256",await f.slice(o,o+block).arrayBuffer());out.push(Array.from(new Uint8Array(d),b=>b.toString(16).padStart(2,"0")).join(""));}
 return Array.from(new Uint8Array(await crypto.subtle.digest("SHA-256",new TextEncoder().encode(out.join("")))),b=>b.toString(16).padStart(2,"0")).join("");
}
async function choose(files){
 const epoch=generation;
 try{const r=await req("/api/files");if(!r.ok)throw Error();const list=await r.json();if(epoch!==generation||!active)return;rows=list;}catch{say("Reconnect before choosing or resuming a file.");return;}
 for(const f of files){
   if(!active||generation!==epoch)return;
   if(f.size>128*block){say(f.name+" exceeds the 128 MiB limit.");continue;}
   try {
     const hashes=await signatures(f);if(!active||generation!==epoch)return;
     let id=Object.keys(data.meta).find(k=>data.meta[k].hashes===hashes&&data.meta[k].name===f.name&&data.meta[k].size===f.size&&!sources.has(k)&&!rows.some(x=>x.id===k&&terminal(x.state)));
     if(!id){const resumable=rows.find(r=>r.direction==="PhoneToPc"&&r.name===f.name&&r.size===f.size&&!terminal(r.state)&&!sources.has(r.id));if(resumable){if(!resumable.sourceFingerprint||resumable.sourceFingerprint!==hashes){say("That is not the original file. Choose the correct file or cancel the pending transfer.");continue;}id=resumable.id;data.meta[id]={name:f.name,size:f.size,hashes};}}
     if(!id){if(Object.keys(data.meta).length>=16){say("Session file limit reached. Start a new session.");continue;}
       id=crypto.randomUUID();data.meta[id]={name:f.name,size:f.size,hashes};store();}
     sources.set(id,f);failures.delete(id);void cached(id,f);
     const r=await req("/api/files",{id,name:f.name,size:f.size,sourceFingerprint:hashes});
     if(!r.ok){failures.set(id,"Offer was not accepted. Check the queue and session limits.");if(r.status>=400&&r.status<500&&!rows.some(x=>x.id===id)){delete data.meta[id];sources.delete(id);void cached(id,null,true);store();}}
   }catch{say("Could not confirm the offer. Reconnect and choose the same file to retry.");}
 }
 file.value="";await poll();
}
file.onchange=()=>choose([...file.files]);$("drop").ondragover=e=>{e.preventDefault();$("drop").classList.add("drag");};
$("drop").ondragleave=()=>$("drop").classList.remove("drag");$("drop").ondrop=e=>{e.preventDefault();$("drop").classList.remove("drag");void choose([...e.dataTransfer.files]);};
function later(fn){void Promise.resolve().then(fn).catch(()=>say("Connection interrupted; retry when both devices are connected."));}
async function uploadOne(){
 if(runningUpload||!active)return;runningUpload=true;let id, epoch=generation;
 try{
   for(const row of rows){
     if(row.direction!=="PhoneToPc"||row.state!=="Accepted"||failures.has(row.id))continue;
     let f=sources.get(row.id)||await cached(row.id);if(!f)continue;sources.set(row.id,f);id=row.id;
     const offset=row.offset;
     if(!Number.isSafeInteger(offset)||offset<0||offset>f.size){failures.set(id,"Unexpected offset. Cancel and start again.");continue;}
     let pos=offset;
     while(pos<f.size&&active&&epoch===generation){
       const end=Math.min(f.size,pos+block), part=f.slice(pos,end);
       const resp=await req(endpoint(id,"chunk")+"?offset="+pos,undefined,{method:"POST",headers:{"Content-Type":"application/octet-stream","X-Transferio":"1"},body:part});
       if(resp.status===409||resp.status===404)break;
       if(!resp.ok)throw Error("paused");const reply=await resp.json();
       if(reply.offset!==end)break;pos=end;byteProgress.set(id,pos);renderFiles();
     }
     if(pos===f.size&&active&&epoch===generation){const done=await req(endpoint(id,"finish"),{});if(!done.ok&&done.status!==409)throw Error("finish");}
     break;
   }
 }catch{if(id)byteProgress.delete(id);}
 finally{runningUpload=false;}
}
function handOff(row){
 const a=downloadLink(endpoint(row.id,"download"),row.name);
 // A browser-owned download does not prove that the user saved anything.
 a.target="_blank";document.body.append(a);a.click();a.remove();
 item({id:row.id,kind:"file",name:row.name,size:row.size,sender:"PC",status:"Handed to browser · check Downloads"},true);
 say("Check your browser’s Downloads if no save dialog appeared.");renderHistory();
}
async function streamTo(row, writer){
 let pos=0;const pieces=[];const epoch=generation;
 const controller=new AbortController();receiveControllers.set(row.id,controller);
 try{for(;;){
   if(controller.signal.aborted||!active||epoch!==generation)throw Error("ended");
   const idle=new AbortController();const abort=()=>idle.abort();controller.signal.addEventListener("abort",abort,{once:true});
   let timer;const arm=()=>{clearTimeout(timer);timer=setTimeout(abort,20000);};arm();let hard=false;
   try{
     const res=await req(endpoint(row.id,"download"),undefined,{headers:pos?{Range:"bytes="+pos+"-"}:{},signal:idle.signal});
     if(pos>0 ? res.status!==206 || !(res.headers.get("Content-Range")||"").startsWith("bytes "+pos+"-") : !res.ok){hard=res.status<500&&res.status!==408&&res.status!==429;throw Error("range");}
     const reader=res.body.getReader();try{for(;;){arm();const part=await reader.read();clearTimeout(timer);if(part.done)break;
       if(epoch!==generation||pos+part.value.length>row.size){hard=true;throw Error("length");}
       if(writer){try{await writer.write(part.value);}catch(e){hard=true;throw e;}}else pieces.push(part.value);
       pos+=part.value.length;byteProgress.set(row.id,pos);renderFiles();
     }}finally{try{await reader.cancel();}catch{}reader.releaseLock();}
     if(pos!==row.size)throw Error("incomplete");break;
   }catch(e){if(hard||controller.signal.aborted||!active||epoch!==generation)throw e;say("Download paused. Keep the tab open to resume from the confirmed bytes.");await wait(1200);}
   finally{clearTimeout(timer);controller.signal.removeEventListener("abort",abort);}
 }}finally{receiveControllers.delete(row.id);}

 return writer?null:new Blob(pieces,{type:"application/octet-stream"});
}
async function accept(row, mode){
 if(downloads.has(row.id)||!active)return;downloads.add(row.id);let writer;
 try{
  let handle;
  if(mode==="save"){try{handle=await showSaveFilePicker({suggestedName:row.name});}catch(e){if(e.name==="AbortError")return;throw e;}}
  if(row.state==="Offered")await act(endpoint(row.id,"accept"));
  if(handle){
    writer=await handle.createWritable();await streamTo(row,writer);await writer.close();writer=null;
    item({id:row.id,kind:"file",name:row.name,size:row.size,sender:"PC",status:"Saved to chosen file"},true);
    try{await act(endpoint(row.id,"received"));}catch{say("Saved locally; the PC may not have received the completion notice.");}
  }else if(row.size<=small){
    const b=await streamTo(row,null);await cached(row.id,b);downloadBlob(b,row.name);
    item({id:row.id,kind:"file",name:row.name,size:row.size,sender:"PC",status:"Downloaded to tab · check browser Downloads"},true);
    // Receiver has all verified-length bytes in memory, but no OS save confirmation.
  }else{handOff(row);}
 }catch{if(writer)try{await writer.abort();}catch{}say("File receipt did not finish. Retry to save, or cancel.");}
 finally{downloads.delete(row.id);renderHistory();lastFiles="";renderFiles();void poll();}
}
function downloadActions(li,row){
 if(downloads.has(row.id)){li.append(node("span","Receiving…"));return;}
 if(window.showSaveFilePicker)li.append(button("Accept and save",()=>accept(row,"save")));
 li.append(button(row.state==="Offered"?"Accept and download":"Download again",()=>accept(row,"download")));
}
function renderFiles(){
 const key=JSON.stringify([rows,[...byteProgress],[...downloads],[...failures],[...sources.keys()],active]);if(key===lastFiles)return;lastFiles=key;
 const frag=document.createDocumentFragment();
 for(const row of rows){
  const li=node("li");li.dataset.id=row.id;li.append(node("strong",row.name));
  const n=byteProgress.has(row.id)?Math.max(byteProgress.get(row.id),row.offset):row.offset;
  li.append(node("small",(row.direction==="PhoneToPc"?"To PC":"From PC")+" · "+row.state+" · "+bytes(row.size),"meta"));
  if(row.state==="Accepted"&&(row.direction==="PhoneToPc"||byteProgress.has(row.id))){const p=node("progress");p.max=Math.max(1,row.size);p.value=n;p.setAttribute("aria-label",row.name+" progress");li.append(p,node("small",bytes(n)+" of "+bytes(row.size)));}
  if(row.direction==="PcToPhone"&&["Offered","Accepted"].includes(row.state)){
    downloadActions(li,row);
    if(row.state==="Offered")li.append(button("Decline",async()=>{await act(endpoint(row.id,"decline"));await poll();}));
  }
  if(row.direction==="PhoneToPc"&&!terminal(row.state)&&!sources.has(row.id))li.append(node("p","If recovery does not resume, choose the same file again. Its contents must match."));
  if(failures.has(row.id))li.append(node("p",failures.get(row.id)));
  if(!terminal(row.state))li.append(button("Cancel",async()=>{receiveControllers.get(row.id)?.abort();await act(endpoint(row.id,"cancel"));await poll();}));
  frag.append(li);
 }
 list.replaceChildren(frag);
}
async function fileState(){
 const epoch=generation;const resp=await req("/api/files");if(!resp.ok)throw Error();
 const updated=await resp.json();if(epoch!==generation||!active||stopped)return;rows=updated;if(!Array.isArray(rows))throw Error();
 for(const row of rows){
  if(row.state==="Complete"){
   if(!data.entries.some(e=>e.id===row.id))item({kind:"file",id:row.id,name:row.name,size:row.size,sender:row.direction==="PcToPhone"?"PC":"Phone",status:"Delivered"},row.direction==="PcToPhone");
   if(row.direction==="PhoneToPc"&&sources.has(row.id)){sources.delete(row.id);}
  }
  if(row.direction==="PcToPhone"&&row.state==="Offered"&&!Object.hasOwn(data.decisions,row.id)){
    data.decisions[row.id]=auto&&!switching?"auto":"manual";store();
    if(data.decisions[row.id]==="auto")later(()=>accept(row,"auto"));
  }
 }
 // Resubmit offers only for this authenticated tab that have no server row, using the same immutable ID.
 for(const [id,meta] of Object.entries(data.meta)){if(!rows.some(r=>r.id===id)&&!failures.has(id)){
   const f=sources.get(id)||await cached(id);if(!f)continue;sources.set(id,f);
   const response=await req("/api/files",{id,name:meta.name,size:meta.size,sourceFingerprint:meta.hashes});
   if(!response.ok&&response.status>=400&&response.status<500)failures.set(id,"Offer refused for this session.");}}
 renderFiles();later(uploadOne);
}
$("auto").onchange=async()=>{
 const desired=$("auto").checked;switching=true;$("auto").disabled=true;auto=false;
 try{
 if(desired){const r=await req("/api/files");if(!r.ok)throw Error();for(const x of await r.json()){if(x.direction==="PcToPhone"&&x.state==="Offered")data.decisions[x.id]="manual";}store();}
 auto=desired;say(auto?"Only future file offers will be accepted automatically.":"New files will wait for your decision.");
 }catch{say("Could not update automatic receipt. Retry after reconnecting.");}
 finally{$("auto").checked=auto;$("auto").disabled=false;switching=false;}
};
function showManual(){
 abandonDraft();
 waitingForManual=true;manual.hidden=false;$("reset").hidden=true;
 $("status").textContent="No active pairing. Use an invitation from your PC.";
}
function hideManual(){
 waitingForManual=false;manual.hidden=true;manualCode.value="";$("reset").hidden=false;
}
addEventListener("pagehide",()=>{manualCode.value="";});
manualCode.oninput=()=>{$("manualResult").textContent="";};
$("manualForm").onsubmit=async e=>{
 e.preventDefault();if(!waitingForManual||manualSubmit.disabled||!/^[0-9]{8}$/.test(manualCode.value))return;
 const entry=manualCode.value;manualCode.value="";manualSubmit.disabled=manualCode.disabled=true;
 $("manualResult").textContent="Checking the invitation.";
 try{
   await act("/api/claim-manual",{code:entry});
   mayEnterManually=false;$("manualResult").textContent="";hideManual();await poll();
 }catch{
   $("manualResult").textContent="Code not accepted. Check the Windows app or ask for a new invitation.";
 }finally{
   manualSubmit.disabled=manualCode.disabled=false;if(waitingForManual)manualCode.focus();
 }
};
function disconnected(message){hideManual();abandonDraft();msg.value=data.draft="";active=false;generation++;for(const c of receiveControllers.values())c.abort();stopped=true;data.ended=true;store();$("status").textContent=message;$("verify").hidden=chat.hidden=true;$("disconnect").hidden=true;$("code").textContent="";$("messages").replaceChildren();$("transfers").replaceChildren();rows=[];sources.clear();renderHistory();}
async function poll(){
 if(stopped||polling||waitingForManual||!alive)return;polling=true;const epoch=generation;
 try{
 const r=await req("/api/state");if(epoch!==generation||stopped)return;if(r.status===401&&mayEnterManually){showManual();return;}if(r.status===401||r.status===503){disconnected("Session ended. Ask the PC for a new invitation.");return;}if(!r.ok)throw Error();
 const s=await r.json();if(epoch!==generation||stopped)return;mayEnterManually=false;active=s.phase==="Ready";$("verify").hidden=s.phase!=="Verify";chat.hidden=!active;$("disconnect").hidden=!(active||s.phase==="Verify");
 if(s.phase==="Verify"){code=s.code;$("code").textContent=code;$("status").textContent=confirmed?"Waiting for confirmation on your PC.":"Compare the digits on both screens.";}
 else if(active){$("status").textContent="Connected to your verified PC.";$("code").textContent="";void recoverDraft();displayMessages(s.messages);renderHistory();
  const ids=s.messages.filter(m=>m.sender==="PC"&&!m.delivered).map(m=>m.id);if(ids.length)await act("/api/messages/ack",{ids});
  await fileState();renderHistory();
 }else disconnected("This invitation is no longer active.");
 }catch{if(!stopped)$("status").textContent="Connection interrupted. Retrying while this tab stays open.";}
 finally{polling=false;}
}
$("confirm").onclick=async()=>{$("confirm").disabled=true;try{await act("/api/confirm",{code});confirmed=true;await poll();}catch{$("confirm").disabled=false;say("Could not confirm. Compare the digits and try again.");}};
$("disconnect").onclick=async()=>{try{await act("/api/disconnect");disconnected("Disconnected. History remains in this tab.");}catch{say("Could not confirm disconnect. Close the session on the PC.");}};
$("reset").onclick=async()=>{
 if(!window.confirm("End this session and clear this tab’s history and drafts? Saved files on disk are not deleted."))return;
 if(!stopped&&(active||code)){try{await act("/api/disconnect");}catch{say("Could not end the verified session. Disconnect from the PC before clearing this tab.");return;}}
 generation++;for(const id of new Set([...data.entries.map(x=>x.id),...Object.keys(data.meta)]))await cached(id,null,true);
 cachedBlobs.clear();cachedSize=0;data=empty();msg.value="";data.ended=true;store();lastHistory="";lastMsgs="";disconnected("Cleared. Scan a new invitation from the PC.");};
async function enter(){
 if(!isSecureContext||location.protocol!=="https:"){disconnected("Use trusted HTTPS. Never continue through a certificate warning.");return;}
 const token=new URLSearchParams(location.hash.slice(1)).get("invite");mayEnterManually=!token;
 if(location.hash){try{history.replaceState(null,"","/");}catch{disconnected("Could not clear the invite. Scan a fresh one.");return;}}
 if(token){abandonDraft();try{await act("/api/claim",{token});data.pending=null;data.meta={};data.decisions={};data.ended=false;data.draft=msg.value="";data.hidden=[];store();stopped=false;}
 catch{disconnected("Invalid, expired or already used invitation. Ask the PC for a new one.");return;}}
 if(stopped){disconnected("Disconnected. Ask the PC for a new invitation.");return;}
 if(data.pending){$("send").textContent="Retry";msg.disabled=true;}
 renderHistory();await poll();setInterval(()=>void poll(),1100);
}
enter();
