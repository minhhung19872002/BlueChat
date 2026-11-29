"""Builds web/src/modules/chat/emojiData.json from Unicode's emoji-test.txt (UTS #51).

Usage: python scripts/gen-emoji-data.py <path to emoji-test.txt>
Source: https://unicode.org/Public/emoji/16.0/emoji-test.txt (Unicode License V3, see docs/09).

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


def main(source: str) -> None:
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
        current["emoji"].append([emoji, name])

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
    main(sys.argv[1])
