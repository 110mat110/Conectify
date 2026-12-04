import { ClusterChipSize, PinBox, overlappingGroups, overlaps, ringLayout } from './pin-clusters';

/** A chip 30 px high, centred on (x, y + 0) as the map draws it. */
const pin = (id: string, x: number, y: number, width = 30): PinBox => ({ id, x, y, width, height: 30 });
const ids = (groups: PinBox[][]) => groups.map(g => g.map(b => b.id).sort()).sort();

describe('pin clusters', () => {
  it('counts only chips that really cover one another, not ones that just touch', () => {
    expect(overlaps(pin('a', 100, 100), pin('b', 129, 100))).toBeTrue();
    expect(overlaps(pin('a', 100, 100), pin('b', 130, 100))).toBeFalse();
    expect(overlaps(pin('a', 100, 100), pin('b', 100, 130))).toBeFalse();
    expect(overlaps(pin('a', 100, 100, 80), pin('b', 150, 100))).toBeTrue();
  });

  it('leaves pins that do not overlap alone', () => {
    expect(overlappingGroups([pin('a', 0, 0), pin('b', 100, 0), pin('c', 200, 0)])).toEqual([]);
  });

  it('groups overlapping pins transitively', () => {
    const groups = overlappingGroups([pin('a', 0, 0), pin('b', 20, 0), pin('c', 40, 0), pin('far', 300, 300)]);

    expect(ids(groups)).toEqual([['a', 'b', 'c']]);
  });

  it('merges a pin the "…" chip of a group would cover, although it overlaps no member', () => {
    // a and b overlap diagonally; their "…" chip lands between them, at (12.5, 12.5), and covers c up on the right,
    // which lies right of a and above b.
    const a = pin('a', 0, 0);
    const b = pin('b', 25, 25);
    const c = pin('c', 37, -8);

    expect(overlaps(a, c)).toBeFalse();
    expect(overlaps(b, c)).toBeFalse();
    expect(ids(overlappingGroups([a, b, c]))).toEqual([['a', 'b', 'c']]);
  });

  it('spreads a group on a ring around its centre, keeping the side each pin lies on', () => {
    const ring = ringLayout([pin('left', 90, 100), pin('right', 110, 100)]);

    expect(ring.x).toBe(100);
    expect(ring.y).toBe(100);
    expect(ring.offsets.get('left')!.dx).toBeLessThan(0);
    expect(ring.offsets.get('right')!.dx).toBeGreaterThan(0);
  });

  it('makes the ring big enough for the chips and the "…" chip in the middle', () => {
    const group = [pin('a', 0, 0, 80), pin('b', 5, 0, 80), pin('c', 10, 0, 80), pin('d', 15, 0, 80), pin('e', 20, 0, 80)];
    const ring = ringLayout(group);
    const spots = [...ring.offsets.values()];

    expect(ring.radius).toBeGreaterThanOrEqual(40 + ClusterChipSize);
    // Neighbours on the ring are at least a chip width apart.
    spots.forEach((p, i) => {
      const q = spots[(i + 1) % spots.length];
      expect(Math.hypot(p.dx - q.dx, p.dy - q.dy)).toBeGreaterThanOrEqual(80);
    });
  });

  it('places pins lying exactly on top of each other evenly', () => {
    const ring = ringLayout([pin('a', 50, 50), pin('b', 50, 50), pin('c', 50, 50)]);
    const spots = [...ring.offsets.values()];

    expect(spots.length).toBe(3);
    spots.forEach(p => expect(Math.round(Math.hypot(p.dx, p.dy))).toBe(ring.radius));
    expect(new Set(spots.map(p => `${p.dx},${p.dy}`)).size).toBe(3);
  });
});
