"use strict";
const app = document.getElementById("content"), nav = document.getElementById("nav"), banner = document.getElementById("message");
let session = null, pageId = 0, timer = 0, camera = null;
const fmt = new Intl.DateTimeFormat("tr-TR",{timeZone:"Europe/Istanbul",dateStyle:"short",timeStyle:"short"});
const clock = new Intl.DateTimeFormat("tr-TR",{timeZone:"Europe/Istanbul",hour:"2-digit",minute:"2-digit"});
const dateFmt = new Intl.DateTimeFormat("en-CA",{timeZone:"Europe/Istanbul",year:"numeric",month:"2-digit",day:"2-digit"});
const ops = {GIRIS:"Giriş Yap", CIKIS:"Çıkış Yap", MOLA_BASLAT:"Mola Başlat", MOLA_BITIR:"Molayı Bitir"};
const el=(tag,value,klass)=>{const n=document.createElement(tag); if(value!==undefined)n.textContent=value;if(klass)n.className=klass;return n;};
const time=x=>x?fmt.format(new Date(x)):"—";
const today=()=>{const p=Object.fromEntries(dateFmt.formatToParts(new Date()).map(x=>[x.type,x.value]));return p.year+"-"+p.month+"-"+p.day;};
const duration=seconds=>{const m=Math.max(0,Math.floor(Number(seconds||0)/60));return Math.floor(m/60)+" sa "+m%60+" dk";};
const diff=(a,b)=>a?Math.max(0,(new Date(b||Date.now())-new Date(a))/1000):0;
function info(text="",bad=false){banner.textContent=text;banner.className=bad?"error":"";}
function command(label,fn,primary=false){const b=el("button",label,primary?"primary":"");b.type="button";b.onclick=()=>Promise.resolve().then(fn).catch(err=>info(err.message,true));return b;}
let showInactive=false, presencePending=false, employeeSort="name", unreadMessages=0;
async function markPresence(){
    if(!session||document.hidden||presencePending)return;
    presencePending=true;
    try{
        await api("/presence","POST");
        const current=session;
        if(!current||current.passwordChangeRequired)return;
        const result=await api("/messages/unread");
        if(session===current){unreadMessages=result.count;refreshMailboxBadge();}
    }catch{}finally{presencePending=false;}
}
setInterval(markPresence,15000);
document.addEventListener("visibilitychange",markPresence);
function page(title,back){
    pageId++; clearTimeout(timer); if(camera){camera.reset();camera=null;}
    app.replaceChildren(el("h1",title)); nav.replaceChildren(); info();
    if(back)nav.append(command("Geri",back));
    if(session&&!session.passwordChangeRequired){
        const mailbox=command("✉",()=>messages(false));
        mailbox.id="mailbox";nav.append(mailbox);refreshMailboxBadge();
    }
    if(session?.role==="ADMIN"&&!session.passwordChangeRequired){
        const clockButton=command("◷",workTargets);
        clockButton.setAttribute("aria-label","Çalışma Saati Hedefleri");
        nav.append(clockButton);
    }
    if(session)nav.append(command("Oturumu kapat",signOut));
    return pageId;
}
function paragraph(text,holder=app){holder.append(el("p",text,"muted"));}
function card(title,text,holder=app){const c=el("div",undefined,"card");c.append(el("strong",title),el("p",text));holder.append(c);return c;}
async function api(path,method="GET",body,manualToken){
    const token=manualToken===undefined?session?.token:manualToken;const headers={};
    if(token)headers.Authorization="Bearer "+token;
    if(body!==undefined)headers["Content-Type"]="application/json";
    const res=await fetch("/v1"+path,{method,headers,body:body===undefined?undefined:JSON.stringify(body),cache:"no-store"});
    if(!res.ok){
        let reason="İşlem tamamlanamadı (HTTP "+res.status+").";
        try{const j=await res.json();reason=j.error||reason;}catch{}
        if(res.status===401 && manualToken===undefined && session){session=null;login();}
        throw Object.assign(new Error(reason),{status:res.status});
    }
    return res.status===204?null:await res.json();
}
function input(form,label,name,type="text",value="",choices=null){
    const line=el("label",label), id="input-"+name;line.htmlFor=id;
    const f=el(choices?"select":"input");f.id=id;f.name=name;f.required=true;
    if(choices){for(const pair of choices){const o=el("option",pair[1]);o.value=pair[0];f.append(o);}}
    else {f.type=type;f.value=value;if(type==="number"){f.step="any";}if(type==="password"){f.maxLength=150;}}
    form.append(line);
    if(type==="password"){
        const wrap=el("div",undefined,"password"), eye=command("",()=>{const show=f.type==="password";f.type=show?"text":"password";eye.setAttribute("aria-label",show?"Parolayı gizle":"Parolayı göster");eye.setAttribute("aria-pressed",String(show));});
        const svg=document.createElementNS("http://www.w3.org/2000/svg","svg");svg.setAttribute("viewBox","0 0 24 24");svg.setAttribute("aria-hidden","true");
        const p=document.createElementNS(svg.namespaceURI,"path");p.setAttribute("d","M12 5C7 5 3 8 1 12c2 4 6 7 11 7s9-3 11-7c-2-4-6-7-11-7zm0 12a5 5 0 110-10 5 5 0 010 10zm0-2a3 3 0 100-6 3 3 0 000 6z");svg.append(p);eye.append(svg);eye.setAttribute("aria-label","Parolayı göster");eye.setAttribute("aria-pressed","false");wrap.append(f,eye);form.append(wrap);
    } else form.append(f);
    return f;
}
function form(fields,label,submit){
    const f=el("form");for(const field of fields)input(f,...field);
    const b=el("button",label,"primary");b.type="submit";
    const row=el("div",undefined,"actions");row.append(b);f.append(row);
    f.onsubmit=async event=>{event.preventDefault();b.disabled=true;info();try{await submit(Object.fromEntries(new FormData(f)));}catch(e){info(e.message,true);}finally{b.disabled=false;}};
    app.append(f);return f;
}
function login(){
    page("Personel girişi");
    form([["Kullanıcı adı","username"],["Parola","password","password"]],"Giriş Yap",async data=>{
        try{session=await api("/login","POST",data,"");}
        catch(error){
            if(error.status===409||error.status===428){offerBrowserRelink(error.message);return;}
            throw error;
        }
        showInactive=false;employeeSort="name";unreadMessages=0;
        markPresence();
        if(session.passwordChangeRequired)changePassword(true);else home();
    });
    app.append(command("Bu Tarayıcıyı Bağla",()=>browserLink()));
    const ticket=new URLSearchParams(location.hash.slice(1)).get("pair");
    if(ticket){
        history.replaceState(null,"",location.pathname+location.search);
        browserLink(ticket);
    }
}
function offerBrowserRelink(message){
    const modal=el("dialog",undefined,"staff-menu");
    modal.setAttribute("aria-label","Cihaz bağlantısı");
    modal.append(el("h2","Cihaz Bağlantısı"),el("p",message));
    modal.append(command("Yeniden Bağlamak İçin Tıklayın",()=>{modal.close();browserLink();},true),
        command("Kapat",()=>modal.close()));
    modal.onclose=()=>modal.remove();document.body.append(modal);modal.showModal();
}
function browserLink(ticket=""){
    const id=page("Tarayıcıyı Bağla",login);
    paragraph("HTA'da Bağlı Cihazlar → Yeni Ekle bölümünden tek kullanımlık kod alın.");
    const f=form([["Bağlama kodu","ticket","text",ticket]],"Tarayıcıyı Bağla",async data=>{
        const model=(navigator.userAgent||"Web tarayıcısı").slice(0,150);
        await api("/devices/link","POST",{ticket:data.ticket.trim(),platform:"web",model},"");
        login();info("Tarayıcı bağlandı. Kullanıcı hesabınızla giriş yapabilirsiniz.");
    });
    const field=f.elements.ticket, wrap=el("div",undefined,"password"), video=el("video");
    video.hidden=true;video.muted=true;video.setAttribute("playsinline","");
    field.insertAdjacentElement("beforebegin",wrap);
    const scan=command("📷",async()=>{
        if(!navigator.mediaDevices?.getUserMedia||!window.ZXing)throw new Error("Kamera için güvenilen HTTPS ve kamera izni gerekir.");
        if(camera){camera.reset();camera=null;video.hidden=true;return;}
        const reader=new ZXing.BrowserQRCodeReader();camera=reader;video.hidden=false;
        try{
            await reader.decodeFromConstraints({video:{facingMode:"environment"},audio:false},video,result=>{
                if(!result||camera!==reader||pageId!==id)return;
                const code=pairingQrCode(result.getText());
                if(!code){info("HTA'daki cihaz bağlama QR kodunu okutun.",true);return;}
                camera=null;reader.reset();video.hidden=true;
                field.value=code;
                info("Bağlama kodu okundu.");field.focus();
            });
            if(pageId!==id)reader.reset();
        }catch(error){
            reader.reset();if(camera===reader)camera=null;video.hidden=true;throw error;
        }
    });
    scan.setAttribute("aria-label","Bağlama kodunu kamerayla okut");
    wrap.append(field,scan);f.insertBefore(video,f.lastElementChild);
}
function pairingQrCode(raw){
    const value=raw.trim();
    if(/^[A-Za-z0-9_-]{43}$/.test(value))return value;
    const pieces=value.split("|");
    if(pieces.length===4&&pieces[0]==="PTSET2"&&/^[A-Za-z0-9_-]{43}$/.test(pieces[3])){
        try{if(new URL(pieces[1]).origin===location.origin)return pieces[3];}catch{}
    }
    try{
        const url=new URL(value),ticket=new URLSearchParams(url.hash.slice(1)).get("pair");
        if(url.origin===location.origin&&ticket&&/^[A-Za-z0-9_-]{43}$/.test(ticket))return ticket;
    }catch{}
    return null;
}
async function signOut(){
    if(!confirm("Oturumu kapatmak istediğinizden emin misiniz?"))return;
    try{await api("/logout","POST");}catch{}
    session=null;login();
}
function changePassword(initial=false){
    page("Parola değiştir",initial?signOut:home);
    if(initial)paragraph("İlk giriş için geçici parolanı değiştir ve yeniden giriş yap.");
    form([["Mevcut parola","currentPassword","password"],["Yeni parola","newPassword","password"],["Yeni parola tekrar","confirmPassword","password"]],"Parolayı Kaydet",async d=>{
        if(!d.newPassword.trim())throw new Error("Yeni parola boş olamaz.");
        if(d.newPassword!==d.confirmPassword)throw new Error("Yeni parolalar eşleşmiyor.");
        await api("/password","POST",d);session=null;login();info("Parola değiştirildi. Yeni parolanla giriş yap.");
    });
}
function home(){
    if(!session){login();return;}
    if(session.passwordChangeRequired){changePassword(true);return;}
    if(session.role==="ADMIN"){admin();return;}
    const id=page("Personel Takip");
    personalWork(id);
    app.append(command("Parolamı Değiştir",()=>changePassword()));
}
function personalWork(id){
    const status=el("div"), actions=el("div",undefined,"actions");
    app.append(status,actions,command("Çalışma ve İzin Kayıtlarım",()=>report(null,today())));
    async function refresh(){
        if(pageId!==id)return;
        try{
            const d=await api("/work-status");if(pageId!==id)return;
            status.replaceChildren(el("h2","Hoş geldin "+d.fullName));
            let summary="Bugün henüz mesaiye başlamadın.";
            if(d.startUtc){
                const date=new Date(d.startUtc), now=new Date();
                const start=dateFmt.format(date)===dateFmt.format(now)?"Bugün saat "+clock.format(date)+"’da mesaiye başladın.":time(d.startUtc)+" tarihinde mesaiye başladın.";
                const ordinal=dateFmt.format(date)===dateFmt.format(now)&&d.shiftNumber>1
                    ?"\nBugün başlattığınız "+d.shiftNumber+". mesainiz.":"";
                summary=start+ordinal+(d.endUtc?"\nÇıkış "+time(d.endUtc):d.breakStartUtc?"\nMola başlangıcı "+time(d.breakStartUtc):"")+
                    "\n"+Math.floor(d.breakSeconds/60)+" dakika mola kullandın.\nToplam mesai "+duration(d.grossSeconds)+" (mola dahil)";
            }
            card("Mesai özeti",summary,status);
            actions.replaceChildren(...d.allowedOperations.map(op=>command(ops[op],()=>showQr(op),true)));
            info();
        }catch(e){if(pageId===id){actions.replaceChildren();info(e.message,true);}}
        if(pageId===id)timer=setTimeout(refresh,8000);
    }
    refresh();
}
function drawQr(canvas,value){
    const code=qrcode(0,"M");code.addData(value);code.make();
    const size=canvas.width,n=code.getModuleCount(),ctx=canvas.getContext("2d");
    const step=Math.floor(size/(n+8)),start=Math.floor((size-n*step)/2);
    ctx.fillStyle="#fff";ctx.fillRect(0,0,size,size);ctx.fillStyle="#152e28";
    for(let row=0;row<n;row++)for(let col=0;col<n;col++){
        if(code.isDark(row,col))ctx.fillRect(start+col*step,start+row*step,step,step);
    }
}
function showQr(operation){
    const id=page(ops[operation],home), canvas=el("canvas"), countdown=el("p");
    canvas.id="qrcode";canvas.width=270;canvas.height=270;canvas.setAttribute("aria-label","Personel işlem QR kodu");
    paragraph("QR kodunu işletmedeki okutucuya gösterin.");app.append(canvas,countdown);
    let expires=0, nextRead=0, busy=false;
    async function tick(){
        if(pageId!==id || busy)return;
        busy=true;
        try{
            const now=Date.now();
            if(now>=nextRead){const d=await api("/work-status");if(pageId!==id)return;if(!d.allowedOperations.includes(operation)){home();return;}nextRead=now+5000;}
            if(now>=expires){
                const requestStarted=Date.now();
                const d=await api("/qr","POST",{operation});if(pageId!==id)return;
                drawQr(canvas,d.qr);
                expires=requestStarted+Math.max(1,Math.min(5,Number(d.validForSeconds)||5))*1000;
            }
            countdown.textContent=Math.max(0,Math.ceil((expires-Date.now())/1000))+" saniye kaldı.";
        }catch(e){if(pageId===id)info(e.message,true);}
        finally{busy=false;if(pageId===id)timer=setTimeout(tick,1000);}
    }
    tick();
}
function scanner(){
    const id=page("Personel QR okut",session?home:login);
    const f=el("form"), key=input(f,"Okutucu eşleştirme anahtarı","device","password",sessionStorage.getItem("personelDevice")||"");
    const video=el("video");video.setAttribute("playsinline","");video.muted=true;app.append(f,video);
    async function submit(qr){
        const device=key.value.trim();
        if(!device)throw new Error("Okutucu anahtarını girin.");
        sessionStorage.setItem("personelDevice",device);
        const res=await api("/scan","POST",{qr},device);        if(pageId===id)info(ops[res.operation]+" kaydedildi · "+res.employee);
    }
    async function scanFront(onResult,requireFront=false){
        if(!navigator.mediaDevices?.getUserMedia || !window.ZXing)throw new Error("Kamera için güvenilen HTTPS bağlantısı ve kamera izni gerekir.");
        if(camera)camera.reset();const reader=new ZXing.BrowserQRCodeReader();camera=reader;
        let consumed=false;
        try{await reader.decodeFromConstraints({video:{facingMode:requireFront?{exact:"user"}:"user"},audio:false},video,result=>{
            if(!result || consumed || pageId!==id)return;consumed=true;reader.reset();camera=null;
            Promise.resolve().then(()=>onResult(result.getText())).catch(err=>{if(pageId===id)info(err.message,true);});
        });if(pageId!==id)reader.reset();}
        catch(error){reader.reset();if(camera===reader)camera=null;throw error;}
    }
    f.append(command("Tablet Anahtarı QR Kodunu Okut",()=>scanFront(value=>{
        const match=/^PTDEV1:([A-Za-z0-9_-]{43})$/.exec(value);
        if(!match || match[0]!==value)throw new Error("Yöneticinin oluşturduğu tablet anahtarı QR kodunu okutun.");
        sessionStorage.setItem("personelDevice",match[1]);
        key.value=match[1];
        info("Tablet anahtarı bu tarayıcı oturumu için kaydedildi.");
    },true)));
    f.append(command("Ön Kamerayı Aç",()=>{
        if(!key.value.trim())throw new Error("Okutucu anahtarını girin.");
        return scanFront(submit);
    },true));
    const code=input(f,"Barkod okuyucu veya QR metni","qr");code.required=false;
    const b=el("button","Kodu Kaydet");b.type="submit";f.append(b);
    f.onsubmit=async event=>{event.preventDefault();try{await submit(code.value.trim());code.value="";}catch(e){info(e.message,true);}};
}
function admin(){
    const id=page("Yönetim"), actions=el("div",undefined,"actions");
    actions.append(command("Kullanıcı Listesi ve Raporlar",employees,true),command("Performans Raporları",()=>performance(today())),command("Kullanıcı Oluştur",employee),
        command("Okutucu Eşleştir",pair),command("Parolamı Değiştir",()=>changePassword()));
    app.append(actions);
    if(session.canWork)personalWork(id);
}
function employeeActivity(person){
    if(!person.active)return "";
    if(person.leaveStartedDate&&person.leaveReturnDate){
        const days=Math.max(1,(Date.parse(today())-Date.parse(person.leaveStartedDate))/86400000+1);
        return " ("+days+" gündür izinde · Dönüş "+displayDate(person.leaveReturnDate).replaceAll(".","-")+")";
    }
    const start=person.breakStartedUtc||person.shiftStartedUtc;
    if(!start)return "";
    const minutes=Math.max(0,Math.floor((Date.now()-Date.parse(start))/60000));
    const hours=Math.floor(minutes/60), remainder=minutes%60;
    const elapsed=!hours?minutes+" dakikadır":!remainder?hours+" saattir":hours+" saat "+remainder+" dakikadır";
    return " ("+elapsed+" "+(person.breakStartedUtc?"molada":"mesaide")+")";
}
function employees(){
    const id=page("Personel listesi",admin), list=el("div"), check=el("input"), label=el("label");
    check.type="checkbox";check.checked=showInactive;
    label.append(check,document.createTextNode(" Pasif kullanıcıları gör"));
    const filters=el("div"), sort=input(filters,"Sırala","sort","select",employeeSort,
        [["name","İsme göre"],["leave","İzni yaklaşanlar"],["duty","Göreve göre"]]);
    app.append(filters,label,list);
    let serial=0;
    async function refresh(){
        const request=++serial;
        try{
            const rows=await api("/admin/employees?includeInactive="+showInactive+"&sort="+employeeSort);
            if(pageId!==id||serial!==request)return;
            list.replaceChildren();
            if(!rows.length)paragraph("Gösterilecek personel kaydı yok.",list);
            for(const person of rows){
                const role={ADMIN:"Yönetici",PERSONEL:"Personel"}[person.role]||"Hesap yok";
                const entry=card(person.fullName+employeeActivity(person),
                    "Personel no "+person.employeeNumber+" · "+role+(person.username?" · "+person.username:"")+(person.active?"":" · Pasif"),list);
                if(person.duty)entry.append(el("p","Görev · "+person.duty));
                if(person.upcomingLeaveDate)entry.append(el("p","Yaklaşan izin · "+displayDate(person.upcomingLeaveDate)));
                if(person.pendingLeaveCount>0)entry.append(el("p","İzin onayı bekliyor","pending-leave"));
                entry.append(el("p",person.online?"● Çevrimiçi":"● Çevrimdışı",person.online?"staff-online":"staff-offline"));
                const trigger=command(person.fullName+employeeActivity(person),()=>employeeMenu(person,refresh));
                trigger.className="staff-menu-trigger";
                trigger.setAttribute("aria-haspopup","dialog");
                entry.firstElementChild.replaceWith(trigger);
            }
        }catch(error){if(pageId===id&&serial===request)info(error.message,true);}
        if(pageId===id&&serial===request)timer=setTimeout(refresh,15000);
    }
    check.onchange=()=>{showInactive=check.checked;clearTimeout(timer);refresh();};
    sort.onchange=()=>{employeeSort=sort.value;clearTimeout(timer);refresh();};
    refresh();
}

function employeeMenu(person,refresh){
    const modal=el("dialog",undefined,"staff-menu");
    modal.setAttribute("aria-label",person.fullName+" işlemleri");
    modal.append(el("h2",person.fullName));
    function action(label,callback){
        modal.append(command(label,()=>{modal.close();return callback();}));
    }
    action("Çalışma ve İzin Raporu",()=>report(person.id,person.firstPendingLeaveDate||today()));
    action("Görevi Düzenle",()=>{
        page("Görevi Düzenle",employees);paragraph(person.fullName);
        const fields=form([["Görev","duty","text",person.duty||""]],"Kaydet",async data=>{
            await api("/admin/employees/"+person.id+"/duty","PUT",data);employees();
        });
        fields.elements.duty.maxLength=120;fields.elements.duty.required=false;
    });
    if((person.role!=="ADMIN"||session.canManageAdmins)&&person.username!=="admin"){
        if(person.username)action("Yeni Parola Belirle",()=>resetEmployeePassword(person));
        action(person.active?"Pasife Al":"Aktifleştir",async()=>{
            if(!confirm(person.fullName+(person.active?" pasife alınsın mı?":" aktifleştirilsin mi?")))return;
            await api("/admin/employees/"+person.id+"/active","PUT",{active:!person.active});
            await refresh();
        });
    }
    modal.append(command("Kapat",()=>modal.close()));
    modal.onclose=()=>modal.remove();
    document.body.append(modal);
    modal.showModal();
}

function resetEmployeePassword(person){
    page("Yeni Parola Belirle",employees);
    paragraph(person.fullName+" sonraki girişinde bu parolayı değiştirecek.");
    form([["Yeni geçici parola","password","password"]],"Kaydet",async data=>{
        if(!data.password.trim()||data.password.length>150)throw new Error("1–150 karakterlik parola girin.");
        await api("/admin/employees/"+person.id+"/password","PUT",data);
        employees();
        info("Geçici parola kaydedildi.");
    });
}function employee(){
    page("Kullanıcı oluştur",admin);
    const f=form([["Personel numarası","employeeNumber"],["Ad soyad","fullName"],["Görev","duty"],["İşe giriş tarihi","hireDate","date",today()],
        ["Kullanıcı adı","username"],["Geçici parola","temporaryPassword","password"]],"Kullanıcıyı Kaydet",async data=>{
        const {adminRole,scan,...fields}=data;
        const role=adminRole==="on"?"ADMIN":"PERSONEL";
        await api("/admin/employees","POST",{...fields,role,canWork:role==="ADMIN"&&scan==="on"});
        await employees();
        info(role==="ADMIN"?"Yönetici hesabı oluşturuldu.":"Personel hesabı oluşturuldu.");
    });
    f.elements.duty.required=false;f.elements.duty.maxLength=120;
    if(session.canCreateAdmins??session.canManageAdmins){
        const role=el("input"), scan=el("input");
        role.type=scan.type="checkbox";role.name="adminRole";scan.name="scan";scan.disabled=true;
        role.onchange=()=>{scan.disabled=!role.checked;if(scan.disabled)scan.checked=false;};
        const roleLabel=el("label"),scanLabel=el("label");
        roleLabel.append(role,document.createTextNode(" Yönetici hesabı"));
        scanLabel.append(scan,document.createTextNode(" Kendi mesaisini ve molalarını kaydedebilsin"));
        f.insertBefore(roleLabel,f.lastElementChild); f.insertBefore(scanLabel,f.lastElementChild);
    }
}function refreshMailboxBadge(){
    const button=document.getElementById("mailbox");
    if(!button)return;
    button.setAttribute("aria-label",unreadMessages?"Mesaj Kutusu, "+unreadMessages+" okunmamış mesaj":"Mesaj Kutusu");
    button.replaceChildren(document.createTextNode("✉"));
    if(unreadMessages>0)button.append(el("span",unreadMessages,"message-badge"));
}
async function messages(sent,before){
    const id=page(sent?"Gönderilen Mesajlar":"Mesaj Kutusu",home);
    if(session.role==="ADMIN"){
        app.append(command("Yeni Mesaj",composeMessage,true),command(sent?"Gelen Mesajlar":"Gönderilen Mesajlar",()=>messages(!sent)));
    }
    if(before)app.append(command("En Yeni Mesajlar",()=>messages(sent)));
    const rows=await api((sent?"/admin/messages":"/messages")+(before?"?before="+before:""));
    if(pageId!==id)return;
    if(!rows.length)paragraph("Gösterilecek mesaj yok.");
    for(const entry of rows){
        const item=card((!sent&&!entry.readUtc?"● ":"")+entry.subject,(sent?"":entry.sender+" · ")+time(entry.sentUtc));
        item.append(command("Mesajı Aç",()=>openMessage(entry,sent,before)));
    }
    if(rows.length===50)app.append(command("Daha Eski Mesajlar",()=>messages(sent,rows[49].id)));
}
async function openMessage(entry,sent,before){
    const current=pageId, path=(sent?"/admin/messages/":"/messages/")+entry.id;
    if(!sent){
        await api(path+"/read","POST");
        if(pageId!==current)return;
        if(!entry.readUtc)unreadMessages=Math.max(0,unreadMessages-1);
    }
    const id=page(entry.subject,()=>messages(sent,before));
    card((sent?"":entry.sender+" · ")+time(entry.sentUtc),entry.body);
    app.append(command(sent?"Mesajı Herkesten Sil":"Mesajı Sil",async()=>{
        if(!confirm(sent?"Mesaj tüm alıcıların kutusundan kaldırılsın mı?":"Mesaj kutunuzdan kaldırılsın mı?"))return;
        await api(path,"DELETE");await messages(sent,before);
    }));
    if(sent){
        const receipts=await api(path+"/receipts");
        if(pageId!==id)return;
        app.append(el("h2","Alıcılar ve Okundu Bilgisi"));
        for(const receiver of receipts)
            card(receiver.fullName,receiver.username+" · "+(receiver.readUtc?"Okundu · "+time(receiver.readUtc):"Okunmadı"));
    }
}
async function composeMessage(){
    const id=page("Yeni Mesaj",()=>messages(true)), recipients=await api("/admin/messages/recipients");
    if(pageId!==id)return;
    const f=form([["Alıcı türü","audience","select","all",[["all","Toplu mesaj"],["one","Bireysel mesaj"]]],
        ["Alıcı","recipientId","select","",recipients.map(p=>[String(p.id),p.fullName+" · "+p.username])],
        ["Konu","subject"]],"Gönder",async data=>{
        const body=f.elements.body.value;
        if(!body.trim()||!data.subject.trim()||(data.audience==="one"&&!data.recipientId))throw new Error("Alıcı, konu ve mesajı kontrol edin.");
        const result=await api("/admin/messages","POST",{subject:data.subject,body,audience:data.audience,
            recipientId:data.audience==="one"?Number(data.recipientId):null,includeAdmins:data.includeAdmins==="on"});
        await messages(true);info(result.recipientCount+" alıcıya mesaj gönderildi.");
    });
    f.elements.subject.maxLength=120;
    const label=el("label"), admins=el("input"), body=el("textarea"), bodyLabel=el("label","Mesaj");
    admins.type="checkbox";admins.name="includeAdmins";label.append(admins,document.createTextNode(" Yöneticileri dahil et"));
    body.name="body";body.maxLength=3000;body.rows=5;body.required=true;bodyLabel.append(body);
    f.insertBefore(label,f.lastElementChild);f.insertBefore(bodyLabel,f.lastElementChild);
    const recipient=f.elements.recipientId, caption=recipient.previousElementSibling;
    function audience(){
        const individual=f.elements.audience.value==="one";
        recipient.hidden=!individual;recipient.required=individual;label.hidden=individual;
        if(caption)caption.hidden=!individual;
    }
    f.elements.audience.onchange=audience;audience();
}
function pair(){
    const id=page("Okutucu eşleştir",admin);let pairingCard;
    form([["Okutucu adı","name"]],"Eşleştirme Anahtarı Oluştur",async data=>{
        const res=await api("/admin/devices","POST",data);
        if(pageId!==id)return;
        if(!/^[A-Za-z0-9_-]{43}$/.test(res.key))throw new Error("API geçerli bir tablet anahtarı döndürmedi.");
        if(pairingCard)pairingCard.remove();
        const c=card("Okutucu anahtarı","Tablette Ayarlar → Tablet Anahtarı QR Kodunu Okut düğmesine basın.");
        pairingCard=c;
        const canvas=el("canvas");canvas.id="qrcode";canvas.width=270;canvas.height=270;
        canvas.setAttribute("aria-label","Tablet anahtarı QR kodu");
        drawQr(canvas,"PTDEV1:"+res.key);
        c.append(canvas,el("output",res.key));
        c.append(command("Anahtarı Bu Tarayıcıda Kullan",()=>{sessionStorage.setItem("personelDevice",res.key);scanner();}));
    });
}
const displayDate=iso=>iso.split("-").reverse().join(".");
function leaveDate(text){
    const found=/^(\d{2})\.(\d{2})\.(\d{4})$/.exec(text.trim());
    if(!found)throw new Error("Tarihi Gün.Ay.Yıl biçiminde girin. Örnek 06.12.2026.");
    const [,day,month,year]=found;
    const iso=year+"-"+month+"-"+day, stamp=Date.parse(iso+"T00:00:00Z");
    if(!Number.isFinite(stamp)||year<1900||year>9998||new Date(stamp).toISOString().slice(0,10)!==iso)
        throw new Error("Geçerli bir tarih girin.");
    return {iso,stamp};
}
function leaveRange(first,last){
    const start=leaveDate(first),end=leaveDate(last);
    const days=(end.stamp-start.stamp)/86400000+1;
    if(days<1||days>99999)throw new Error("Başlangıç ve bitiş tarihlerini kontrol edin.");
    return {startDate:start.iso,endDate:end.iso,days};
}
function performancePie(holder,title,rows,metric,leaderLabel){
    const slices=rows.filter(row=>row[metric]>0).sort((a,b)=>b[metric]-a[metric]);
    const total=slices.reduce((sum,row)=>sum+row[metric],0);
    const section=card(title,total?"":"Bu dönem için süre kaydı yok.",holder);
    if(!total)return;
    const canvas=el("canvas",undefined,"performance-pie");
    canvas.width=canvas.height=250;canvas.setAttribute("aria-hidden","true");
    section.append(canvas);
    const ctx=canvas.getContext("2d"), legend=el("ul",undefined,"pie-legend");
    const first=slices[0], tied=slices.filter(row=>row[metric]===first[metric]).length;
    section.append(el("p",leaderLabel+" · "+first.fullName+(tied>1?" ve aynı süreye sahip "+(tied-1)+" çalışan":"")+" · "+duration(first[metric])));
    let start=-Math.PI/2;
    const percent=new Intl.NumberFormat("tr-TR",{style:"percent",maximumFractionDigits:1});
    for(const row of slices){
        const share=row[metric]/total,end=start+share*2*Math.PI;
        const color="hsl("+((row.id*137.508)%360)+",65%,39%)";
        ctx.beginPath();ctx.moveTo(125,125);ctx.arc(125,125,117,start,end);ctx.closePath();ctx.fillStyle=color;ctx.fill();
        start=end;
        const item=el("li"), marker=el("span",undefined,"pie-swatch");
        marker.style.backgroundColor=color;
        item.append(marker,document.createTextNode(row.fullName+" · "+duration(row[metric])+" · "+percent.format(share)));
        legend.append(item);
    }
    section.append(legend);
}
async function workTargets(){
    const id=page("Çalışma Saati Hedefleri",home), values=await api("/admin/targets");
    if(pageId!==id)return;
    paragraph("Boş hedeflerde günlük 9, haftalık 45 saat kullanılır. Aylık hedef boşsa haftalık hedef × 52 ÷ 12 hesaplanır.");
    const f=form([["Günlük saat","daily","number",values.daily??""],["Haftalık saat","weekly","number",values.weekly??""],
        ["Aylık saat","monthly","number",values.monthly??""]],"Hedefleri Kaydet",async data=>{
        const number=value=>value===""?null:Number(value);
        await api("/admin/targets","PUT",{daily:number(data.daily),weekly:number(data.weekly),monthly:number(data.monthly)});
        admin();info("Çalışma hedefleri kaydedildi.");
    });
    for(const name of ["daily","weekly","monthly"]){f.elements[name].required=false;f.elements[name].step="0.01";}
}
function excelMenu(selected){
    const modal=el("dialog",undefined,"staff-menu");
    modal.setAttribute("aria-label","Excel çalışma raporu");
    modal.append(el("h2","Excel Çalışma Raporu"));
    const area=el("div");
    for(const [period,title,type] of [["day","Günlük Çalışma Raporu","date"],["week","Haftalık Çalışma Raporu","week"],["month","Aylık Çalışma Raporu","month"]]){
        modal.append(command(title,()=>{
            area.replaceChildren();
            const picker=el("input");picker.type=type;picker.setAttribute("aria-label",title+" tarihi");
            if(type==="date")picker.value=selected;
            if(type==="month")picker.value=selected.slice(0,7);
            if(type==="week"&&picker.type!=="week"){picker.type="date";picker.value=selected;}
            area.append(picker,command("Excel İndir",async()=>{
                let date=picker.value;
                const isoWeek=/^(\d{4})-W(\d{2})$/.exec(date);
                if(isoWeek){
                    const jan4=new Date(Date.UTC(Number(isoWeek[1]),0,4));
                    jan4.setUTCDate(4-(jan4.getUTCDay()+6)%7+(Number(isoWeek[2])-1)*7);
                    date=jan4.toISOString().slice(0,10);
                }else if(/^\d{4}-\d{2}$/.test(date))date+="-01";
                if(!/^\d{4}-\d{2}-\d{2}$/.test(date)||!picker.validity.valid)throw new Error("Bir dönem seçin.");
                const response=await fetch("/v1/admin/performance/export?period="+period+"&date="+date,{
                    headers:{Authorization:"Bearer "+session.token},cache:"no-store"
                });
                if(!response.ok)throw new Error("Excel raporu indirilemedi.");
                const url=URL.createObjectURL(await response.blob()), link=el("a");
                link.href=url;link.download="Mesai-"+period+"-"+date+".xls";
                document.body.append(link);link.click();link.remove();setTimeout(()=>URL.revokeObjectURL(url),60000);
                modal.close();
            },true));
        }));
    }
    modal.append(area,command("Kapat",()=>modal.close()));
    modal.onclose=()=>modal.remove();document.body.append(modal);modal.showModal();
}
async function performance(date){
    const id=page("Performans Raporları",admin);
    nav.append(command("Excel ↓",()=>excelMenu(date),true));
    const filters=el("form");app.append(filters);
    const month=input(filters,"Ay","month","month",date.slice(0,7));
    filters.onsubmit=e=>e.preventDefault();
    month.onchange=()=>{if(month.value)performance(month.value+"-01").catch(e=>info(e.message,true));};
    const result=await api("/admin/performance?date="+encodeURIComponent(date));
    if(pageId!==id)return;
    const people=result.employees,days=result.days.filter(day=>day.employees>0);
    const work=people.reduce((sum,p)=>sum+p.workSeconds,0);
    const breaks=people.reduce((sum,p)=>sum+p.breakSeconds,0),open=people.reduce((sum,p)=>sum+p.openShifts,0);
    card("Aylık Ekip Özeti",people.filter(p=>p.workedDays>0).length+" / "+people.length+" çalışan mesai yaptı"+
        "\nMesai (mola dahil) "+duration(work)+" · Mola "+duration(breaks)+" · Açık mesai "+open);
    paragraph("Yeşil mola dışındaki süreyi, turuncu mola süresini gösterir. Sürelere tamamlanan mesailer dahildir.");
    performancePie(app,"Aylık Toplam Mesai Payı",people,"workSeconds","En uzun mesai");
    const calendar=el("div"),daily=el("div");
    const current=today();
    const hasWork=date=>days.some(day=>day.date===date&&day.employees>0);
    app.append(calendar,daily);
    function drawDay(selected){
        calendar.replaceChildren(monthCalendar(selected,hasWork,drawDay,undefined,hasWork));
        daily.replaceChildren(el("h2","Günlük Dağılım · "+displayDate(selected)));
        const chosen=days.find(day=>day.date===selected), list=chosen?.breakdown||[];
        performancePie(daily,"Günlük Mesai Payı",list,"workSeconds","En uzun mesai");
        performancePie(daily,"Günlük Mola Payı",list,"breakSeconds","En çok mola yapan");
    }
    if(days.length)drawDay(hasWork(current)?current:days[days.length-1].date);
    else paragraph("Bu ay için günlük mesai kaydı yok.");
    function chart(title,rows,label,details){
        app.append(el("h2",title));
        const max=rows.reduce((value,row)=>Math.max(value,row.workSeconds),1);
        for(const row of rows){
            const entry=card(label(row),details(row)+" · Mesai "+duration(row.workSeconds)+" · Mola "+duration(row.breakSeconds));
            const bar=el("div",undefined,"performance-bar");
            bar.setAttribute("aria-hidden","true");
            for(const [name,amount] of [["net",Math.max(0,row.workSeconds-row.breakSeconds)],["break",row.breakSeconds]]){
                const segment=el("span",undefined,name);
                segment.style.width=(100*amount/max)+"%";
                bar.append(segment);
            }
            entry.append(bar);
        }
    }
    chart("Çalışana Göre Çalışma ve Mola",people,p=>p.fullName+(p.active?"":" · Pasif"),p=>p.workedDays+" çalışılan gün · "+p.openShifts+" açık mesai");
    if(days.length)chart("Günlük Ekip Çalışması",days,d=>displayDate(d.date),d=>d.employees+" çalışan");
}
function turkeyDate(value){
    const parts=Object.fromEntries(dateFmt.formatToParts(value).map(x=>[x.type,x.value]));
    return parts.year+"-"+parts.month+"-"+parts.day;
}
function workedOn(shift,date,now){
    const start=Date.parse(shift.startUtc), end=shift.endUtc?Date.parse(shift.endUtc):now;
    return turkeyDate(new Date(start))<=date&&date<=turkeyDate(new Date(Math.max(start,end-1)));
}
function workCalendar(employeeId,selected,shifts){
    const now=Date.now(), select=date=>report(employeeId,date);
    app.append(monthCalendar(selected,date=>shifts.some(shift=>workedOn(shift,date,now)),select,select));
}
function monthCalendar(selected,workedOnDay,select,changeMonth,visibleDay=()=>true){
    const [year,month]=selected.split("-").map(Number), first=new Date(Date.UTC(year,month-1,1));
    const next=new Date(Date.UTC(year,month,1)), past=new Date(Date.UTC(year,month-2,1));
    const title=new Intl.DateTimeFormat("tr-TR",{timeZone:"UTC",year:"numeric",month:"long"}).format(first);
    const holder=el("section",undefined,"work-calendar"), controls=el("div",undefined,"calendar-controls");
    if(changeMonth){
        const previous=command("<",()=>changeMonth(past.toISOString().slice(0,10)));
        const following=command(">",()=>changeMonth(next.toISOString().slice(0,10)));
        previous.setAttribute("aria-label","Önceki ay");
        following.setAttribute("aria-label","Sonraki ay");
        controls.append(previous,el("strong",title),following);
    }else controls.append(el("strong",title));    const grid=el("div",undefined,"calendar-grid");
    for(const name of ["Pt","Sa","Ça","Pe","Cu","Ct","Pa"])grid.append(el("span",name));
    for(let blank=0;blank<(first.getUTCDay()+6)%7;blank++)grid.append(el("span"));
    for(let day=1;day<=new Date(next.getTime()-86400000).getUTCDate();day++){
        const date=first.toISOString().slice(0,8)+String(day).padStart(2,"0");
        if(!visibleDay(date)){grid.append(el("span"));continue;}
        const worked=workedOnDay(date);
        const button=command(day+(worked?" •":""),()=>select(date),date===selected);
        if(worked)button.classList.add("worked");
        button.setAttribute("aria-pressed",String(date===selected));
        button.setAttribute("aria-label",displayDate(date)+(worked?", mesai var":", mesai kaydı yok"));
        grid.append(button);
    }
    holder.append(controls,grid,el("p","• Mesai kaydı bulunan gün","muted"));
    return holder;
}
async function report(employeeId,date){
    const manage=employeeId!==null&&session?.role==="ADMIN";
    const id=page("Çalışma ve izin kayıtları",manage?employees:home);
    const d=await api("/report?date="+encodeURIComponent(date)+(manage?"&employeeId="+employeeId:""));
    if(pageId!==id)return;
    workCalendar(employeeId,date,d.shifts);
    app.append(el("h2",d.fullName));
    const labels={day:"Günlük",week:"Haftalık",month:"Aylık"};
    for(const p of d.periods)card(labels[p.kind]+" · Mesai "+duration(p.grossSeconds),p.start+" – "+p.end+"\nMola dahil · Mola "+duration(p.breakSeconds)+(p.openShifts?" · "+p.openShifts+" açık mesai":""));
    app.append(el("h2",displayDate(date)+" · Mesai Detayı"));
    const now=Date.now(), shifts=d.shifts.filter(shift=>workedOn(shift,date,now));
    if(!shifts.length)paragraph(manage?"Seçilen dönemde mesai kaydı yok.":"Seçilen günde mesai kaydı yok.");
    for(const shift of shifts){
        const breaks=shift.breaks.reduce((sum,b)=>sum+diff(b.startUtc,b.endUtc),0), gross=diff(shift.startUtc,shift.endUtc);
        const lines=["Giriş: "+time(shift.startUtc),"Çıkış: "+(shift.endUtc?time(shift.endUtc):"Henüz çıkış yapılmadı")];
        shift.breaks.forEach((b,i)=>lines.push("",(i+1)+". mola · "+duration(diff(b.startUtc,b.endUtc)),"Başlangıç: "+time(b.startUtc),"Bitiş: "+(b.endUtc?time(b.endUtc):"Devam ediyor")));
        lines.push("","Toplam mola: "+duration(breaks),"Toplam mesai (mola dahil): "+duration(gross));
        const state=shift.endUtc?"Tamamlanan mesai":"Devam eden mesai";
        card(shift.shiftNumber>0?shift.shiftNumber+". mesai · "+state:state,lines.join("\n"));
    }
    app.append(el("h2","İzinler"));paragraph("Yıllık izin bakiyesi "+d.annualLeaveBalance+" gün.");
    if(manage){const a=el("div",undefined,"actions");a.append(command("İzin Kaydı Oluştur",()=>leave(employeeId,date)),command("Yıllık İzin Hakkı Ekle",()=>grant(employeeId,date)));app.append(a);}
    if(session?.role==="PERSONEL")app.append(command("İzin Talebi Oluştur",()=>leave(null,date),true));
    for(const l of d.leave){
        const states={BEKLIYOR:"Onay bekliyor",ONAYLI:"Onaylı",IPTAL:"İptal"};
        const c=card((l.type==="YILLIK"?"Yıllık izin":"Günlük izin")+" · "+(states[l.status]||l.status),l.startDate+" – "+l.endDate+" · "+l.days+" gün"+(l.deductsAnnual?"\nYıllık izin bakiyesinden düşülür.":""));
        if(manage&&l.status==="BEKLIYOR"){
            const box=el("input"), label=el("label");
            box.type="checkbox";box.checked=l.deductsAnnual;
            label.append(box,document.createTextNode(" Yıllık izin bakiyesinden düş"));
            c.append(label,command("Onayla",()=>changeLeave(l.id,"approve",employeeId,date,box.checked)));
        }
        if(manage&&l.status!=="IPTAL")c.append(command("İzni İptal Et",()=>{if(confirm("İzin kaydı iptal edilsin mi?"))return changeLeave(l.id,"cancel",employeeId,date);}));
    }
    if(!d.leave.length)paragraph("Seçilen dönemde izin kaydı yok.");
}
async function changeLeave(id,op,employeeId,date,deduct){
    const query=op==="approve"?"?deductAnnual="+deduct:"";
    await api("/admin/leave/"+id+"/"+op+query,"POST");
    await report(employeeId,date);
    info("İzin kaydı güncellendi.");
}
function leave(employeeId,date){
    const manage=employeeId!==null;
    page(manage?"İzin Kaydı":"İzin Talebi",()=>report(employeeId,date));
    const f=form([["İzin türü","type","select","", [["GUNLUK","Günlük"],["YILLIK","Yıllık"]]],
        ["Başlangıç (Gün.Ay.Yıl)","startDate","text",displayDate(date)],
        ["Bitiş (Gün.Ay.Yıl)","endDate","text",displayDate(date)],["Açıklama","note"]],
        "Onaya Gönder",async d=>{
            const range=leaveRange(d.startDate,d.endDate);
            const payload={type:d.type,startDate:range.startDate,endDate:range.endDate,note:d.note};
            if(manage)Object.assign(payload,{employeeId,days:range.days,deductAnnual:d.deductAnnual==="on"});
            await api(manage?"/admin/leave":"/leave","POST",payload);
            await report(employeeId,range.startDate);
            info("İzin talebi onaya gönderildi.");
        });
    f.elements.note.required=false;
    const total=el("p");total.setAttribute("aria-live","polite");
    f.insertBefore(total,f.lastElementChild);
    const refresh=()=>{
        try{
            const range=leaveRange(f.elements.startDate.value,f.elements.endDate.value);
            const next=new Date(Date.parse(range.endDate)+86400000).toISOString().slice(0,10);
            total.textContent="Toplam "+range.days+" takvim günü (izinden sonraki ilk mesai günü "+displayDate(next).replaceAll(".","-")+")";
        }
        catch{total.textContent="Geçerli bir tarih aralığı girin.";}
    };
    f.elements.startDate.oninput=f.elements.endDate.oninput=refresh;refresh();
    for(const [name,label] of [["startDate","Başlangıç Takvimi"],["endDate","Bitiş Takvimi"]]){
        const field=f.elements[name], chooser=el("input");
        chooser.type="date";chooser.value=date;
        chooser.setAttribute("aria-label",label);
        chooser.onchange=()=>{if(chooser.value){field.value=displayDate(chooser.value);refresh();}};
        const box=el("span",undefined,"date-field-box"), icon=el("span","▦","date-field-icon");
        icon.setAttribute("aria-hidden","true");
        field.insertAdjacentElement("beforebegin",box);
        chooser.className="date-field-picker";
        box.append(field,icon,chooser);
        field.addEventListener("input",()=>{try{chooser.value=leaveDate(field.value).iso;}catch{chooser.value="";}});
    }
    if(manage){
        const line=el("label"), check=el("input");check.type="checkbox";check.name="deductAnnual";
        line.append(check,document.createTextNode(" Yıllık izin bakiyesinden düş"));
        f.insertBefore(line,f.lastElementChild);
    }
}function grant(employeeId,date){
    page("Yıllık izin hakkı",()=>report(employeeId,date));
    const f=form([["Gün","days","number","1"],["Açıklama","note"]],"İzin Hakkını Kaydet",async d=>{await api("/admin/annual-leave","POST",{...d,employeeId,type:"HAK",days:Number(d.days)});await report(employeeId,date);info("İzin hakkı kaydedildi.");});
    f.elements.note.required=false;
}
window.addEventListener("pagehide",()=>{if(camera)camera.reset();});
login();
