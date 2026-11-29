"""Builds web/src/modules/chat/emojiData.json from Unicode's emoji-test.txt (UTS #51).

Usage: python scripts/gen-emoji-data.py <emoji-test.txt> <vi annotations.json> <vi annotationsDerived annotations.json>
Sources (Unicode License V3, see docs/09):
  https://unicode.org/Public/emoji/16.0/emoji-test.txt
  https://github.com/unicode-org/cldr-json  cldr-annotations-full/annotations/vi/annotations.json
                                            cldr-annotations-derived-full/annotationsDerived/vi/annotations.json

Each entry is [emoji, English name, Vietnamese "name · keywords" (CLDR), five tone forms when the emoji has them].

Keeps fully-qualified emoji grouped as in the file, with the English CLDR short name for search. Skin-tone variants are
not listed on their own: a base emoji that has the five one-tone forms ("…: light skin tone" … "…: dark skin tone") carries
them as a third field, in that order, for the picker's tone choice. The "Component" group (bare tones, hair) is left out.
"""
import json
import pathlib
import sys

GROUPS = {
    "Smileys & Emotion": "smileys",
    "People & Body": "people",
    "Animals & Nature": "animals",
    "Food & Drink": "food",
    "Travel & Places": "travel",
    "Activities": "activities",
    "Objects": "objects",
    "Symbols": "symbols",
    "Flags": "flags",
}
SKIN_TONES = {chr(code) for code in range(0x1F3FB, 0x1F400)}
TONE_NAMES = ["light skin tone", "medium-light skin tone", "medium skin tone", "medium-dark skin tone", "dark skin tone"]


def vietnamese(paths: list[str]) -> dict[str, str]:
    names: dict[str, str] = {}
    for path in paths:
        data = json.loads(pathlib.Path(path).read_text(encoding="utf-8"))
        root = data.get("annotations") or data.get("annotationsDerived")
        for emoji, value in root["annotations"].items():
            name = (value.get("tts") or [""])[0]
            keywords = [word for word in value.get("default", []) if word != name]
            names[emoji] = " · ".join([name] + keywords) if name else " · ".join(keywords)
    return names


def main(source: str, vi_paths: list[str]) -> None:
    vi = vietnamese(vi_paths)
    groups: list[dict] = []
    toned: dict[str, dict[str, str]] = {}
    current = None
    version = None
    for line in pathlib.Path(source).read_text(encoding="utf-8").splitlines():
        if line.startswith("# Version:"):
            version = line.split(":", 1)[1].strip()
        if line.startswith("# group:"):
            name = line.split(":", 1)[1].strip()
            current = {"group": GROUPS[name], "emoji": []} if name in GROUPS else None
            if current:
                groups.append(current)
            continue
        if current is None or line.startswith("#") or "; fully-qualified" not in line:
            continue
        # "1F600 ; fully-qualified # 😀 E1.0 grinning face"
        comment = line.split("#", 1)[1].strip()
        emoji, _, rest = comment.partition(" ")
        name = rest.partition(" ")[2]
        if any(char in SKIN_TONES for char in emoji):
            base_name, _, tones = name.partition(": ")
            if tones in TONE_NAMES:
                toned.setdefault(base_name, {})[tones] = emoji
            continue
        current["emoji"].append([emoji, name, vi.get(emoji) or vi.get(emoji.replace("️", "")) or ""])

    for group in groups:
        for entry in group["emoji"]:
            variants = toned.get(entry[1], {})
            if len(variants) == len(TONE_NAMES):
                entry.append([variants[tone] for tone in TONE_NAMES])

    target = pathlib.Path(__file__).resolve().parent.parent / "web" / "src" / "modules" / "chat" / "emojiData.json"
    target.write_text(json.dumps({"version": version, "groups": groups}, ensure_ascii=False, separators=(",", ":")) + "\n",
                      encoding="utf-8", newline="\n")
    print(target, sum(len(group["emoji"]) for group in groups), "emoji")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2:])
