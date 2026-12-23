const VIETNAMESE = /[ăđơưạảấầẩẫậắằẳẵặẹẻẽếềểễệỉịọỏốồổỗộớờởỡợụủứừửữựỳỵỷỹ]/i;
/** Family names as they are written without marks. */
const FAMILY = new Set(["nguyen", "tran", "le", "pham", "hoang", "huynh", "phan", "vu", "vo", "dang", "bui", "do", "ho", "ngo", "duong", "ly", "dinh", "truong", "trinh", "mai", "dao", "doan", "luong", "luu", "cao", "ta", "chau", "thai", "quach"]);

/**
 * What a person is called in few words (BUG-185): the first word of the name, but the last one of a Vietnamese name, which starts with the
 * family name.
 */
export function shortName(name: string): string {
  const words = name.trim().split(/\s+/);
  if (words.length < 2) return words[0] ?? "";
  const vietnamese = VIETNAMESE.test(name.normalize("NFC")) || (words.length > 2 && FAMILY.has(words[0]!.normalize("NFD").replace(/\p{M}/gu, "").toLowerCase()));
  return vietnamese ? words.at(-1)! : words[0]!;
}
