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
function page(title,back){
    pageId++; clearTimeout(timer); if(camera){camera.reset();camera=null;}
    app.replaceChildren(el("h1",title)); nav.replaceChildren(); info();
    if(back)nav.append(command("Geri",back));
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
        throw new Error(reason);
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
        session=await api("/login","POST",data,"");
        if(session.passwordChangeRequired)changePassword(true);else home();
    });
    app.append(command("Kamera ile Personel QR Okut",scanner));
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
    const id=page("Personel Takip"), status=el("div"), actions=el("div",undefined,"actions");
    app.append(status,actions,command("Çalışma ve İzin Kayıtlarım",()=>report(null,today())),command("Parolamı Değiştir",()=>changePassword()));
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
                    "\n"+Math.floor(d.breakSeconds/60)+" dakika mola kullandın.\nToplam mesai "+duration(d.grossSeconds)+" · Net çalışma "+duration(d.netSeconds);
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
                const d=await api("/qr","POST",{operation});if(pageId!==id)return;
                drawQr(canvas,d.qr);
                expires=new Date(d.expiresUtc).getTime();
            }
            countdown.textContent=Math.max(0,Math.ceil((expires-Date.now())/1000))+" saniye kaldı.";
        }catch(e){if(pageId===id)info(e.message,true);}
        finally{busy=false;if(pageId===id)timer=setTimeout(tick,1000);}
    }
    tick();
}
function scanner(useAdmin=false){
    const id=page("Personel QR okut",session?home:login);
    const f=el("form"), key=useAdmin?null:input(f,"Okutucu eşleştirme anahtarı","device","password",sessionStorage.getItem("personelDevice")||"");
    const video=el("video");video.setAttribute("playsinline","");video.muted=true;app.append(f,video);
    async function submit(qr){
        let res;
        if(useAdmin)res=await api("/admin/scan","POST",{qr});
        else{
            const device=key.value.trim();
            if(!device)throw new Error("Okutucu anahtarını girin.");
            sessionStorage.setItem("personelDevice",device);
            res=await api("/scan","POST",{qr},device);
        }
        if(pageId===id)info(ops[res.operation]+" kaydedildi · "+res.employee);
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
    if(!useAdmin)f.append(command("Tablet Anahtarı QR Kodunu Okut",()=>scanFront(value=>{
        const match=/^PTDEV1:([A-Za-z0-9_-]{43})$/.exec(value);
        if(!match || match[0]!==value)throw new Error("Yöneticinin oluşturduğu tablet anahtarı QR kodunu okutun.");
        sessionStorage.setItem("personelDevice",match[1]);
        key.value=match[1];
        info("Tablet anahtarı bu tarayıcı oturumu için kaydedildi.");
    },true)));
    f.append(command("Ön Kamerayı Aç",()=>{
        if(!useAdmin&&!key.value.trim())throw new Error("Okutucu anahtarını girin.");
        return scanFront(submit);
    },true));
    const code=input(f,"Barkod okuyucu veya QR metni","qr");code.required=false;
    const b=el("button","Kodu Kaydet");b.type="submit";f.append(b);
    f.onsubmit=async event=>{event.preventDefault();try{await submit(code.value.trim());code.value="";}catch(e){info(e.message,true);}};
}
function admin(){
    const id=page("Yönetim"), actions=el("div",undefined,"actions");
    actions.append(command("Personel Listesi ve Raporlar",employees,true),command("Kullanıcı Oluştur",employee),
        command("Okutucu Eşleştir",pair),command("Tablet Okutucu",scanner),command("Parolamı Değiştir",()=>changePassword()));
    if(session.canManageAdmins)actions.append(command("Yönetici Okutma Yetkileri",adminScanners));
    const scanAction=command("Giriş-Çıkış Okut",()=>scanner(true),true);
    scanAction.hidden=!session.canScan;
    actions.append(scanAction);
    app.append(actions);
    api("/admin/scanner-status").then(access=>{
        if(pageId!==id||!session)return;
        session.canScan=access.canScan;
        scanAction.hidden=!access.canScan;
    }).catch(()=>{});
}
async function adminScanners(){
    const id=page("Yönetici Okutma Yetkileri",admin);
    const entries=await api("/admin/scanners");
    if(pageId!==id)return;
    for(const account of entries){
        const entry=card(account.fullName,account.username+(account.enabled?" · Okutma açık":" · Okutma kapalı"));
        entry.append(command(account.enabled?"Okutmayı Kapat":"Okutmayı Aç",async()=>{
            await api("/admin/scanners/"+account.id,"PUT",{enabled:!account.enabled});
            if(pageId===id)await adminScanners();
        },!account.enabled));
    }
}async function employees(){const id=page("Personel listesi",admin);const rows=await api("/admin/employees");if(pageId!==id)return;if(!rows.length)paragraph("Henüz personel kaydı yok.");for(const r of rows){const c=card(r.fullName,r.employeeNumber);c.append(command("Çalışma ve İzin",()=>report(r.id,today()),true));}}
function employee(){
    page("Kullanıcı oluştur",admin);
    const f=form([["Personel numarası","employeeNumber"],["Ad soyad","fullName"],["İşe giriş tarihi","hireDate","date",today()],
        ["Kullanıcı adı","username"],["Geçici parola","temporaryPassword","password"]],"Kullanıcıyı Kaydet",async data=>{
        const {adminRole,scan,...fields}=data;
        const role=adminRole==="on"?"ADMIN":"PERSONEL";
        await api("/admin/employees","POST",{...fields,role,canScan:role==="ADMIN"&&scan==="on"});
        await employees();
        info(role==="ADMIN"?"Yönetici hesabı oluşturuldu.":"Personel hesabı oluşturuldu.");
    });
    if(session.canManageAdmins){
        const role=el("input"), scan=el("input");
        role.type=scan.type="checkbox";role.name="adminRole";scan.name="scan";scan.disabled=true;
        role.onchange=()=>{scan.disabled=!role.checked;if(scan.disabled)scan.checked=false;};
        const roleLabel=el("label"),scanLabel=el("label");
        roleLabel.append(role,document.createTextNode(" Yönetici hesabı"));
        scanLabel.append(scan,document.createTextNode(" Giriş-çıkış okutabilsin"));
        f.insertBefore(roleLabel,f.lastElementChild); f.insertBefore(scanLabel,f.lastElementChild);
    }
}function pair(){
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
async function report(employeeId,date){
    const manage=employeeId!==null&&session?.role==="ADMIN";
    const id=page("Çalışma ve izin kayıtları",manage?employees:home);
    const filters=el("form");app.append(filters);const day=input(filters,"Rapor tarihi","date","date",date);
    filters.onsubmit=e=>e.preventDefault();day.onchange=()=>{if(day.value)report(employeeId,day.value).catch(e=>info(e.message,true));};
    const d=await api("/report?date="+encodeURIComponent(date)+(manage?"&employeeId="+employeeId:""));
    if(pageId!==id)return;
    app.append(el("h2",d.fullName));
    const labels={day:"Günlük",week:"Haftalık",month:"Aylık"};
    for(const p of d.periods)card(labels[p.kind]+" · Net "+duration(p.netSeconds),p.start+" – "+p.end+"\nBrüt "+duration(p.grossSeconds)+" · Mola "+duration(p.breakSeconds)+(p.openShifts?" · "+p.openShifts+" açık mesai":""));
    app.append(el("h2","Giriş, çıkış ve mola"));
    if(!d.shifts.length)paragraph("Seçilen dönemde mesai kaydı yok.");
    for(const shift of d.shifts){
        const breaks=shift.breaks.reduce((sum,b)=>sum+diff(b.startUtc,b.endUtc),0), gross=diff(shift.startUtc,shift.endUtc);
        const lines=["Giriş: "+time(shift.startUtc),"Çıkış: "+(shift.endUtc?time(shift.endUtc):"Henüz çıkış yapılmadı")];
        shift.breaks.forEach((b,i)=>lines.push("",(i+1)+". mola · "+duration(diff(b.startUtc,b.endUtc)),"Başlangıç: "+time(b.startUtc),"Bitiş: "+(b.endUtc?time(b.endUtc):"Devam ediyor")));
        lines.push("","Toplam mola: "+duration(breaks),"Brüt mesai: "+duration(gross),"Net çalışma: "+duration(gross-breaks));
        const state=shift.endUtc?"Tamamlanan mesai":"Devam eden mesai";
        card(shift.shiftNumber>0?shift.shiftNumber+". mesai · "+state:state,lines.join("\n"));
    }
    app.append(el("h2","İzinler"));paragraph("Yıllık izin bakiyesi "+d.annualLeaveBalance+" gün.");
    if(manage){const a=el("div",undefined,"actions");a.append(command("İzin Kaydı Oluştur",()=>leave(employeeId,date)),command("Yıllık İzin Hakkı Ekle",()=>grant(employeeId,date)));app.append(a);}
    for(const l of d.leave){
        const states={BEKLIYOR:"Onay bekliyor",ONAYLI:"Onaylı",IPTAL:"İptal"};
        const c=card((l.type==="YILLIK"?"Yıllık izin":"Günlük izin")+" · "+(states[l.status]||l.status),l.startDate+" – "+l.endDate+" · "+l.days+" gün"+(l.deductsAnnual?"\nYıllık izin bakiyesinden düşülür.":""));
        if(manage&&l.status==="BEKLIYOR")c.append(command("Onayla",()=>changeLeave(l.id,"approve",employeeId,date)));
        if(manage&&l.status!=="IPTAL")c.append(command("İzni İptal Et",()=>{if(confirm("İzin kaydı iptal edilsin mi?"))return changeLeave(l.id,"cancel",employeeId,date);}));
    }
    if(!d.leave.length)paragraph("Seçilen dönemde izin kaydı yok.");
}
async function changeLeave(id,op,employeeId,date){await api("/admin/leave/"+id+"/"+op,"POST");await report(employeeId,date);info("İzin kaydı güncellendi.");}
function leave(employeeId,date){
    page("İzin kaydı",()=>report(employeeId,date));
    const f=form([["İzin türü","type","select","",[["GUNLUK","Günlük"],["YILLIK","Yıllık"]]],["Başlangıç","startDate","date",date],["Bitiş","endDate","date",date],["Gün","days","number","1"],["Açıklama","note"]],"Onaya Gönder",async d=>{
        await api("/admin/leave","POST",{...d,employeeId,days:Number(d.days),deductAnnual:d.deductAnnual==="on"});await report(employeeId,date);info("İzin kaydı oluşturuldu.");
    });
    f.elements.note.required=false;
    const line=el("label"), check=el("input");check.type="checkbox";check.name="deductAnnual";line.append(check,document.createTextNode(" Yıllık izin bakiyesinden düş"));f.insertBefore(line,f.lastElementChild);
}
function grant(employeeId,date){
    page("Yıllık izin hakkı",()=>report(employeeId,date));
    const f=form([["Gün","days","number","1"],["Açıklama","note"]],"İzin Hakkını Kaydet",async d=>{await api("/admin/annual-leave","POST",{...d,employeeId,type:"HAK",days:Number(d.days)});await report(employeeId,date);info("İzin hakkı kaydedildi.");});
    f.elements.note.required=false;
}
window.addEventListener("pagehide",()=>{if(camera)camera.reset();});
login();
