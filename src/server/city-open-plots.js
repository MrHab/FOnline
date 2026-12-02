'use strict';

// Parcel borders are indicated by their ground and auction board, never a fence.
function plotFenceId(row) {
  return /^(plot_\d+)_(?:edge|fence|post)(?:[\w-]*)$/.exec(String(row?.id || ''))?.[1] || '';
}
function withoutPlotFences(objects) {
  return (objects || []).filter(row => !plotFenceId(row));
}
function edgeBoardOffset(halfWidth, halfDepth, boardWidth, boardDepth, face) {
  // Keep the whole native board inside the parcel and leave its middle open.
  const normalHalf = face.dx ? halfWidth : halfDepth;
  const tangentHalf = face.dx ? halfDepth : halfWidth;
  const normal = normalHalf - boardDepth / 2 - .55;
  const tangent = Math.max(0, tangentHalf - boardWidth / 2 - .55);
  return { x: face.dx * normal - face.dz * tangent, z: face.dz * normal + face.dx * tangent };
}
module.exports = { plotFenceId, withoutPlotFences, edgeBoardOffset };
