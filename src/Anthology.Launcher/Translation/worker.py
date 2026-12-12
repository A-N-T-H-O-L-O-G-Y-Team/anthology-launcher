"""Offline Argos model runner on CTranslate2. Private JSON pipes, no networking.

Models load on demand; at most two directions stay in RAM. Packages, versions,
hashes and licenses are recorded in model/catalog.json and adjacent licenses.
"""
import argparse
import hashlib
import json
import os
import pathlib
import re
import sqlite3
import sys
import time
from collections import OrderedDict

LANGUAGES = {"ru": "rus_Cyrl", "en": "eng_Latn", "de": "deu_Latn", "pl": "pol_Latn",
             "fr": "fra_Latn", "es": "spa_Latn", "zh": "zho_Hans", "ja": "jpn_Jpan"}
POLICY = "argos-ct2-protected-v8"
# Proper names and campaign terminology retain the same meaning across pivot
# languages. Variants in the first column cover Russian case inflections.
TERM_LANGUAGES = ('en', 'de', 'pl', 'fr', 'es', 'zh', 'ja')
DOMAIN_TERMS = [
    (r'Тен(?:ь|и|ью) Чернобыля', ('Shadow of Chernobyl', 'Shadow of Chernobyl', 'Cień Czarnobyla', 'Shadow of Chernobyl', 'Shadow of Chernobyl', '切尔诺贝利的阴影', 'チェルノブイリの影')),
    (r'Зов(?:а|у|ом|е)? Припяти', ('Call of Pripyat', 'Call of Pripyat', 'Zew Prypeci', 'Call of Pripyat', 'Call of Pripyat', '普里皮亚季的召唤', 'プリピャチの呼び声')),
    (r'Чист(?:ое|ого|ому|ым|ом) [Нн]еб(?:о|а|у|ом|е)', ('Clear Sky', 'Clear Sky', 'Czyste Niebo', 'Clear Sky', 'Clear Sky', '晴空', 'クリアスカイ')),
    (r'Выжигател(?:ь|я|ю|ем|е) [Мм]озгов', ('Brain Scorcher', 'Hirnschmelzer', 'Mózgozwęglacz', 'Lobotomisateur', 'Incinerador de Cerebros', '洗脑器', 'ブレイン・スコーチャー')),
    (r'Стрел(?:ок|ка|ку|ком|ке)', ('Strelok', 'Strelok', 'Striełok', 'Strelok', 'Strelok', '斯特列洛克', 'ストレロク')),
    (r'Мечен(?:ый|ого|ому|ым|ом)', ('Marked One', 'Gezeichneter', 'Naznaczony', 'Tatoué', 'Marcado', '标记者', 'マークド・ワン')),
    (r'Шустр(?:ый|ого|ому|ым|ом)', ('Nimble', 'Flink', 'Żwawy', 'Agile', 'Ágil', '机灵鬼', 'ニンブル')),
    (r'Шрам(?:а|у|ом|е)?', ('Scar', 'Narbe', 'Szrama', 'Balafré', 'Cicatriz', '刀疤', 'スカー')),
    (r'Сидорович(?:а|у|ем|е)?', ('Sidorovich', 'Sidorowitsch', 'Sidorowicz', 'Sidorovitch', 'Sidorovich', '西多罗维奇', 'シドロヴィッチ')),
    (r'Лебедев(?:а|у|ым|е)?', ('Lebedev', 'Lebedew', 'Lebiediew', 'Lebedev', 'Lebedev', '列别杰夫', 'レベデフ')),
    (r'Дегтяр[её]в(?:а|у|ым|е)?', ('Degtyarev', 'Degtjarjow', 'Diegtiariow', 'Degtyarev', 'Degtyarev', '杰格佳廖夫', 'デグチャレフ')),
]
TERM_PATTERNS = [(re.compile(pattern), dict(zip(TERM_LANGUAGES, names))) for pattern, names in DOMAIN_TERMS]
# Protect paths, URLs, literal placeholders, versions and engine/product names.
PROTECTED = re.compile(
    r"ZXQ\d+QXZ|https?://[^\s<>]+|[A-Za-z]:[\\/][^\r\n\"<>|]+|"
    r"(?:[\w.\[\]()+-]+[\\/])+[\w.\[\]()+-]+|"
    r"\{[^{}\r\n]{1,100}\}|%(?:\d+\$)?[sdif]|"
    r"\b(?:[\w.-]+\.(?:exe|dll|ltx|json|xdb\d?|db\d?|7z|zip|bat|ini|script|xml))\b|"
    r"\b(?:(?:alpha|beta|rc)[.-]\d+(?:\.\d+)*|FOMOD|7z|OpenAL|MO2|SSS|AVX\d*|DX\d+|DirectX|Mod Organizer 2|Google Drive|PortProton|Proton|"
    r"S\.T\.A\.L\.K\.E\.R\.?|A\.N\.T\.H\.O\.L\.O\.G\.Y|Anthology|Anomaly)\b|"
    r"(?<!\S)-[a-z][a-z0-9_]*(?!\w)|"
    r"\d+(?:[.,:]\d+)*(?:[-+]\w+(?:\.\w+)*)?|"
    r"(?-i:(?<![А-Яа-яЁё])(?:" + '|'.join(pattern for pattern, _ in DOMAIN_TERMS) + r")(?![А-Яа-яЁё]))", re.IGNORECASE)
MARKER = re.compile(r"ZXQ\d+QXZ")
SENTENCE_BREAK = re.compile(r"(\r?\n+|(?<=[.!?。！？])[^\S\r\n]+|(?<=[。！？])(?=\S))")


def protect(text):
    values = []
    def replace(match):
        values.append(match.group())
        return f"ZXQ{len(values)-1}QXZ"
    return PROTECTED.sub(replace, text), values


def restore(text, values):
    expected = [f"ZXQ{i}QXZ" for i in range(len(values))]
    if sorted(MARKER.findall(text)) != sorted(expected):
        return None
    return MARKER.sub(lambda m: values[int(m.group()[3:-3])], text)


def localize_terms(text, target):
    def replace(match):
        value = match.group()
        for pattern, names in TERM_PATTERNS:
            if pattern.fullmatch(value):
                return names.get(target, value)
        return value
    return PROTECTED.sub(replace, text)


class Translator:
    def __init__(self, model, cache, threads=2):
        import ctranslate2
        from argostranslate.tokenizer import SentencePieceTokenizer, BPETokenizer
        import langid
        self.identify = langid.classify
        langid.set_languages(list(LANGUAGES))
        self.ct2 = ctranslate2
        self.sp_tokenizer, self.bpe_tokenizer = SentencePieceTokenizer, BPETokenizer
        self.model, self.threads = model, threads
        self.loaded = OrderedDict()
        self.pivots = OrderedDict()
        catalog = (model / "catalog.json").read_text('utf-8')
        self.directions = {(m['from'], m['to']): m['directory'] for m in json.loads(catalog)}
        self.cache_prefix = POLICY + ":" + hashlib.sha256(catalog.encode()).hexdigest()
        cache.parent.mkdir(parents=True, exist_ok=True)
        self.cache = sqlite3.connect(cache)
        self.cache.execute("PRAGMA journal_mode=WAL")
        self.cache.execute("CREATE TABLE IF NOT EXISTS translations (key TEXT PRIMARY KEY, value TEXT NOT NULL, used REAL NOT NULL)")
        self.cache.execute("DELETE FROM translations WHERE key NOT IN (SELECT key FROM translations ORDER BY used DESC LIMIT 50000)")
        self.cache.commit()

    def source_language(self, text):
        if re.search(r"[ぁ-ヿ]", text): return "ja"
        if re.search(r"[А-Яа-яЁё]", text): return "ru"
        if re.search(r"[\u4e00-\u9fff]", text): return "zh"
        return self.identify(text)[0]

    def infer(self, text, source, target):
        if not re.search(r"[^\W\d_]", text, re.UNICODE): return text
        # One sentence at a time: prevents a model merging/dropping release notes.
        parts = SENTENCE_BREAK.split(text)
        if len(parts) > 1:
            return "".join(p if i % 2 else self.infer(p, source, target) for i, p in enumerate(parts))
        if source == target: return text
        if source != 'en' and target != 'en':
            key = source, text
            if key not in self.pivots:
                self.pivots[key] = self.infer(text, source, 'en')
                if len(self.pivots) > 1000:
                    self.pivots.popitem(last=False)
            self.pivots.move_to_end(key)
            return self.infer(self.pivots[key], 'en', target)
        pair = (source, target)
        if pair not in self.loaded:
            while len(self.loaded) >= 2: self.loaded.popitem(last=False)
            root = self.model / self.directions[pair]
            self.loaded[pair] = (
                # The official es->en 1.9 model degenerates under dynamic INT8
                # on the tested CPU; FP32 passes the same sentence regression.
                self.ct2.Translator(str(root/'model'), device='cpu', compute_type='float32' if pair == ('es','en') else 'int8',
                                   inter_threads=1, intra_threads=self.threads),
                self.sp_tokenizer(root/'sentencepiece.model') if (root/'sentencepiece.model').exists()
                else self.bpe_tokenizer(root/'bpe.model', source, target))
        self.loaded.move_to_end(pair)
        engine, sp = self.loaded[pair]
        pieces = sp.encode(text)
        if len(pieces) > 280:
            return " ".join(self.infer(sp.decode(pieces[i:i+240]), source, target)
                            for i in range(0, len(pieces), 240))
        limit = min(512, max(64, len(pieces) * 3))
        result = engine.translate_batch([pieces], beam_size=2, length_penalty=0.2,
            replace_unknowns=True, no_repeat_ngram_size=4, max_decoding_length=limit)[0].hypotheses[0]
        if len(result) >= limit:
            result = engine.translate_batch([pieces], beam_size=1, replace_unknowns=True,
                no_repeat_ngram_size=4, max_decoding_length=limit)[0].hypotheses[0]
        decoded = sp.decode(result).strip()
        if not decoded or len(result) >= limit:
            raise ValueError('incomplete-translation')
        return decoded

    @staticmethod
    def glossary(text, source):
        if source != 'ru': return text
        for pattern, replacement in [
            (r'\bвылет при\b', 'аварийное завершение игры при'),
            (r'\bвылеты\b', 'аварийные завершения игры'),
            (r'\bзагрузке сохранения\b', 'загрузке сохранённой игры'),
            (r'\bмодов\b', 'модификаций'), (r'\bмодами\b', 'модификациями'),
            (r'\bмоды\b', 'модификации'), (r'\bмода\b', 'модификации'),
            (r'\bмод\b', 'модификация')]:
            text = re.sub(pattern, replacement, text, flags=re.IGNORECASE)
        return text

    def translate(self, original, target):
        if not original.strip() or len(original) > 12000: return original
        parts = SENTENCE_BREAK.split(original)
        if len(parts) > 1:
            return ''.join(part if index % 2 else self.translate_part(part, target)
                           for index, part in enumerate(parts))
        return self.translate_part(original, target)

    def translate_part(self, original, target):
        if not original.strip(): return original
        text = original.strip()
        template, values = protect(text)
        prose = MARKER.sub("", template)
        if not re.search(r"[^\W\d_]", prose, re.UNICODE): return original
        source = self.source_language(prose)
        if source == target: return original
        key = hashlib.sha256((self.cache_prefix + "\0" + source + "\0" + target + "\0" + text).encode()).hexdigest()
        cached = self.cache.execute("SELECT value FROM translations WHERE key=?", (key,)).fetchone()
        if cached: restored = cached[0]
        else:
            # Prefer full context. Accept only if all protected literals survive.
            translated = self.try_infer(self.glossary(text, source), source, target)
            _, after = protect(translated)
            restored = translated if sorted(after) == sorted(values) else None
            if restored is None:
                translated = self.try_infer(self.glossary(template, source), source, target)
                restored = restore(translated, values)
            if restored is None:
                # Last resort: copy literal spans, preserve punctuation/whitespace,
                # translate only prose. Never infer punctuation-only fragments.
                def fragment(part):
                    if MARKER.fullmatch(part) or not re.search(r"[^\W\d_]", part, re.UNICODE): return part
                    return (part[:len(part)-len(part.lstrip())] + (self.try_infer(self.glossary(part.strip(), source), source, target) or part.strip())
                            + part[len(part.rstrip()):])
                translated = ''.join(fragment(p) for p in re.split(r'(ZXQ\d+QXZ)', template))
                restored = restore(translated, values)
        if restored is None or not restored.strip(): return original
        if not cached and restored != text:
            restored = localize_terms(restored, target)
            self.cache.execute("INSERT OR REPLACE INTO translations VALUES (?,?,?)", (key, restored, time.time()))
            self.cache.commit()
        return original[:len(original)-len(original.lstrip())] + restored + original[len(original.rstrip()):]

    def try_infer(self, text, source, target):
        try:
            return self.infer(text, source, target)
        except (ValueError, RuntimeError, OSError, KeyError):
            # One unsupported or failed inference must not terminate a batch.
            return ''


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--model", type=pathlib.Path, required=True)
    parser.add_argument("--cache", type=pathlib.Path, required=True)
    parser.add_argument("--threads", type=int, default=2)
    args = parser.parse_args()
    # The Windows tokenizer opens model files through a narrow native filename
    # API. Keep filenames relative to the model directory so Cyrillic and other
    # Unicode characters in the installation path do not reach that API.
    model_root = args.model.resolve(strict=True)
    cache_path = args.cache.resolve()
    os.chdir(model_root)
    translator = Translator(pathlib.Path('.'), cache_path, max(1, min(args.threads, 4)))
    print(json.dumps({"ready": True, "model": translator.cache_prefix}), flush=True)
    for line in sys.stdin:
        request = json.loads(line)
        texts = request.get("texts", [])
        target = request.get("language")
        if target not in LANGUAGES or not isinstance(texts, list) or len(texts) > 24 or any(not isinstance(t, str) or len(t) > 12000 for t in texts) or sum(map(len, texts)) > 48000:
            raise ValueError("invalid-request")
        results = [translator.translate(text, target) for text in texts]
        print(json.dumps({"id": request["id"], "texts": results}, ensure_ascii=False), flush=True)


if __name__ == "__main__":
    main()
