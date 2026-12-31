import { ChangeSet, simplifyChanges, type TokenEncoder } from "@tiptap/pm/changeset";
import { Slice, type Node } from "@tiptap/pm/model";
import { ReplaceStep, StepMap, Transform } from "@tiptap/pm/transform";

/**
 * Two people writing one page of notes (T-1041, docs/00 D159). Everyone's text is saved as it is written; what someone else saved meanwhile is
 * merged into mine: the changes from the version both started from are made in my text too. Where both changed the same words, mine stay and
 * theirs follow, so nobody's words are lost.
 */
interface Range { fromA: number; toA: number; fromB: number; toB: number }

/** What counts as the same piece of text. Formatting and attributes are left out: they are merged by themselves, where the text is the same. */
const encoder: TokenEncoder<string | number> = {
  encodeCharacter: (char) => char,
  encodeNodeStart: (node) => node.isLeaf ? `${node.type.name} ${JSON.stringify(node.attrs)}` : kind(node),
  encodeNodeEnd: (node) => `/${kind(node)}`,
  compareTokens: (a, b) => a === b,
};

/** A paragraph and a heading are one kind: turning one into the other is a change of the block, not of its text. */
const kind = (node: Node) => node.type.name === "heading" ? "paragraph" : node.type.name;

/** The changes from one page to another, each a piece that can be put in by itself. */
function changes(from: Node, to: Node): Range[] {
  const set = ChangeSet.create(from, () => 0, encoder).addSteps(to, [new StepMap([0, from.content.size, to.content.size])], 0);
  const depth = (doc: Node, start: number, end: number) => doc.resolve(end).depth - doc.resolve(start).depth;
  const whole: Range[] = [];
  let open: Range | undefined;
  for (const { fromA, toA, fromB, toB } of simplifyChanges(set.changes, to)) {
    // The start and the end of a new list around old text belong together.
    open = { fromA: open?.fromA ?? fromA, toA, fromB: open?.fromB ?? fromB, toB };
    if (depth(from, open.fromA, open.toA) !== depth(to, open.fromB, open.toB)) continue;
    whole.push(open);
    open = undefined;
  }
  return open ? [...whole, open] : whole;
}

/** The parts of the first page that are the same in the second, with how far they moved. */
function same(ranges: Range[], size: number): { from: number; to: number; shift: number }[] {
  const parts: { from: number; to: number; shift: number }[] = [];
  let from = 0;
  let shift = 0;
  for (const range of ranges) {
    if (range.fromA > from) parts.push({ from, to: range.fromA, shift });
    from = range.toA;
    shift = range.toB - range.toA;
  }
  if (size > from) parts.push({ from, to: size, shift });
  return parts;
}

const equal = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b);

/** Formatting, ticks, headings and the like that they changed on text that stayed. */
function formats(tr: Transform, base: Node, theirs: Node, ranges: Range[], map: StepMap) {
  const mine = tr.doc;
  for (const part of same(ranges, base.content.size)) {
    base.nodesBetween(part.from, part.to, (node, at) => {
      if (node.isText) {
        const end = Math.min(part.to, at + node.nodeSize);
        for (let from = Math.max(part.from, at); from < end;) {
          const run = theirs.resolve(from + part.shift);
          const now = theirs.nodeAt(from + part.shift);
          if (!now?.isText) return false;
          const to = Math.min(end, from + now.nodeSize - run.textOffset);
          const [start, stop] = [map.map(from, 1), map.map(to, -1)];
          if (start < stop) {
            for (const mark of now.marks) if (!mark.isInSet(node.marks)) tr.addMark(start, stop, mark);
            for (const mark of node.marks) if (!mark.isInSet(now.marks) && !now.marks.some((m) => m.type === mark.type)) tr.removeMark(start, stop, mark);
          }
          from = to;
        }
        return false;
      }
      if (at < part.from || node.isLeaf) return true;
      const now = theirs.nodeAt(at + part.shift);
      const place = map.mapResult(at, 1);
      const own = place.deletedAfter ? null : mine.nodeAt(place.pos);
      if (!now || !own || kind(now) !== kind(node) || kind(own) !== kind(node)) return true;
      if (now.type !== node.type) {
        if (own.type === node.type) tr.setNodeMarkup(place.pos, now.type, now.attrs);
        return true;
      }
      if (own.type !== node.type) return true;
      for (const [name, value] of Object.entries(now.attrs)) {
        if (!equal(value, node.attrs[name]) && equal(own.attrs[name], node.attrs[name])) tr.setNodeAttribute(place.pos, name, value);
      }
      return true;
    });
  }
}

/** Makes in `tr`, which starts as my page, what they changed since `base`. */
export function mergeInto(tr: Transform, base: Node, theirs: Node): void {
  const mine = tr.doc;
  if (theirs.eq(base) || theirs.eq(mine)) return;
  if (!mine.eq(base)) {
    const ours = changes(base, mine);
    const their = changes(base, theirs);
    const map = new StepMap(ours.flatMap((range) => [range.fromA, range.toA - range.fromA, range.toB - range.fromB]));
    formats(tr, base, theirs, their, map);
    // From the end to the start, so that the places before stay where they are.
    for (const range of [...their].reverse()) {
      const slice = theirs.slice(range.fromB, range.toB);
      const met = ours.filter((own) => own.fromA < range.toA && own.toA > range.fromA || own.fromA === own.toA && own.fromA > range.fromA && own.fromA < range.toA);
      // Both made the same change.
      if (ours.some((own) => own.fromA === range.fromA && own.toA === range.toA && mine.slice(own.fromB, own.toB).eq(slice))) continue;
      const after = map.map(range.toA, 1);
      if (met.length > 0 || range.fromA === range.toA) put(tr, after, after, slice);
      // What I wrote right before or after the words they took away stays.
      else put(tr, map.map(range.fromA, 1), map.map(range.toA, -1), slice);
    }
    return;
  }
  // I changed nothing: my page becomes theirs, touching only what differs, which keeps the caret where it is.
  const ranges = changes(base, theirs);
  formats(tr, base, theirs, ranges, new StepMap([]));
  for (const range of [...ranges].reverse()) put(tr, range.fromA, range.toA, theirs.slice(range.fromB, range.toB));
  if (!tr.doc.eq(theirs)) tr.replaceWith(0, tr.doc.content.size, theirs.content);
}

function put(tr: Transform, from: number, to: number, slice: Slice) {
  if (from === to && slice.size === 0) return;
  // Where it cannot stand as it is, the nearest place that can take it.
  if (tr.maybeStep(new ReplaceStep(from, to, slice)).failed) tr.replace(from, to, slice);
}

/** My page with what they changed since `base`. */
export function mergeNotes(base: Node, theirs: Node, mine: Node): Node {
  const tr = new Transform(mine);
  mergeInto(tr, base, theirs);
  return tr.doc;
}
