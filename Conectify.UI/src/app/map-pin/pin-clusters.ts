/**
 * Geometry of map pins that overlap. Pins that cover one another are shown as one "…" pin (a cluster); opened, its
 * members spread on a ring around it. Pure functions - the dashboard measures the pins and renders the result.
 */

/** A pin as it lies on the map: its anchor (px within the map) and the size of its chip. */
export interface PinBox {
  id: string;
  x: number;
  y: number;
  width: number;
  height: number;
}

/** A chip is centred on its anchor horizontally; vertically it starts this far above it (see .map-pin-body). */
export const PinTopOffset = 15;

/** Size of the round "…" chip a cluster shows. */
export const ClusterChipSize = 30;

function edges(b: PinBox) {
  const top = b.y - PinTopOffset;
  return { left: b.x - b.width / 2, right: b.x + b.width / 2, top, bottom: top + b.height };
}

/** The chips really cover one another - merely touching is not enough. */
export function overlaps(a: PinBox, b: PinBox): boolean {
  const p = edges(a);
  const q = edges(b);
  return p.left < q.right && q.left < p.right && p.top < q.bottom && q.top < p.bottom;
}

/** Indexes of the boxes that overlap, transitively (A over B and B over C make one group). */
function unionOverlapping(boxes: PinBox[]): number[][] {
  const parent = boxes.map((_, i) => i);
  const find = (i: number): number => (parent[i] === i ? i : (parent[i] = find(parent[i])));

  for (let i = 0; i < boxes.length; i++) {
    for (let j = i + 1; j < boxes.length; j++) {
      if (overlaps(boxes[i], boxes[j])) {
        parent[find(i)] = find(j);
      }
    }
  }

  const groups = new Map<number, number[]>();
  boxes.forEach((_, i) => groups.set(find(i), [...(groups.get(find(i)) ?? []), i]));
  return [...groups.values()];
}

function centre(group: PinBox[]): { x: number; y: number } {
  return {
    x: group.reduce((sum, b) => sum + b.x, 0) / group.length,
    y: group.reduce((sum, b) => sum + b.y, 0) / group.length,
  };
}

/**
 * The pins that overlap, in groups of two or more. A group shows as a "…" chip at its centre, and that chip may cover
 * yet another pin or group - so the groups keep merging until nothing that is shown overlaps any more.
 */
export function overlappingGroups(boxes: PinBox[]): PinBox[][] {
  let groups: PinBox[][] = boxes.map(b => [b]);

  for (;;) {
    const shown = groups.map(group => group.length === 1
      ? group[0]
      : { id: '', ...centre(group), width: ClusterChipSize, height: ClusterChipSize });
    const merged = unionOverlapping(shown);

    if (merged.length === groups.length) {
      return groups.filter(group => group.length > 1);
    }

    groups = merged.map(indexes => indexes.flatMap(i => groups[i]));
  }
}

export interface RingLayout {
  /** Centre of the group, px within the map. */
  x: number;
  y: number;
  /** Radius of the ring the members sit on, px. */
  radius: number;
  /** Where each member sits, px from the centre. */
  offsets: Map<string, { dx: number; dy: number }>;
}

const toDegrees = (rad: number) => (rad * 180) / Math.PI;
const toRadians = (deg: number) => (deg * Math.PI) / 180;
const normalize = (deg: number) => ((deg % 360) + 360) % 360;
const angleBetween = (a: number, b: number) => {
  const d = normalize(a - b);
  return Math.min(d, 360 - d);
};

/**
 * Spreads a group evenly on a ring around its centre. The members keep the order they lie in around the centre and
 * the ring is turned so that they move as little as possible - a pin lying left of the others stays on the left.
 * The ring is big enough for the chips not to cover one another nor the "…" chip in the middle.
 */
export function ringLayout(group: PinBox[]): RingLayout {
  const { x, y } = centre(group);
  const step = 360 / group.length;

  // Angle of each member as seen from the centre (0 = right, 90 = down); one lying right on the centre counts as above.
  const real = group.map(b => (b.x === x && b.y === y ? -90 : toDegrees(Math.atan2(b.y - y, b.x - x))));
  const order = group.map((_, i) => i).sort((a, b) => normalize(real[a] + 90) - normalize(real[b] + 90));

  let turn = -90;
  let bestCost = Infinity;
  order.forEach((member, k) => {
    const candidate = real[member] - k * step;
    const cost = order.reduce((sum, m, i) => sum + angleBetween(real[m], candidate + i * step), 0);
    if (cost < bestCost) {
      bestCost = cost;
      turn = candidate;
    }
  });

  const widest = Math.max(...group.map(b => b.width));
  const radius = Math.ceil(Math.max(
    56,
    widest / 2 + ClusterChipSize,
    group.reduce((sum, b) => sum + b.width + 12, 0) / (2 * Math.PI)));

  const offsets = new Map(order.map((member, i) => {
    const angle = toRadians(turn + i * step);
    return [group[member].id, { dx: Math.round(radius * Math.cos(angle)), dy: Math.round(radius * Math.sin(angle)) }] as const;
  }));

  return { x, y, radius, offsets };
}
