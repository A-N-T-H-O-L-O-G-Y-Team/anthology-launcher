(() => {
    "use strict";
    let scope = "detailed/home", layout = {}, observer, pending = false, cancelPick;
    const style = document.createElement("style");
    style.id = "anthology-user-design";
    document.head.append(style);
    const color = value => /^#[0-9a-f]{6}$/i.test(value || "") ? value : null;
    const number = (value,min,max) => typeof value === "number" && Number.isFinite(value) ? Math.min(max,Math.max(min,value)) : null;
    function path(el,root) {
        const parts=[];
        while (el && el !== root) {
            const parent=el.parentElement;
            if (!parent) break;
            // Classes identify components; sibling index disambiguates repeated cards.
            const kind=el.tagName.toLowerCase();
            const cls=Array.from(el.classList).filter(c => /^[a-z][a-z0-9-]+$/.test(c) && !/^(active|selected|online|offline|warning|disabled|design-)/.test(c))[0];
            const siblings=Array.from(parent.children).filter(e=>e.tagName===el.tagName && (!cls || e.classList.contains(cls)));
            parts.unshift(kind+(cls?"."+cls:"")+"."+siblings.indexOf(el));
            el=parent;
        }
        return parts.join("/").slice(-200);
    }
    function refresh() {
        pending=false;
        const root=document.querySelector(".app-shell");
        if (!root) return;
        const rules=[], orderedParents=new Set();
        // Remove our previous ordering rules before detecting the original layout.
        style.textContent="";
        const base={};
        if(color(layout.background)) base["background"]=layout.background;
        if(color(layout.foreground)) base["color"]=layout.foreground;
        if(color(layout.accent)) { base["--gold"]=layout.accent; base["--accent"]=layout.accent; }
        rules.push(".app-shell{"+Object.entries(base).map(([k,v])=>`${k}:${v}!important`).join(";")+"}");
        if(color(layout.background)) rules.push(`.app-shell .workspace,.app-shell .compact-launcher{background:${layout.background}!important}`);
        if(color(layout.foreground)) rules.push(`.app-shell h1,.app-shell h2,.app-shell h3,.app-shell p{color:${layout.foreground}!important}`);
        for (const el of root.querySelectorAll("section,article,aside,header,footer,nav,button,h1,h2,h3,p,label,input,select,.hero-copy,.hero-social-links,.hero-actions")) {
            if (el.closest("[data-design-exclude]")) continue;
            const area=el.closest(".sidebar")?"sidebar":scope;
            // Never overwrite IDs of existing elements during a localization/state rerender.
            if (!el.dataset.designKey || !el.dataset.designKey.startsWith(area+":"))
                el.dataset.designKey=area+":"+path(el,root);
            const cfg=layout.elements?.[el.dataset.designKey];
            if(!cfg) continue;
            if(number(cfg.order,-100,100)!==null && el.parentElement) {
                const parent=el.parentElement;
                const display=getComputedStyle(parent).display;
                if(!display.includes("flex") && !display.includes("grid") && !orderedParents.has(parent)) {
                    orderedParents.add(parent);
                    parent.dataset.designContainer=area+":"+path(parent,root);
                    rules.push(`[data-design-container="${CSS.escape(parent.dataset.designContainer)}"]{display:flex!important;flex-direction:column!important}`);
                }
            }
            const css=[];
            for(const [key,prop] of [["background","background"],["foreground","color"],["borderColor","border-color"]])
                if(color(cfg[key])) css.push(`${prop}:${cfg[key]}!important`);
            for(const [key,prop,min,max,unit] of [["order","order",-100,100,""],["radius","border-radius",0,50,"px"],["padding","padding",0,60,"px"],["fontSize","font-size",8,48,"px"],["width","width",10,100,"%"]]) {
                const val=number(cfg[key],min,max);
                if(val!==null) css.push(`${prop}:${val}${unit}!important`);
            }
            const x=number(cfg.offsetX,-200,200)||0,y=number(cfg.offsetY,-200,200)||0;
            if(x||y) css.push(`position:relative!important;left:${x}px!important;top:${y}px!important`);
            for(const [key,side] of [["dividerBefore","top"],["dividerAfter","bottom"]]) {
                const size=number(cfg[key],0,12);
                if(size) css.push(`border-${side}:${size}px solid ${color(cfg.borderColor)||color(layout.accent)||"#c9ac61"}!important`);
            }
            if(cfg.underline===true) css.push("text-decoration:underline!important;text-underline-offset:4px");
            if(cfg.bold===true) css.push("font-weight:700!important");
            rules.push(`[data-design-key="${CSS.escape(el.dataset.designKey)}"]{${css.join(";")}}`);
        }
        const text=rules.join("\n");
        if(style.textContent!==text) style.textContent=text;
    }
    function schedule() { if(!pending) { pending=true; requestAnimationFrame(refresh); } }
    window.anthologyDesign={
        apply(value,mode,page) {
            layout=value || {}; scope=mode+"/"+(mode==="compact"?"home":page);
            if(!observer) {
                observer=new MutationObserver(schedule);
                observer.observe(document.getElementById("app"),{childList:true,subtree:true});
            }
            schedule();
        },
        pick() {
            if(cancelPick) cancelPick();
            refresh();
            return new Promise(resolve=>{
                document.body.classList.add("design-picking");
                const finish=result=>{ document.body.classList.remove("design-picking");document.removeEventListener("click",click,true);document.removeEventListener("keydown",key,true);cancelPick=null;resolve(result); };
                const click=e=>{
                    if(e.target.closest("[data-design-exclude]")) return;
                    const el=e.target.closest("[data-design-key]");
                    if(!el) return;
                    e.preventDefault();e.stopImmediatePropagation();
                    finish([el.dataset.designKey,(el.getAttribute("aria-label")||el.textContent||el.tagName).trim().slice(0,100)]);
                };
                const key=e=>{if(e.key==="Escape"){e.preventDefault();finish(null);}};
                cancelPick=()=>finish(null);
                document.addEventListener("click",click,true);document.addEventListener("keydown",key,true);
            });
        },
        cancel() { if(cancelPick) cancelPick(); }
    };
})();
