import json
from pathlib import Path
import re
import sys


class BpeTokenizer:
    def __init__(self, path, source, target):
        from sacremoses import MosesDetokenizer, MosesPunctNormalizer, MosesTokenizer
        from subword_nmt.apply_bpe import BPE

        self.tokenizer = MosesTokenizer(source)
        self.detokenizer = MosesDetokenizer(target)
        self.normalizer = MosesPunctNormalizer(source)
        with path.open(encoding="utf-8") as codes:
            self.bpe = BPE(codes)

    def encode(self, text, out_type=str):
        return self.bpe.segment_tokens(self.tokenizer.tokenize(self.normalizer.normalize(text)))

    def decode(self, tokens):
        return self.detokenizer.detokenize(" ".join(tokens).replace("@@ ", "").split())


def main():
    root = Path(sys.executable).resolve().parent
    sys.path[:0] = [str(root / "vendor"), str(root)]
    try:
        import langid
    except ImportError:
        sys.exit(22)

    parts = json.loads(sys.stdin.buffer.read().decode("utf-8"))
    prose = " ".join(parts[::2])
    if not any(letter.isalpha() for letter in prose):
        sys.exit(23)
    language, _ = langid.classify(prose)

    models = {}
    for manifest in sorted((root / "models").glob("*/metadata.json")):
        metadata = json.loads(manifest.read_text(encoding="utf-8"))
        path = manifest.parent
        if (path / "model" / "model.bin").is_file() and any(
            (path / name).is_file() for name in ("sentencepiece.model", "bpe.model")
        ):
            models[metadata["from_code"], metadata["to_code"]] = path

    if (language, "zh") in models:
        route = [(language, "zh")]
    elif (language, "en") in models and ("en", "zh") in models:
        route = [(language, "en"), ("en", "zh")]
    else:
        sys.exit(21)

    try:
        import ctranslate2
        import sentencepiece
    except ImportError:
        sys.exit(22)

    stages = []
    try:
        for source, target in route:
            path = models[source, target]
            model = ctranslate2.Translator(str(path / "model"), device="cpu", inter_threads=1, intra_threads=2)
            sp = path / "sentencepiece.model"
            tokenizer = (sentencepiece.SentencePieceProcessor(model_proto=sp.read_bytes())
                         if sp.is_file() else BpeTokenizer(path / "bpe.model", source, target))
            stages.append((model, tokenizer))
    except ImportError:
        sys.exit(22)

    def translate_span(span):
        if not any(letter.isalpha() for letter in span):
            return span
        before = span[:len(span) - len(span.lstrip())]
        after = span[len(span.rstrip()):]
        translated = span.strip()
        for model, tokenizer in stages:
            tokens = tokenizer.encode(translated, out_type=str)
            if len(tokens) > 450:
                raise ValueError("Offline span too long")
            result = model.translate_batch([tokens], beam_size=3, max_input_length=0)
            translated = tokenizer.decode(result[0].hypotheses[0]).replace("▁", " ").strip()
            if not translated.strip():
                raise ValueError("Empty offline translation")
        return before + translated + after

    for index in range(0, len(parts), 2):
        parts[index] = "".join(
            item if item.startswith(("\r", "\n")) else translate_span(item)
            for item in re.split(r"(\r\n|\r|\n)", parts[index])
        )
    sys.stdout.buffer.write("".join(parts).encode("utf-8"))


if __name__ == "__main__":
    try:
        main()
    except Exception:
        sys.exit(24)
