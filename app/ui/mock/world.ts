import { GeoJSONVT } from '@maplibre/geojson-vt';
import { fromGeojsonVt } from '@maplibre/vt-pbf';
import type { Feature, Position } from 'geojson';

// An invented coast as vector tiles, so that the map has land and water without a tile server. It has no names, so it needs no letters.

const coast: Position[] = [
  [-3, 58], [2, 56.5], [4.5, 54.2], [3.1, 52], [5.6, 50.8], [4.2, 48.6], [6.4, 46.9], [5.2, 44.8], [8.1, 43.6], [10.4, 44.3], [12.2, 42.4], [15.6, 41.6], [17.3, 43.1], [21, 42.2], [26, 41],
];
const lake: Position[] = [[13.9, 47.75], [14.25, 47.82], [14.5, 47.7], [14.3, 47.58], [14, 47.6], [13.9, 47.75]];
const border: Position[] = [[4.2, 48.6], [8.6, 49.4], [11.8, 48.6], [16.2, 49.9], [22, 49.2], [27, 50.4]];

const layers: Record<string, Feature> = {
  water: {
    type: 'Feature',
    properties: { class: 'ocean' },
    geometry: { type: 'MultiPolygon', coordinates: [[[...coast, [26, 20], [-60, 20], [-60, 58], coast[0]!]], [lake]] },
  },
  boundary: { type: 'Feature', properties: { admin_level: 2, maritime: 0 }, geometry: { type: 'LineString', coordinates: border } },
};

const MAX_ZOOM = 8;
const indexes = Object.entries(layers).map(([name, feature]) => [name, new GeoJSONVT({ type: 'FeatureCollection', features: [feature] }, { maxZoom: MAX_ZOOM, tolerance: 2 })] as const);

export function tile(z: number, x: number, y: number): Uint8Array {
  const found = indexes.flatMap(([name, index]) => {
    const part = index.getTile(z, x, y);
    return part ? [[name, part] as const] : [];
  });
  return fromGeojsonVt(Object.fromEntries(found), { version: 2, extent: 4096 });
}

/** Describes the tiles as a tile server does. Its addresses have to be whole ones. */
export const description = (origin: string) => ({ tilejson: '3.0.0', tiles: [`${origin}/mock-map/{z}/{x}/{y}.pbf`], minzoom: 0, maxzoom: MAX_ZOOM, attribution: 'Sample map' });
