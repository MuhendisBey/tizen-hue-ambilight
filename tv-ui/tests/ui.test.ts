import { describe, expect, it } from 'vitest';
import {
  computeTheoreticalPpiFps,
  hasOddParityBonus,
} from '../src/api/controlClient';
import {
  decodeRemoteKey,
  stepFocusGrid,
  type FocusGrid,
} from '../src/input/dpadNavigator';

describe('Tizen 6.5 D-Pad Navigator', () => {
  const grid: FocusGrid = [
    [
      { id: 'a', col: 0 },
      { id: 'b', col: 1 },
    ],
    [{ id: 'c', col: 0 }],
  ];

  it('decodes Samsung Return keyCode 10009 as back', () => {
    expect(decodeRemoteKey(10009)).toBe('back');
    expect(decodeRemoteKey(13)).toBe('ok');
    expect(decodeRemoteKey(37)).toBe('left');
    expect(decodeRemoteKey(39)).toBe('right');
  });

  it('steps deterministically across rows and columns', () => {
    expect(stepFocusGrid(grid, 'a', 'right')).toBe('b');
    expect(stepFocusGrid(grid, 'b', 'down')).toBe('c');
    expect(stepFocusGrid(grid, 'c', 'up')).toBe('a');
  });
});

describe('2-Slot Hardware Parity & Theoretical FPS', () => {
  it('computes 16.7 FPS for 6 points and 12.5 FPS for 7 or 8 points', () => {
    expect(computeTheoreticalPpiFps(6, 20)).toBe(16.7);
    expect(computeTheoreticalPpiFps(7, 20)).toBe(12.5);
    expect(computeTheoreticalPpiFps(8, 20)).toBe(12.5);
  });

  it('flags odd point counts for parity hint', () => {
    expect(hasOddParityBonus(6)).toBe(false);
    expect(hasOddParityBonus(7)).toBe(true);
    expect(hasOddParityBonus(0)).toBe(false);
  });
});
