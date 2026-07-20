(function attachEditConstraints(global) {
  "use strict";

  const epsilon = 1e-7;

  function ring(points) {
    const result = (points || []).map((point) => ({ x: Number(point.x), y: Number(point.y) }));
    if (result.length > 1 && samePoint(result[0], result[result.length - 1])) result.pop();
    return result;
  }

  function samePoint(first, second) {
    return Math.abs(first.x - second.x) <= epsilon && Math.abs(first.y - second.y) <= epsilon;
  }

  function onSegment(point, start, end) {
    const cross = (point.x - start.x) * (end.y - start.y) -
      (point.y - start.y) * (end.x - start.x);
    if (Math.abs(cross) > epsilon) return false;
    return point.x >= Math.min(start.x, end.x) - epsilon && point.x <= Math.max(start.x, end.x) + epsilon &&
      point.y >= Math.min(start.y, end.y) - epsilon && point.y <= Math.max(start.y, end.y) + epsilon;
  }

  function pointLocation(points, point) {
    const polygon = ring(points);
    let inside = false;
    for (let index = 0, previous = polygon.length - 1; index < polygon.length; previous = index++) {
      const start = polygon[previous];
      const end = polygon[index];
      if (onSegment(point, start, end)) return "boundary";
      const crosses = (start.y > point.y) !== (end.y > point.y);
      if (crosses && point.x < ((end.x - start.x) * (point.y - start.y)) /
        (end.y - start.y) + start.x) inside = !inside;
    }
    return inside ? "inside" : "outside";
  }

  function orientation(first, second, third) {
    return (second.x - first.x) * (third.y - first.y) -
      (second.y - first.y) * (third.x - first.x);
  }

  function properCross(firstStart, firstEnd, secondStart, secondEnd) {
    const a = orientation(firstStart, firstEnd, secondStart);
    const b = orientation(firstStart, firstEnd, secondEnd);
    const c = orientation(secondStart, secondEnd, firstStart);
    const d = orientation(secondStart, secondEnd, firstEnd);
    return a * b < -epsilon && c * d < -epsilon;
  }

  function edges(points) {
    const polygon = ring(points);
    return polygon.map((start, index) => ({ start, end: polygon[(index + 1) % polygon.length] }));
  }

  function containsPolygon(containerPoints, candidatePoints) {
    const candidate = ring(candidatePoints);
    if (candidate.length < 3 || candidate.some((point) => pointLocation(containerPoints, point) === "outside")) {
      return false;
    }
    const containerEdges = edges(containerPoints);
    return edges(candidate).every((edge) => {
      const midpoint = { x: (edge.start.x + edge.end.x) / 2, y: (edge.start.y + edge.end.y) / 2 };
      return pointLocation(containerPoints, midpoint) !== "outside" &&
        containerEdges.every((other) => !properCross(edge.start, edge.end, other.start, other.end));
    });
  }

  function overlapsArea(firstPoints, secondPoints) {
    const first = ring(firstPoints);
    const second = ring(secondPoints);
    if (first.length < 3 || second.length < 3) return false;
    const secondEdges = edges(second);
    if (edges(first).some((edge) => secondEdges
      .some((other) => properCross(edge.start, edge.end, other.start, other.end)))) return true;
    if (first.some((point) => pointLocation(second, point) === "inside")) return true;
    if (second.some((point) => pointLocation(first, point) === "inside")) return true;
    const centroid = (points) => ({
      x: points.reduce((sum, point) => sum + point.x, 0) / points.length,
      y: points.reduce((sum, point) => sum + point.y, 0) / points.length
    });
    return pointLocation(second, centroid(first)) === "inside" ||
      pointLocation(first, centroid(second)) === "inside";
  }

  function isPolygonAllowed(candidate, outer, holes, obstacles) {
    return containsPolygon(outer, candidate) &&
      !(holes || []).some((hole) => overlapsArea(candidate, hole)) &&
      !(obstacles || []).some((obstacle) => overlapsArea(candidate, obstacle));
  }

  global.FloorPlanEditConstraints = { containsPolygon, overlapsArea, isPolygonAllowed };
}(window));
