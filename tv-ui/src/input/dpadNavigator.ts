export type NavDir = 'up' | 'down' | 'left' | 'right';
export type RemoteKey = NavDir | 'ok' | 'back';

export interface FocusNode {
  id: string;
  col: number;
}

export type FocusGrid = FocusNode[][];

export function decodeRemoteKey(keyCode: number): RemoteKey | null {
  switch (keyCode) {
    case 37:
      return 'left';
    case 38:
      return 'up';
    case 39:
      return 'right';
    case 40:
      return 'down';
    case 13:
      return 'ok';
    case 10009: // Samsung Tizen Return key
    case 27: // Escape in desktop preview
      return 'back';
    default:
      return null;
  }
}

export function stepFocusGrid(grid: FocusGrid, currentId: string, dir: NavDir): string {
  let rowIdx = -1;
  let colIdx = -1;

  for (let r = 0; r < grid.length; r++) {
    const c = grid[r].findIndex((item) => item.id === currentId);
    if (c >= 0) {
      rowIdx = r;
      colIdx = c;
      break;
    }
  }

  if (rowIdx < 0) {
    for (let r = 0; r < grid.length; r++) {
      if (grid[r].length > 0) return grid[r][0].id;
    }
    return currentId;
  }

  const row = grid[rowIdx];
  if (dir === 'left') {
    return colIdx > 0 ? row[colIdx - 1].id : currentId;
  }
  if (dir === 'right') {
    return colIdx < row.length - 1 ? row[colIdx + 1].id : currentId;
  }

  const delta = dir === 'down' ? 1 : -1;
  const currentCol = row[colIdx].col;
  for (let r = rowIdx + delta; r >= 0 && r < grid.length; r += delta) {
    const candidateRow = grid[r];
    if (candidateRow.length === 0) continue;
    let best = candidateRow[0];
    for (let i = 1; i < candidateRow.length; i++) {
      if (Math.abs(candidateRow[i].col - currentCol) < Math.abs(best.col - currentCol)) {
        best = candidateRow[i];
      }
    }
    return best.id;
  }

  return currentId;
}
