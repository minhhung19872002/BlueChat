"""Builds web/src/modules/chat/emojiData.json from Unicode's emoji-test.txt (UTS #51).

Usage: python scripts/gen-emoji-data.py <path to emoji-test.txt>
Source: https://unicode.org/Public/emoji/16.0/emoji-test.txt (Unicode License V3, see docs/09).

Keeps fully-qualified emoji without skin-tone variants (the picker shows base forms), grouped as in the file, with the
English CLDR short name for search. The "Component" group (bare skin tones, hair) is left out.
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


def main(source: str) -> None:
    groups: list[dict] = []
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
            continue
        current["emoji"].append([emoji, name])

    target = pathlib.Path(__file__).resolve().parent.parent / "web" / "src" / "modules" / "chat" / "emojiData.json"
    target.write_text(json.dumps({"version": version, "groups": groups}, ensure_ascii=False, separators=(",", ":")) + "\n",
                      encoding="utf-8", newline="\n")
    print(target, sum(len(group["emoji"]) for group in groups), "emoji")


if __name__ == "__main__":
    main(sys.argv[1])
