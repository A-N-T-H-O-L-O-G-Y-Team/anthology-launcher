(() => {
    const cache = new Map();
    const pending = new Map();
    const inFlight = new Map();
    let bridge, redraw, timer, working = false, currentLanguage = "ru", retryAfter = 0, enabled = false, generation = 0;
    const status = value => {
        document.documentElement.dataset.translationState = value;
        document.querySelectorAll('[data-translation-status]').forEach(el => redraw?.(el));
    };
    function schedule() {
        if (enabled && bridge && !working && !timer && pending.size)
            timer = setTimeout(flush, Math.max(80, retryAfter - Date.now()));
    }
    function priority(item) {
        let rank = 0;
        for (const node of item.nodes) {
            if (!node.isConnected) continue;
            const element = node.nodeType === Node.ELEMENT_NODE ? node : node.parentElement;
            if (!element || !element.getClientRects().length) continue;
            const rect = element.getBoundingClientRect();
            const onScreen = rect.top < window.innerHeight && rect.bottom >= 0;
            if (onScreen && element.closest('.managed-news-article,.compact-news-panel,.managed-article-copy,.published-information-block')) return 4;
            if (onScreen && element.closest('button, label, h1, h2, h3, h4')) rank = Math.max(rank, 3);
            else rank = Math.max(rank, onScreen ? 2 : 1);
        }
        return rank;
    }
    async function flush() {
        timer = null;
        if (!enabled || !bridge || working || !pending.size) return;
        const requestGeneration = generation;
        const language = currentLanguage;
        const ranked = [];
        for (const [key, item] of pending) {
            if (item.language !== language) continue;
            if (item.nodes.size && ![...item.nodes].some(node => node.isConnected)) {
                pending.delete(key);
                continue;
            }
            ranked.push({ key, item, rank: priority(item) });
        }
        ranked.sort((a, b) => b.rank - a.rank || a.item.text.length - b.item.text.length);
        const entries = [];
        let characters = 0;
        for (const { key, item } of ranked) {
            if (entries.length >= 8 || characters + item.text.length > 1200) break;
            entries.push([key, item]); characters += item.text.length;
        }
        if (!entries.length) { status('ready'); return; }
        entries.forEach(([key, item]) => { pending.delete(key); inFlight.set(key, item); });
        working = true;
        status("working");
        try {
            const result = await bridge.invokeMethodAsync("TranslateInterfaceBatch", language, entries.map(([, item]) => item.text));
            if (!enabled || requestGeneration !== generation) return;
            if (!result?.available || result.texts?.length !== entries.length) {
                if (language === currentLanguage) {
                    retryAfter = Date.now() + (result?.error === "model-not-installed" ? 60000 : 5000);
                    status(result?.error || "unavailable");
                    entries.forEach(([key, item]) => pending.set(key, item));
                }
            } else {
                const nodes = new Set();
                entries.forEach(([key], index) => {
                    if (typeof result.texts[index] === "string") cache.set(key, result.texts[index]);
                    for (const node of entries[index][1].nodes) if (node.isConnected) nodes.add(node);
                });
                while (cache.size > 5000) cache.delete(cache.keys().next().value);
                if (language === currentLanguage) {
                    nodes.forEach(node => redraw?.(node));
                    if (!pending.size) status("ready");
                }
            }
        } catch {
            if (enabled && requestGeneration === generation && language === currentLanguage) {
                retryAfter = Date.now() + 5000;
                status("unavailable");
                entries.forEach(([key, item]) => pending.set(key, item));
            }
        } finally {
            entries.forEach(([key, item]) => { if (inFlight.get(key) === item) inFlight.delete(key); });
            working = false;
            if (enabled && language !== currentLanguage && !pending.size) status("ready");
            schedule();
        }
    }
    window.anthologyAutoTranslation = {
        initialize(reference, apply) { bridge = reference; redraw = apply; schedule(); },
        setEnabled(value) {
            enabled = !!value; generation++;
            pending.clear(); inFlight.clear(); clearTimeout(timer); timer = null; retryAfter = 0;
            status(enabled ? 'ready' : 'disabled');
        },
        setLanguage(language) {
            if (currentLanguage !== language) {
                currentLanguage = language;
                generation++; inFlight.clear();
                pending.clear();
                clearTimeout(timer); timer = null;
                retryAfter = 0;
                if (enabled && !working) status("ready");
            }
        },
        lookup(source, language, node) {
            if (!enabled) return source;
            const text = source.trim();
            if (!text || !/\p{L}/u.test(text) || /^[a-z]$/i.test(text)) return source;
            // Independent paragraphs and sentences can appear as soon as each
            // finishes. An open article cannot occupy the worker for a whole page.
            if (text.length > 260 || /\r?\n/.test(text)) {
                const parts = source.split(/(\r?\n+|(?<=[.!?。！？])[^\S\r\n]+|(?<=[。！？])(?=\S))/);
                return parts.map((part, index) => {
                    if (index % 2 || !part.trim()) return part;
                    const chunks = part.match(/[\s\S]{1,600}(?:\s|$)|[\s\S]{1,600}/g) || [];
                    return chunks.map(chunk => this.lookupEntry(chunk, language, node)).join('');
                }).join('');
            }
            return this.lookupEntry(source, language, node);
        },
        lookupEntry(source, language, node) {
            if (!enabled) return source;
            const text = source.trim();
            if (!text || !/\p{L}/u.test(text) || (language === "ru" && /[А-Яа-яЁё]/.test(text))) return source;
            const key = language + "\0" + text;
            if (cache.has(key)) {
                return source.slice(0, source.indexOf(text)) + cache.get(key) + source.slice(source.indexOf(text) + text.length);
            }
            let item = inFlight.get(key) ?? pending.get(key);
            if (!item && pending.size < 4000) {
                item = { text, language, nodes: new Set() };
                pending.set(key, item);
            }
            if (node) item?.nodes.add(node);
            schedule();
            return source;
        }
    };
})();
